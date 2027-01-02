using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Infrastructure;
using Nexus.Service;

namespace Nexus.Tests;

public class InfrastructureTests
{
    sealed class Undoer(string kind, List<string> log, bool fail = false) : IRollbackHandler
    {
        public string Kind => kind;
        public void Undo(JournalEntry e) { if (fail) throw new InvalidOperationException(); log.Add(e.Key + "=" + e.Data["v"]); }
    }
    static JournalEntry J(string key, string kind, string v) => new(key, kind, new() { ["v"] = v }, DateTimeOffset.UtcNow);

    [Fact]
    public void Journal_keeps_the_original_value_and_undoes_newest_first()
    {
        using var d = new TempDir();
        var j = new NetworkJournal(d.File("j.json"));
        j.Begin(J("a", "k", "original"));
        j.Begin(J("a", "k", "changed by nexus"));
        j.Begin(J("b", "k", "2"));
        var log = new List<string>();
        // A new instance stands for the next process after a crash.
        var r = new NetworkRestorer(new NetworkJournal(d.File("j.json")), [new Undoer("k", log)], NullLogger<NetworkRestorer>.Instance);
        Assert.Equal((2, 0), r.RestoreAll());
        Assert.Equal(["b=2", "a=original"], log);
        Assert.Equal((0, 0), r.RestoreAll());
    }

    [Fact]
    public void One_failing_rollback_does_not_block_the_others_and_stays_pending()
    {
        using var d = new TempDir();
        var j = new NetworkJournal(d.File("j.json"));
        j.Begin(J("good", "ok", "1"));
        j.Begin(J("bad", "broken", "1"));
        var log = new List<string>();
        Assert.Equal((1, 1), new NetworkRestorer(j, [new Undoer("ok", log), new Undoer("broken", log, fail: true)], NullLogger<NetworkRestorer>.Instance).RestoreAll());
        Assert.Equal("bad", Assert.Single(j.Pending()).Key);
    }

    [Fact]
    public void Corrupt_journal_is_kept_as_evidence()
    {
        using var d = new TempDir();
        File.WriteAllText(d.File("j.json"), "{ nonsense");
        Assert.Empty(new NetworkJournal(d.File("j.json")).Pending());
        Assert.Single(Directory.GetFiles(d.Path, "*.corrupt-*"));
    }

    [Fact]
    public void Repository_round_trips_searches_safely_and_trims()
    {
        using var d = new TempDir();
        using (var r = new SqliteRepository(d.File("n.db")))
        {
            r.SaveSettings(new NexusSettings { HistoryDays = 3, Mode = PrivacyMode.PrivateDns });
            ConnectionInfo C(string app, string? dom, DateTimeOffset at) => new() { Protocol = TransportProtocol.Tcp, LocalAddress = "a", LocalPort = 1, RemoteAddress = "1.2.3.4", RemotePort = 443, State = "Closed", ProcessId = 1, ProcessName = app, Domain = dom, LastSeen = at };
            r.AddConnections([C("chrome", "example.com", DateTimeOffset.UtcNow), C("50%_off", null, DateTimeOffset.UtcNow), C("old", null, DateTimeOffset.UtcNow.AddDays(-10))]);
            Assert.Equal("chrome", Assert.Single(r.QueryConnections(new HistoryQuery("example"))).ProcessName);
            Assert.Equal("50%_off", Assert.Single(r.QueryConnections(new HistoryQuery("%_"))).ProcessName);
            Assert.Empty(r.QueryConnections(new HistoryQuery("' OR 1=1 --")));
            r.Trim(3);
            Assert.Equal(2, r.QueryConnections(new HistoryQuery()).Count);
            var h = new DateTimeOffset(2026, 1, 1, 0, 0, 0, default);
            r.AddUsage(h, 10, 1); r.AddUsage(h, 5, 1);
            Assert.Equal(15, Assert.Single(r.QueryUsage(h)).Down);
        }
        using var again = new SqliteRepository(d.File("n.db"));
        Assert.Equal((3, PrivacyMode.PrivateDns), (again.LoadSettings().HistoryDays, again.LoadSettings().Mode));
    }

    [Fact]
    public void Secrets_are_encrypted_at_rest_and_absent_from_profiles()
    {
        using var d = new TempDir();
        using (var repo = new SqliteRepository(d.File("n.db")))
        {
            var store = new ProfileStore(repo, new DpapiProtector());
            var wg = store.ImportWireGuard("Home", DomainTests.Wg());
            var px = store.SaveProxy(new SaveProxyRequest(null, "P", ProfileKind.Socks5, "proxy.example.com", 1080, "u", "S3cret-Pass", false));
            Assert.Equal("S3cret-Pass", store.Credentials(px.Id).Password);
            Assert.Equal(51820, store.WireGuard(wg.Id).EndpointPort);
            // Saving again without a password keeps the stored one.
            store.SaveProxy(new SaveProxyRequest(px.Id, "P2", ProfileKind.Socks5, "proxy.example.com", 1081, "u", null, false));
            Assert.Equal("S3cret-Pass", store.Credentials(px.Id).Password);
            Assert.DoesNotContain("aGVsbG8gd29ybGQ", JsonSerializer.Serialize(store.All.Select(p => p with { PublicKey = null })));
        }
        var raw = string.Concat(Directory.GetFiles(d.Path).Select(f => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f))));
        Assert.DoesNotContain("S3cret-Pass", raw);
        Assert.DoesNotContain("PrivateKey", raw);
    }

    [Fact]
    public void Log_files_are_bounded()
    {
        using var d = new TempDir();
        using (var p = new FileLoggerProvider(d.Path, 10_000, 3)) { var l = p.CreateLogger("t"); for (int i = 0; i < 2000; i++) l.LogInformation("line {I} {Pad}", i, new string('x', 50)); }
        Assert.True(Directory.GetFiles(d.Path).Length <= 4);
        Assert.True(Directory.GetFiles(d.Path).Sum(f => new FileInfo(f).Length) < 60_000);
    }
}

/// <summary>Runs the real service executable as a normal user, with its own pipe and data folder.</summary>
public class ServiceProcessTests
{
    internal sealed class Running : IDisposable
    {
        public readonly Process P;
        public readonly string Pipe = "nexus-test-" + Guid.NewGuid().ToString("N");
        public Running(string data, params string[] more) : this(new FileInfo(Path.Combine(AppContext.BaseDirectory, "Nexus.Service.exe")), data, more) { }
        public Running(FileInfo exe, string data, params string[] more) => P = Process.Start(new ProcessStartInfo(exe.FullName, ["--data", data, "--pipe", Pipe, .. more]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        public async Task<NamedPipeClientStream> Connect()
        {
            var c = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await c.ConnectAsync(20_000);
            return c;
        }
        public string Log(TempDir d) { using var f = new StreamReader(new FileStream(System.IO.Path.Combine(d.Path, "logs", "nexus.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return f.ReadToEnd(); }
        public void Dispose() { try { P.Kill(); P.WaitForExit(5000); } catch (InvalidOperationException) { } P.Dispose(); }
    }

    internal static async Task<IpcMessage> Call(Stream s, string method, object? body = null, long id = 1)
    {
        await IpcProtocol.WriteAsync(s, new IpcMessage { Id = id, Method = method, Body = body is null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), IpcProtocol.Json) }, default);
        while (true) { var m = await IpcProtocol.ReadAsync(s, IpcProtocol.MaxFrame, new CancellationTokenSource(20_000).Token); if (m!.Id == id) return m; }
    }
    internal static T As<T>(IpcMessage m) => m.Error is null ? m.Body!.Value.Deserialize<T>(IpcProtocol.Json)! : throw new Exception(m.Error);

    [Fact]
    public async Task Service_reports_real_connections_and_validates_input()
    {
        using var d = new TempDir();
        using var svc = new Running(d.Path);
        using var pipe = await svc.Connect();
        await Call(pipe, "subscribe");

        using var echo = LocalServer.Echo();
        using var outside = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await outside.ConnectAsync("1.1.1.1", 443);
        int port = ((IPEndPoint)outside.LocalEndPoint!).Port;
        ConnectionInfo? mine = null;
        for (int i = 0; i < 40 && mine is null; i++) { await Task.Delay(250); mine = As<List<ConnectionInfo>>(await Call(pipe, "connections")).FirstOrDefault(c => c.LocalPort == port && c is { RemoteAddress: "1.1.1.1", State: "Established" }); }
        Assert.NotNull(mine);
        Assert.Equal((Environment.ProcessId, 443, "Established"), (mine.ProcessId, mine.RemotePort, mine.State));
        Assert.Equal(Environment.ProcessPath, mine.ExecutablePath, ignoreCase: true);

        var snap = As<DashboardSnapshot>(await Call(pipe, "snapshot"));
        Assert.True(snap.ActiveConnections > 0);
        Assert.Contains("valid website", (await Call(pipe, "site.add", new AddSiteRequest("not a host", 60))).Error);
        Assert.Contains("not found", (await Call(pipe, "app.access", new SetAccessRequest(@"C:\nope\x.exe", AppAccess.Blocked, null))).Error);
        Assert.Contains("Unknown", (await Call(pipe, "no.such")).Error);
        Assert.NotNull((await Call(pipe, "settings.save", new NexusSettings { HistoryDays = 0 })).Error);
        if (!snap.Capabilities.SystemDns) Assert.Contains("administrator", (await Call(pipe, "mode.set", new SetModeRequest(PrivacyMode.PrivateDns))).Error);
    }

    [Fact]
    public async Task Imported_days_stay_apart_and_can_be_removed()
    {
        using var d = new TempDir();
        var today = DateOnly.FromDateTime(DateTime.Now);
        UsageDaysRequest all = new(today.AddDays(-399), today);
        var (days, skipped) = TrafficMonitorHistory.Parse($"lines: \"2\"\n{today.AddDays(-3):yyyy'/'MM'/'dd} 10/2000\n{today.AddDays(-40):yyyy'/'MM'/'dd} 5/1000\n");
        Assert.Equal((2, 0), (days.Count, skipped));
        using (var svc = new Running(d.Path))
        {
            using var pipe = await svc.Connect();
            Assert.Contains("no day", (await Call(pipe, "usage.import", new UsageImportRequest([]))).Error);
            Assert.Contains("cannot be right", (await Call(pipe, "usage.import", new UsageImportRequest([new(today, -1, 1)]))).Error);
            Assert.Contains("not valid", (await Call(pipe, "usage.days", new UsageDaysRequest(today.AddDays(-900), today))).Error);
            Assert.Null((await Call(pipe, "usage.import", new UsageImportRequest(days))).Error);
            Assert.Null((await Call(pipe, "usage.import", new UsageImportRequest(days))).Error); // Twice adds nothing.
        }
        using (var svc = new Running(d.Path))
        {
            using var pipe = await svc.Connect();
            var r = As<UsageDaysReport>(await Call(pipe, "usage.days", all));
            Assert.Equal((2, today.AddDays(-40)), (r.Imported, r.FirstDay));
            Assert.Equal(new UsageDay(today.AddDays(-3), 2000 * 1024, 10 * 1024, true), r.Days.Single(x => x.Day == today.AddDays(-3)));
            var month = As<UsageReport>(await Call(pipe, "usage.report", new UsageReportRequest(QuotaPeriod.Month)));
            Assert.True(month.Down < 2000 * 1024); // The figures of NEXUS and the allowances know nothing of them.
            var snap = As<DashboardSnapshot>(await Call(pipe, "snapshot"));
            Assert.True(snap.Adapters.Count(a => a.Main) <= 1);
            Assert.Equal(snap.Capabilities.PerAppTraffic, snap.TodayDown is not null);
            Assert.Null((await Call(pipe, "usage.forget")).Error);
            Assert.DoesNotContain(As<UsageDaysReport>(await Call(pipe, "usage.days", all)).Days, x => x.Imported);
        }
    }

    [Fact]
    public async Task Limits_and_allowances_are_validated_stored_and_honest_about_their_state()
    {
        using var d = new TempDir();
        string exe = Path.Combine(Environment.SystemDirectory, "curl.exe"); // The test host itself runs from the folder of the service.
        var rule = new TrafficPolicy { Name = "a", Path = exe, DownBps = 5_000_000, Source = PolicySource.Gaming };
        var quota = new QuotaPolicy { Name = "q", LimitBytes = 1_000_000_000, Period = QuotaPeriod.Day };
        using (var svc = new Running(d.Path))
        {
            using var pipe = await svc.Connect();
            Assert.Null((await Call(pipe, "traffic.save", rule)).Error);
            Assert.Contains("64 kbit", (await Call(pipe, "traffic.save", rule with { DownBps = 1 })).Error);
            Assert.Contains("limit itself", (await Call(pipe, "traffic.save", rule with { Id = Guid.NewGuid(), Path = Path.Combine(AppContext.BaseDirectory, "Nexus.Service.exe") })).Error);
            Assert.Null((await Call(pipe, "traffic.save", rule with { Id = Guid.NewGuid(), UpBps = 1_000_000 })).Error); // Replaces the first one: one rule per program.
            Assert.NotNull((await Call(pipe, "traffic.enable", new EnableRequest(true))).Error); // No consent for the driver was given.
            Assert.Contains("Traffic Management", (await Call(pipe, "quota.save", quota with { Action = QuotaAction.Slow })).Error);
            Assert.Null((await Call(pipe, "quota.save", quota)).Error);
            Assert.Null((await Call(pipe, "quota.exception", new QuotaExceptionRequest(quota.Id, 5))).Error);
            Assert.NotNull((await Call(pipe, "usage.report", new UsageReportRequest(QuotaPeriod.Day, 1))).Error);
        }
        using var again = new Running(d.Path);
        using var p = await again.Connect();
        var t = As<TrafficStatus>(await Call(p, "traffic"));
        var s = Assert.Single(t.Policies);
        Assert.Equal((false, false, PolicySource.User, 1_000_000L), (t.Enabled, s.Effective, s.Policy.Source, s.Policy.UpBps));
        var q = Assert.Single(As<List<QuotaStatus>>(await Call(p, "quotas")));
        Assert.True(q.Policy.ExceptionUntil > DateTimeOffset.UtcNow);
        var r = As<UsageReport>(await Call(p, "usage.report", new UsageReportRequest(QuotaPeriod.Month)));
        Assert.True(r.From < DateTimeOffset.Now && r.To > DateTimeOffset.Now);
        Assert.Contains(As<DashboardSnapshot>(await Call(p, "snapshot")).Features, f => f is { Id: "traffic", State: FeatureState.Off });
    }

    [Fact]
    public async Task One_user_cannot_take_every_connection_and_silent_ones_end()
    {
        using var d = new TempDir();
        using var svc = new Running(d.Path);
        var pipes = new List<NamedPipeClientStream>();
        try
        {
            for (int i = 0; i < 8; i++) pipes.Add(await svc.Connect());
            using (var ninth = await svc.Connect()) await Assert.ThrowsAnyAsync<Exception>(() => Call(ninth, "snapshot")); // This test has one account only, so its own places are full.
            Assert.Null((await Call(pipes[0], "settings")).Error); // Asked something, so it may stay.
            await Task.Delay(11_000);
            Assert.Null((await Call(pipes[0], "settings")).Error);
            await Assert.ThrowsAnyAsync<Exception>(() => Call(pipes[1], "settings"));
            using var next = await svc.Connect();
            Assert.Null((await Call(next, "settings")).Error);
        }
        finally { foreach (var p in pipes) p.Dispose(); }
    }

    [Fact]
    public async Task Only_a_service_with_rights_is_trusted()
    {
        using var d = new TempDir();
        using var svc = new Running(d.Path);
        using var c = await svc.Connect();
        // Without administrator rights it could be any program of this user.
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) Assert.False(ServicePipe.IsTrusted(c));
        Assert.True(ServicePipe.IsTrusted(c, allowOwnUser: true));
        // Outside a service that runs with rights nobody else may add an end to the pipe; here it shows that others get no more than reading and writing.
        var others = c.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().Where(r => r.AccessControlType == System.Security.AccessControl.AccessControlType.Allow && !r.IdentityReference.Equals(WindowsIdentity.GetCurrent().User)
            && !((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid) && !((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)); // Both can do anything here as it is.
        Assert.All(others, r => Assert.False(r.PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance) || r.PipeAccessRights.HasFlag(PipeAccessRights.TakeOwnership)));
    }

    [Theory]
    [InlineData(@"\\server\share\x.exe")] [InlineData("//server/share/x.exe")] [InlineData(@"\\?\UNC\server\share\x.exe")] [InlineData(@"C:x.exe")] [InlineData("x.exe")] [InlineData(@"\Windows\x.exe")]
    public void Programs_on_other_computers_are_refused(string path)
    {
        Assert.False(AppPath.IsLocal(path));
        Assert.True(AppPath.IsLocal(@"C:\Windows\x.exe"));
        Assert.NotNull(new FirewallRule { Name = "a", ApplicationPath = path }.Validate());
        Assert.NotNull(new TrafficPolicy { Name = "a", Path = path, DownBps = 1_000_000 }.Validate());
        Assert.NotNull(new QuotaPolicy { Name = "a", Target = TrafficTarget.Application, Path = path, LimitBytes = 1L << 30, ResetDay = 1 }.Validate());
        Assert.NotNull(new NexusSettings { AllowedApps = [path] }.Validate());
        Assert.NotNull(new RoutingRule { Match = RouteMatch.Application, Pattern = path, Target = RouteTarget.Direct }.Validate());
    }

    [Fact]
    public async Task Invalid_frames_disconnect_only_that_client()
    {
        using var d = new TempDir();
        using var svc = new Running(d.Path);
        using (var bad = await svc.Connect())
        {
            await bad.WriteAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F, 1, 2, 3 });
            Assert.Equal(0, await bad.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        using var good = await svc.Connect();
        var r = await Call(good, "snapshot");
        Assert.True(r.Error is null, r.Error + svc.Log(d));
    }

    [Fact]
    public async Task Pending_changes_are_rolled_back_after_a_crash()
    {
        using var d = new TempDir();
        using (var first = new Running(d.Path)) { using var p = await first.Connect(); await Call(p, "snapshot"); } // Killed without cleanup.
        // An adapter that no longer exists: undoing must succeed without touching any real adapter.
        new NetworkJournal(d.File("network-journal.json")).Begin(new JournalEntry("dns:x", "dns", new() { ["guid"] = Guid.NewGuid().ToString("B"), ["v4"] = "", ["v6"] = "" }, DateTimeOffset.UtcNow));
        using var second = new Running(d.Path);
        using var pipe = await second.Connect();
        List<Notification> n = [];
        for (int i = 0; i < 40 && n.Count == 0; i++) { await Task.Delay(100); n = As<List<Notification>>(await Call(pipe, "history.notifications", new LimitRequest(5))); }
        Assert.Contains(n, x => x.Kind == NotificationKind.NetworkRestored);
        Assert.Empty(new NetworkJournal(d.File("network-journal.json")).Pending());
    }
}

/// <summary>The task that puts DNS back at the next boot if the portable copy could not.</summary>
public class PortableCopyTests
{
    [Fact]
    public void Protected_copy_follows_its_source_and_leaves_out_what_only_the_window_needs()
    {
        using var d = new TempDir();
        string from = Directory.CreateDirectory(d.File("app")).FullName, to = d.File("program");
        void Write(string name, string text) => File.WriteAllText(Path.Combine(from, name), text);
        static string Deps(params string[] files) => JsonSerializer.Serialize(new { targets = new Dictionary<string, object> { ["net"] = new Dictionary<string, object> { ["a/1"] = new { runtime = files.ToDictionary(f => f, _ => new { }) } } } });
        Write("Nexus.deps.json", Deps("lib/net10.0/Shared.dll", "Window.dll")); Write("Nexus.Service.deps.json", Deps("Shared.dll", "Engine.dll"));
        foreach (var f in new[] { "Shared.dll", "Window.dll", "Engine.dll", "wintun.dll", "Nexus.dll", "Nexus.Service.exe" }) Write(f, f);
        Directory.CreateDirectory(Path.Combine(from, "lang")); Write(@"lang\de.json", "{}");
        PortableHost.Copy(from, to);
        Assert.False(Directory.Exists(Path.Combine(to, "lang")));
        Assert.Equal(["Engine.dll", "Nexus.Service.deps.json", "Nexus.Service.exe", "Shared.dll", "wintun.dll"], Directory.GetFiles(to).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
        Write("Engine.dll", "a newer version"); File.Delete(Path.Combine(from, "wintun.dll")); File.WriteAllText(Path.Combine(to, "version.dll"), "planted");
        PortableHost.Copy(from, to);
        Assert.Equal("a newer version", File.ReadAllText(Path.Combine(to, "Engine.dll")));
        Assert.False(File.Exists(Path.Combine(to, "wintun.dll")) || File.Exists(Path.Combine(to, "version.dll")));
    }

    [Fact]
    public async Task The_service_starts_from_its_protected_copy()
    {
        using var d = new TempDir();
        string program = d.File("program");
        PortableHost.Copy(AppContext.BaseDirectory, program);
        string planted = Path.Combine(program, "runtimes", "win-x64", "native", "planted.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(planted)!); File.WriteAllText(planted, "");
        PortableHost.Copy(AppContext.BaseDirectory, program);
        Assert.False(File.Exists(planted));
        using var svc = new ServiceProcessTests.Running(new FileInfo(Path.Combine(program, "Nexus.Service.exe")), d.File("data"));
        // On a busy PC the first start can take so long that the service closes the connection as silent. The window then connects again.
        IpcMessage? answer = null;
        for (int i = 0; answer is null; i++)
        {
            using var pipe = await svc.Connect();
            try { answer = await ServiceProcessTests.Call(pipe, "snapshot"); } // Needs the database, so also the part of it that is not .NET.
            catch (Exception e) when (i < 3 && !svc.P.HasExited && (e is NullReferenceException or IOException)) { }
        }
        Assert.Null(answer.Error);
    }
}

public class BootRestoreTests
{
    static JournalEntry Dns(string name, string v4, string v6) => new("dns:" + name, "dns", new() { ["guid"] = Guid.NewGuid().ToString("B"), ["name"] = name, ["v4"] = v4, ["v6"] = v6, ["v6changed"] = "False" }, DateTimeOffset.UtcNow);
    static List<string> Actions(string xml) => [.. System.Xml.Linq.XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "Exec").Select(e => string.Join(' ', e.Elements().Select(x => Path.GetFileName(x.Value) == "netsh.exe" ? "netsh" : Path.GetFileName(x.Value) == "schtasks.exe" ? "schtasks" : x.Value)))];

    [Fact]
    public void Saved_servers_come_back_in_order_and_automatic_stays_automatic()
    {
        var a = Actions(Nexus.Service.BootRestore.Xml([Dns("Ethernet & Büro", "192.0.2.9,192.0.2.10", ""), Dns("واي فاي", "", "2001:db8::1")], "test"));
        Assert.Equal([
            "netsh interface ipv4 set dnsservers name=\"Ethernet & Büro\" source=static address=192.0.2.9 validate=no",
            "netsh interface ipv4 add dnsservers name=\"Ethernet & Büro\" address=192.0.2.10 index=2 validate=no",
            "netsh interface ipv6 set dnsservers name=\"Ethernet & Büro\" source=dhcp",
            "netsh interface ipv4 set dnsservers name=\"واي فاي\" source=dhcp",
            "netsh interface ipv6 set dnsservers name=\"واي فاي\" source=static address=2001:db8::1 validate=no",
            "schtasks /Delete /TN \"NEXUS restore DNS test\" /F"], a);
    }

    [Fact]
    public void Saved_values_cannot_add_commands()
    {
        Assert.Throws<NexusException>(() => Nexus.Service.BootRestore.Xml([Dns("x\" & calc \"", "", "")], "test"));
        Assert.DoesNotContain(Actions(Nexus.Service.BootRestore.Xml([Dns("x", "1.1.1.1 & calc", "")], "test")), l => l.Contains("calc", StringComparison.Ordinal));
    }
}
