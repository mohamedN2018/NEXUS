// Tests against the real Windows network stack. They need administrator rights, change this PC's network for a
// few seconds at a time, and put everything back. Usage: Nexus.SystemTests.exe <output folder> [name filter] [service program,
// for example the one of the finished package]
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Vpn;
using Nexus.Tests;

if (args is ["--probe", var kind, var host, var portText, var seconds]) 
{
    try { return await Probe.Run(kind, host, int.Parse(portText), int.Parse(seconds)); }
    catch (Exception e) when (e is IOException or SocketException) { Console.Write(e.Message); return 4; }
}
if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) { Console.Error.WriteLine("Run as administrator."); return 2; }
string outDir = Path.GetFullPath(args[0]);
string filter = args.Length > 1 && args[1] != "*" ? args[1] : ""; // Windows PowerShell drops an empty argument, so all is a star.
Directory.CreateDirectory(outDir);
using var report = new StreamWriter(Path.Combine(outDir, "report.txt")) { AutoFlush = true };
void Say(string s) { report.WriteLine(s); Console.WriteLine(s); }

string self = Environment.ProcessPath!, service = args.Length > 2 ? Path.GetFullPath(args[2]) : Path.Combine(AppContext.BaseDirectory, "Nexus.Service.exe"), curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
var before = NetState.Read();
Say($"Service: {service}\nOriginal DNS: {before.Dns}");
int failed = 0, skipped = 0, ran = 0;

async Task Test(string name, Func<Svc, Task> body, int seconds = 150, params string[] more)
{
    if (filter.Length > 0 && !filter.Split(',').Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase))) return;
    ran++;
    var t = Stopwatch.StartNew();
    string data = Path.Combine(outDir, name.Replace(' ', '-'));
    if (Directory.Exists(data)) Directory.Delete(data, true);
    var svc = new Svc(service, data, more);
    try
    {
        await svc.StartAsync();
        await body(svc).WaitAsync(TimeSpan.FromSeconds(seconds));
        Say($"PASS {name} ({t.Elapsed.TotalSeconds:0.0}s)");
    }
    catch (SkippedException e) { skipped++; Say($"SKIP {name} ({t.Elapsed.TotalSeconds:0.0}s): {e.Message}"); }
    catch (Exception e) { failed++; Say($"FAIL {name} ({t.Elapsed.TotalSeconds:0.0}s): {e.GetType().Name}: {e.Message}\n{string.Join('\n', (e.StackTrace ?? "").Split('\n').Where(l => l.Contains("Program.cs")).Take(3))}"); }
    finally
    {
        svc.Dispose();
        Svc.Run(service, "--restore", "--data", data, "--pipe", svc.Pipe);
        await Task.Delay(300);
        var now = NetState.Read();
        if (now != before) { failed++; Say($"FAIL {name}: network not restored\n  before {before}\n  after  {now}"); }
    }
}

void Check(bool ok, string what) { Say($"    {(ok ? "ok  " : "BAD ")} {what}"); if (!ok) throw new InvalidOperationException(what); }
async Task Eventually(Func<Task<bool>> f, string what, int seconds = 10)
{
    var t = Stopwatch.StartNew();
    do { if (await f()) { Say($"    ok   {what} ({t.Elapsed.TotalSeconds:0.0}s)"); return; } await Task.Delay(300); } while (t.Elapsed.TotalSeconds < seconds);
    Check(false, what);
}
(int Code, string Out) Curl(params string[] a) => Svc.Run(curl, [.. a.Contains("-m") ? [] : new[] { "-m", "8" }, "--ssl-revoke-best-effort", "-sS", "-o", "NUL", "-w", "%{http_code} %{size_download} %{speed_download} %{remote_ip}", .. a]);
bool CurlOk(params string[] a) { for (int i = 0; i < 3; i++) { var r = Curl(a); if (r.Code == 0) return true; Say("      curl: " + r); } return false; }
const string Ip1 = "https://1.1.1.1/cdn-cgi/trace", Ip2 = "https://1.0.0.1/cdn-cgi/trace";
static async Task<bool> CanConnect(string ip, int port, uint? viaInterface = null)
{
    using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    if (viaInterface is { } i) s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder((int)i));
    using var c = new CancellationTokenSource(4000);
    try { await s.ConnectAsync(IPAddress.Parse(ip), port, c.Token); return true; } catch (Exception e) when (e is SocketException or OperationCanceledException) { return false; }
}
// A weak line can lose a packet, so "can connect" may retry. "Cannot connect" never does.
static async Task<bool> Reach(string ip, int port, uint? viaInterface = null) { for (int i = 0; i < 4; i++) if (await CanConnect(ip, port, viaInterface)) return true; return false; }
var physical = NetConfig.Physical([])!;

await Test("monitoring", async s =>
{
    var snap = await s.Get<DashboardSnapshot>("snapshot");
    Say($"    capabilities {snap.Capabilities}");
    Check(snap.Capabilities is { PerAppTraffic: true, Firewall: true, SystemDns: true }, "all capabilities available when elevated");
    var r = Curl("https://speed.cloudflare.com/__down?bytes=2000000", "-m", "60");
    Say($"    curl: {r}");
    Check(r.Out.StartsWith("200 2000000", StringComparison.Ordinal), "2 MB downloaded");
    var quick = Curl("https://speed.cloudflare.com/__down?bytes=20000", "-m", "20"); // Over long before Windows reports its traffic.
    Check(quick.Out.StartsWith("200 20000", StringComparison.Ordinal), "a short download works");
    AppTraffic? a = null;
    await Eventually(async () => (a = (await s.Get<List<AppTraffic>>("apps")).FirstOrDefault(x => x.ExecutablePath?.Equals(curl, StringComparison.OrdinalIgnoreCase) == true))?.BytesReceived > 2_020_000, "curl traffic counted, also for a program that ends at once");
    Say($"    counted received {a!.BytesReceived}, sent {a.BytesSent}");
    Check(a.BytesReceived is > 2_020_000 and < 2_190_000, "count within 8% of the real size");
    await Eventually(async () => (await s.Get<List<ConnectionInfo>>("history.connections", new HistoryQuery("speed.cloudflare.com"))).Any(c => c.BytesReceived > 1_950_000), "connection stored with its domain name", 40);
});

await Test("firewall rules", async s =>
{
    Check(CurlOk(Ip1), "curl works before");
    await s.Do("app.access", new SetAccessRequest(curl, AppAccess.Blocked, null));
    Check(Curl(Ip1).Code != 0, "blocked application cannot connect");
    Check(await Reach("1.1.1.1", 443), "other applications are not affected");
    await Eventually(async () => (await s.Get<List<BlockedConnection>>("history.blocked", new HistoryQuery())).Any(b => b.Application?.EndsWith("curl.exe", StringComparison.OrdinalIgnoreCase) == true && b.RemoteAddress == "1.1.1.1" && b.RemotePort == 443), "drop is recorded with application, address and port");
    var hit = (await s.Get<List<BlockedConnection>>("history.blocked", new HistoryQuery())).First();
    Say($"    recorded: {hit}");
    await s.Do("app.access", new SetAccessRequest(curl, AppAccess.Allowed, null));
    Check(CurlOk(Ip1), "works again after allowing");

    var rule = new FirewallRule { Name = "ip", Action = RuleAction.Block, RemoteCidr = "1.1.1.1/32", PortFrom = 443, Protocol = TransportProtocol.Tcp, ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(6) };
    await s.Do("rule.save", rule);
    Check(!await CanConnect("1.1.1.1", 443), "address, port and protocol rule blocks");
    Check(await Reach("1.1.1.1", 80), "same address on another port is allowed");
    Check(await Reach("1.0.0.1", 443), "another address is allowed");
    await Eventually(() => CanConnect("1.1.1.1", 443), "temporary rule ends by itself", 12);

    // What is online now stays allowed, so that the test cuts only curl off.
    await s.Do("firewall.policy", new PolicyRequest(FirewallPolicy.AllowlistOnly));
    await s.Do("firewall.allow", new AllowRequest(curl, false));
    await s.Do("firewall.allow", new AllowRequest(self, true));
    Check(Curl(Ip1).Code != 0, "allowlist mode blocks an unlisted application");
    Check(await Reach("1.1.1.1", 443), "allowlist mode lets a listed application through");
    s.Kill();
    Check(CurlOk(Ip1), "filters disappear when the service is killed");
});

await Test("change delay", async s =>
{
    // The program says when Windows acts on firewall changes late. That must work, and it must not cry wolf.
    var all = new List<double>();
    for (int i = 0; i < 12; i++)
    {
        await s.Do("app.access", new SetAccessRequest(curl, i % 2 == 0 ? AppAccess.Blocked : AppAccess.Allowed, null));
        FirewallStatus? f = null;
        var t = Stopwatch.StartNew();
        do { await Task.Delay(100); f = (await s.Get<DashboardSnapshot>("snapshot")).Firewall; } while (f.WaitingMs is not null && t.Elapsed.TotalSeconds < 40);
        if (i == 0) Say($"    {f}");
        Check(f is { WaitingMs: null, LastDelayMs: not null }, $"change {i + 1} is seen to work, after {f.LastDelayMs:0} ms");
        all.Add(f.LastDelayMs!.Value);
    }
    bool late = (await s.Get<DashboardSnapshot>("snapshot")).Firewall.LateRecently;
    Say($"    median {all.Order().ElementAt(6):0} ms, longest {all.Max():0} ms, late {late}");
    Check(late || all.Max() < 2000, "a late change is said, a quick one is not");
});

await Test("watched device", async s =>
{
    var found = await s.Get<List<LanDevice>>("lan.scan", new LanScanRequest(null), 120);
    var router = found.FirstOrDefault(d => d.IsGateway && d.MacAddress is not null) ?? throw new SkippedException("no router with a hardware address in the network");
    Check(await Refused("lan.edit", new EditDeviceRequest("no such device", "x", DeviceKind.Phone, false)), "an unknown device is refused");
    await s.Do("lan.edit", new EditDeviceRequest(router.Key, "  The router  ", DeviceKind.NetworkDevice, true));
    LanDevice? now = null;
    async Task<bool> Is(Func<LanDevice, bool> f) => (now = (await s.Get<List<LanDevice>>("lan.devices")).FirstOrDefault(d => d.Key == router.Key)) is not null && f(now);
    Check(await Is(d => d is { OwnName: "The router", Kind: DeviceKind.NetworkDevice, Watched: true }), "name, kind and watching are stored");
    var seen = now!.LastSeen;
    await Eventually(() => Is(d => d.IsOnline && d.LastSeen > seen), "the watched device is asked again by itself", 45);
    await s.Get<List<LanDevice>>("lan.scan", new LanScanRequest(null), 120);
    Check(await Is(d => d is { OwnName: "The router", Watched: true }), "a new scan keeps the name");
    async Task<bool> Refused(string method, object body) { try { await s.Do(method, body); return false; } catch (NexusException e) { Say($"      refused: {e.Message}"); return true; } }
});

await Test("ask first", async s =>
{
    string fresh = Path.Combine(outDir, "never-seen.exe");
    File.Copy(curl, fresh, true);
    int Run()
    {
        var clock = Stopwatch.StartNew();
        var (code, text) = Svc.Run(fresh, "-m", "6", "-k", "-sS", "-o", "NUL", Ip1);
        if (code != 0) Say($"      no connection after {clock.Elapsed.TotalSeconds:0.0} s: {code} {text}");
        return code;
    }
    async Task<ConnectionQuestion?> Question() => (await s.Get<DashboardSnapshot>("snapshot")).Questions.FirstOrDefault(q => q.Path.Equals(fresh, StringComparison.OrdinalIgnoreCase));
    // An antivirus can hold a file that it has never seen for ten seconds and more, before it starts.
    await Eventually(() => Task.FromResult(Run() == 0), "the new program connects before", 45);
    await s.Do("firewall.policy", new PolicyRequest(FirewallPolicy.Ask));
    await s.Do("firewall.allow", new AllowRequest(self, true));
    await s.Do("firewall.allow", new AllowRequest(fresh, false)); // The first check above made it known.
    var allowed = (await s.Get<NexusSettings>("settings")).AllowedApps;
    Say($"    allowed from the start: {allowed.Count} programs");
    Check(allowed.Count > 0 && await Reach("1.1.1.1", 443), "programs that were online before go on working");
    Check((await Dns.GetHostAddressesAsync("www.wikipedia.org")).Length > 0, "names resolve");
    Check(Svc.Run(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n", "3", "1.1.1.1").Out.Contains("TTL=", StringComparison.OrdinalIgnoreCase), "a ping, which the Windows kernel sends, works");
    Check(Run() != 0, "the new program is stopped");
    await Eventually(async () => await Question() is not null, "and a question appears", 6);
    Say($"    {await Question()}");
    await s.Do("ask.answer", new AnswerRequest(fresh, true, AnswerFor.Hour));
    Check(Run() == 0 && await Question() is null, "after a yes for an hour it connects");
    foreach (var r in (await s.Get<List<FirewallRule>>("rules")).Where(r => r.ApplicationPath == fresh)) await s.Do("rule.delete", new IdRequest(r.Id));
    Check(Run() != 0, "without the hour it is stopped again");
    await Eventually(async () => { Run(); return await Question() is not null; }, "and asks again", 20);
    await s.Do("ask.answer", new AnswerRequest(fresh, true, AnswerFor.Always));
    Check(Run() == 0, "after a yes for ever it connects");
    await s.Do("app.access", new SetAccessRequest(fresh, AppAccess.Blocked, null));
    Check(Run() != 0, "a block wins over the list");
    s.Kill();
    Check(Run() == 0, "nothing is blocked when the service is killed");
    File.Delete(fresh);
});

await Test("internet lock", async s =>
{
    Say("    the internet of this PC is off for some seconds");
    var router = physical.Gateway.ToString();
    await s.Do("lock.set", new LockRequest(true));
    Check(!await CanConnect("1.1.1.1", 443) && Curl(Ip2).Code != 0, "no program reaches the internet");
    Check(await Task.Run(() => new Ping().Send(router, 2000).Status) == IPStatus.Success, "the router still answers");
    s.Kill();
    Check(await Reach("1.1.1.1", 443), "a killed service leaves no lock behind");
    await s.StartAsync();
    await Eventually(async () => !await CanConnect("1.1.1.1", 443), "the lock is back after a restart", 15);
    await s.Do("lock.set", new LockRequest(true, 0.1));
    Check(!await CanConnect("1.1.1.1", 443), "a lock with a time works");
    await Eventually(() => CanConnect("1.1.1.1", 443), "and ends by itself", 15);
    Check((await s.Get<DashboardSnapshot>("snapshot")).Lock is null, "NEXUS shows it as ended");
});

await Test("countries and dangerous addresses", async s =>
{
    async Task<double> Delay() { var all = new List<double>(); for (int i = 0; i < 25; i++) { var t = Stopwatch.StartNew(); if (await CanConnect("1.0.0.1", 443)) all.Add(t.Elapsed.TotalMilliseconds); } all.Sort(); return all[all.Count / 2]; }
    string here = Nexus.Engine.Browser.GeoIp.Default.Find("1.1.1.1")!.Country!, other = Nexus.Engine.Browser.GeoIp.Default.Find("8.8.8.8")!.Country!;
    Say($"    1.1.1.1 is in {here}, 8.8.8.8 in {other}");
    var only = new AddressSettings { Rules = [new(Guid.NewGuid(), curl, [here])] };
    await s.Do("addresses.save", only);
    Check(Curl(Ip1).Code != 0 && await Reach("1.1.1.1", 443), "one program cannot reach a country, others can");
    await s.Do("addresses.save", only with { Allowed = ["1.1.1.1/32"] });
    Check(CurlOk(Ip1), "an allowed address stays reachable");
    if (here != other) { await s.Do("addresses.save", only); Check(await Reach("8.8.8.8", 443) && Svc.Run(curl, "-m", "6", "-k", "-sS", "-o", "NUL", "https://8.8.8.8").Code == 0, "another country is not affected"); }

    await s.Do("addresses.save", new AddressSettings());
    double quiet = await Delay();
    foreach (var codes in new string[][] { ["RU"], ["RU", "CN", "IR", "KP", "BR", "IN", "ID", "VN", "UA", "PL"], ["US", "GB", "DE", "FR", "CA", "JP", "KR", "IT", "ES", "NL"] })
    {
        // The last group would cut this PC off, so it is only for curl.
        var t = Stopwatch.StartNew();
        await s.Do("addresses.save", new AddressSettings { Rules = [new(Guid.NewGuid(), codes[0] == "US" ? curl : null, codes)] }, 120);
        double ms = t.Elapsed.TotalMilliseconds;
        Say($"    {codes.Length} countries: {(await s.Get<AddressStatus>("addresses")).Ranges} ranges in {ms:0} ms, a connection takes {await Delay():0.0} ms ({quiet:0.0} ms without)");
    }
    var off = Stopwatch.StartNew();
    await s.Do("addresses.save", new AddressSettings(), 120);
    Say($"    off in {off.ElapsedMilliseconds} ms");

    // 203.0.113.0/24 is reserved for documentation. Windows refuses at once, while an address that does not exist only times out.
    Directory.CreateDirectory(Path.Combine(s.Data, "lists"));
    await File.WriteAllLinesAsync(Path.Combine(s.Data, "lists", "drop_v4.json"), ["""{"cidr":"203.0.113.0/24","sblid":"SBL1","rir":"apnic"}""", """{"type":"metadata","records":1}"""]);
    await s.Do("addresses.save", new AddressSettings { Dangerous = true });
    var wait = Stopwatch.StartNew();
    Check(!await CanConnect("203.0.113.9", 443) && wait.ElapsedMilliseconds < 2000, "a listed address is refused at once");
    await Eventually(async () => (await s.Get<SecurityStatus>("security")).Alerts.Any(a => a is { Kind: AlertKind.DangerousAddress, Subject: "203.0.113.9" }), "and an alert names it", 8);
    s.Kill();
    Check(CurlOk(Ip1), "nothing is blocked when the service is killed");
});

await Test("modes and settings file", async s =>
{
    async Task<DashboardSnapshot> Snap() => await s.Get<DashboardSnapshot>("snapshot");
    // A real connection from outside: the small Linux of WSL is another computer for Windows. Answers to a search in the own
    // network would prove nothing, because Windows counts them as part of the connection that this PC opened.
    var wsl = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name.Contains("WSL"))?.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
    bool FromOutside() => wsl is not null && Svc.Run(Path.Combine(Environment.SystemDirectory, "wsl.exe"), "--", "nc", "-z", "-w", "2", wsl.ToString(), "135").Code == 0;
    bool outside = FromOutside();
    await s.Do("firewall.allow", new AllowRequest(self, true));
    var status = await s.Get<SituationStatus>("situations");
    var mine = new Situation { Name = "Test", Policy = FirewallPolicy.Ask, Privacy = PrivacyLevel.Basic, BlockIncoming = true, Quiet = true };
    await s.Do("situations.save", status.Settings with { Modes = [.. status.Settings.Modes, mine] });
    Check((await Snap()).Situation is null, "a mode that nobody chose does nothing");
    await s.Do("situations.set", new SituationRequest(mine.Id), 90);
    Check(await Snap() is { Policy: FirewallPolicy.Ask, Privacy: PrivacyLevel.Basic, Situation: { Quiet: true, Reason: SituationReason.Manual, Error: null } }, "a chosen mode is in force");
    if (outside) Check(!FromOutside(), "other devices do not reach this PC"); else Say("    NOT TESTED: no second system can connect to this PC here, so the block of incoming connections is not proven");
    Check(await Reach("1.1.1.1", 443) && (await Dns.GetHostAddressesAsync("example.org")).Length > 0, "this PC still reaches the internet");
    s.Kill();
    Check(await Reach("1.1.1.1", 443), "a killed service leaves nothing behind");
    if (outside) Check(FromOutside(), "and no closed door");
    await s.StartAsync();
    await Eventually(async () => await Snap() is { Situation.Reason: SituationReason.Manual, Policy: FirewallPolicy.Ask }, "the mode is back after a crash", 20);
    if (outside) await Eventually(() => Task.FromResult(!FromOutside()), "with its block of incoming connections", 20);
    await s.Do("situations.set", new SituationRequest(null), 90);
    Check(await Snap() is { Policy: FirewallPolicy.AllowByDefault, Privacy: PrivacyLevel.Off, Situation: null }, "after the mode the own settings are back");
    if (outside) Check(FromOutside(), "and other devices reach this PC again");

    status = await s.Get<SituationStatus>("situations");
    if (status.Networks.Count > 0)
    {
        await s.Do("situations.save", status.Settings with { Automatic = true, Modes = [.. status.Settings.Modes.Select(m => m.Id == mine.Id ? m with { Networks = [status.Networks[0].Name], Policy = null, Privacy = null } : m with { OnPublicNetworks = false })] }, 90);
        await Eventually(async () => (await Snap()).Situation is { Reason: SituationReason.Network }, "a mode starts by the name of the network", 20);
        await s.Do("situations.save", status.Settings with { Automatic = false }, 90);
    }

    Check(CurlOk(Ip1), "a program goes online");
    await Eventually(async () => { Curl(Ip2); return (await s.Get<List<Talk>>("talks", new TalkRequest(curl, 24))).Any(t => t.Address is "1.1.1.1" or "1.0.0.1"); }, "and is listed with its destination", 60);

    var rule = new FirewallRule { Name = "From the file", ApplicationPath = curl, RemoteCidr = "1.0.0.1/32" };
    await s.Do("rule.save", rule);
    await s.Do("addresses.save", new AddressSettings { Rules = [new(Guid.NewGuid(), curl, ["RU"])] });
    var file = await s.Get<string>("settings.export");
    await s.Do("rule.delete", new IdRequest((await s.Get<List<FirewallRule>>("rules")).Single(r => r.Name == rule.Name).Id));
    await s.Do("addresses.save", new AddressSettings());
    Check(CurlOk(Ip2), "without the rule the address is open");
    var look = await s.Get<ImportReport>("settings.import", new ImportRequest(file, false));
    Check(look.Parts.Any(p => p is { Name: "Firewall rules", Count: 1 }) && (await s.Get<List<FirewallRule>>("rules")).Count == 0, "looking into a file changes nothing");
    var report = await s.Get<ImportReport>("settings.import", new ImportRequest(file, true), 90);
    Say($"    {string.Join(", ", report.Parts.Select(p => $"{p.Name} {p.Count}"))}; failed: {string.Join("; ", report.Failed)}");
    Check(report.Failed.Count == 0 && Curl(Ip2).Code != 0 && (await s.Get<AddressStatus>("addresses")).Settings.Rules.Count == 1, "the file brings the rule and the country back");
    foreach (var bad in new[] { "", "[]", "{}", "not json", """{"nexusSettings":99}""" })
        try { await s.Do("settings.import", new ImportRequest(bad, true)); Check(false, "a wrong file is refused: " + bad); } catch (NexusException) { }
    Say("    ok   wrong files are refused");
});

await Test("private dns", async s =>
{
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.PrivateDns), 60);
    Say($"    DNS now: {NetState.Read().Dns}");
    Check(NetState.Read().Dns.Contains("127.0.0.1", StringComparison.Ordinal), "Windows uses the local proxy");
    var ips = await Dns.GetHostAddressesAsync("www.wikipedia.org");
    Check(ips.Length > 0, "names resolve");
    Check(CurlOk("https://example.com"), "browsing works");
    var st = (await s.Get<DashboardSnapshot>("snapshot")).Dns;
    await Eventually(async () => (st = (await s.Get<DashboardSnapshot>("snapshot")).Dns) is { Queries: > 0, Encrypted: true, SystemUsesProxy: true }, "queries went through an encrypted resolver");
    Say($"    resolver {st.CurrentResolver}, {st.Queries} queries, {st.AverageLatencyMs:0} ms");
    // 192.0.2.1 is reserved for documentation and never answers.
    var good = await s.Get<NexusSettings>("settings");
    string? refused = null;
    try { await s.Do("settings.save", good with { AllowPlainDnsFallback = false, CustomResolvers = [new("dead", "Dead", ResolverKind.DnsOverHttps, "dns.example", "192.0.2.1")], ResolverOrder = ["dead"] }, 60); } catch (NexusException e) { refused = e.Message; }
    Check(refused?.StartsWith("The new DNS providers", StringComparison.Ordinal) == true && (await s.Get<NexusSettings>("settings")).ResolverOrder.SequenceEqual(good.ResolverOrder), "providers that do not answer are refused");
    Svc.Run(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns");
    Check((await s.Get<DashboardSnapshot>("snapshot")).Mode == PrivacyMode.PrivateDns && (await Dns.GetHostAddressesAsync("www.wikipedia.org")).Length > 0, "and Private DNS keeps working");
    var leak = await s.Get<LeakReport>("leaks.test", null, 40);
    Say("    leak report: " + string.Join(" | ", leak.Findings));
    await s.Do("rule.save", new FirewallRule { Name = "d", Action = RuleAction.Block, Domain = "example.org" });
    Svc.Run(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns");
    Check(Curl("https://example.org").Code != 0, "blocked domain does not open");
    Check(CurlOk("https://example.com"), "other domains open");
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.Standard), 60);
    Check(NetState.Read() == before, "original DNS settings are back after switching off");
});

await Test("dns crash recovery", async s =>
{
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.PrivateDns), 60);
    s.Kill();
    Check(NetState.Read().Dns.Contains("127.0.0.1", StringComparison.Ordinal), "after a crash Windows still points at the dead proxy (the problem exists)");
    var r = Svc.Run(service, "--restore", "--data", s.Data, "--pipe", s.Pipe);
    Check(r.Code == 0 && NetState.Read() == before, "--restore repairs it");
    await s.StartAsync();
    await Eventually(async () => (await s.Get<DashboardSnapshot>("snapshot")).Mode == PrivacyMode.PrivateDns, "the restarted service turns Private DNS on again", 30);
    s.Kill();
    await s.StartAsync();
    await Eventually(async () => (await s.Get<List<Notification>>("history.notifications", new LimitRequest(20))).Any(n => n.Kind == NotificationKind.NetworkRestored), "a restart after a crash reports the repair", 20);
    await s.Do("network.restore", null, 60);
    Check(NetState.Read() == before, "restore button returns the original settings");
});

// The copy that runs without installation: nothing may stay behind, whether it ends normally, crashes, or the power goes.
await Test("portable", async s =>
{
    s.Kill();
    string data = Path.Combine(outDir, "portable-data"), pipe = "nexus-portable-" + Guid.NewGuid().ToString("N"), task = "NEXUS restore DNS " + pipe;
    if (Directory.Exists(data)) Directory.Delete(data, true);
    Process Launch() => Process.Start(new ProcessStartInfo(service, ["--portable", "--data", data, "--pipe", pipe, "--verbose"]) { UseShellExecute = false, CreateNoWindow = true })!;
    // The program that was opened copies itself to the protected folder and ends; the copy watches over the worker.
    Process Host()
    {
        using var first = Launch();
        Check(first.WaitForExit(90_000) && first.ExitCode == 0, "the opened program hands over and ends");
        // The copy may only just be starting, or its worker may not run yet. Then Windows does not tell the file of a program.
        static string? FileOf(Process p) { try { return p.MainModule?.FileName; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; } }
        Process? copy = null;
        for (int i = 0; i < 100 && copy is null; i++)
        {
            copy = Process.GetProcessesByName("Nexus.Service").Where(p => FileOf(p)?.StartsWith(data, StringComparison.OrdinalIgnoreCase) == true).MinBy(p => p.StartTime);
            if (copy is null) Thread.Sleep(100);
        }
        if (copy is null) throw new InvalidOperationException("the copy did not start");
        _ = copy.SafeHandle; // Opened now, so that Windows still tells the exit code after the end.
        return copy;
    }
    bool Task() => Svc.Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Query", "/TN", task).Code == 0;
    bool Proxy() => NetState.Read().Dns.Contains("127.0.0.1", StringComparison.Ordinal);
    // Another account may have been here first: a journal with a false DNS server, and a link that leads somewhere else.
    string elsewhere = Path.Combine(outDir, "elsewhere"), user = Environment.UserName;
    Directory.CreateDirectory(elsewhere); Directory.CreateDirectory(data);
    File.WriteAllText(Path.Combine(data, "network-journal.json"), """[{"Key":"dns:planted","Kind":"dns","Data":{"name":"Planted","v4":"203.0.113.1","v6":""},"At":"2026-01-01T00:00:00+00:00"}]""");
    Svc.Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c", "mklink", "/J", Path.Combine(data, "logs"), elsewhere);
    Svc.Run(Path.Combine(Environment.SystemDirectory, "icacls.exe"), Path.Combine(data, "network-journal.json"), "/grant", "*S-1-5-11:F");
    Process? host = null;
    using var c = new Svc(service, data);
    try
    {
        host = Host();
        await c.AttachAsync(pipe);
        Check((await c.Get<DashboardSnapshot>("snapshot")).Capabilities.Firewall, "the portable copy runs with all rights");
        var who = new DirectoryInfo(data).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>().Select(x => x.IdentityReference.Value).Distinct().Order();
        Check(who.SequenceEqual(["S-1-5-18", "S-1-5-32-544"]), "its data is for administrators only");
        Check(new DirectoryInfo(Path.Combine(data, "logs")).LinkTarget is null && !Directory.EnumerateFileSystemEntries(elsewhere).Any(), "a planted link is gone and nothing was written behind it");
        Check(Directory.GetFiles(data, "network-journal.json.not-trusted-*").Length == 1, "a planted journal is put aside");
        Check(new[] { host.Id, c.ServerId() }.All(id => Process.GetProcessById(id).MainModule!.FileName.StartsWith(Path.Combine(data, "program"), StringComparison.OrdinalIgnoreCase)), "both parts with rights run from the protected folder");
        Check(ServicePipe.IsTrusted(c.Connection), "the pipe belongs to the administrators");
        Check(!Task() && NetState.Read() == before, "starting changes nothing");
        await c.Do("mode.set", new SetModeRequest(PrivacyMode.PrivateDns), 60);
        Check(Proxy() && Task(), "Private DNS is on, and the restore task stands by");

        int old = c.ServerId();
        Process.GetProcessById(old).Kill();
        await Eventually(async () => { try { await c.AttachAsync(pipe); return c.ServerId() != old && (await c.Get<DashboardSnapshot>("snapshot")).Mode == PrivacyMode.PrivateDns && Proxy(); } catch (IOException) { return false; } }, "after a crash it starts again and turns Private DNS on again", 40);

        host.Kill(); host.WaitForExit();
        Process.GetProcessById(c.ServerId()).Kill();
        await System.Threading.Tasks.Task.Delay(500);
        Check(Proxy() && Task(), "as after a power cut: Windows points at a proxy that is gone");
        Svc.Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Run", "/TN", task);
        await Eventually(() => System.Threading.Tasks.Task.FromResult(NetState.Read() == before && !Task()), "the task of the next boot puts DNS back and removes itself", 30);

        host = Host();
        await c.AttachAsync(pipe);
        await Eventually(async () => (await c.Get<DashboardSnapshot>("snapshot")).Mode == PrivacyMode.PrivateDns && Proxy(), "the next start continues with the saved settings", 40);
        using (var second = Launch()) Check(second.WaitForExit(10_000) && second.ExitCode == 0 && !host.HasExited, "a second start does nothing");
        await c.Do(Portable.ExitCommand);
        Check(host.WaitForExit(30_000) && Svc.ExitCodeOf(host) == 0, "Exit ends both parts");
        Check(!Portable.Running(pipe), "and nobody answers any more");
        Check(NetState.Read() == before && !Task(), "and everything is as before");
    }
    finally
    {
        // Also when the test ended before it knew them: nothing of it may go on running.
        foreach (var p in Process.GetProcessesByName("Nexus.Service").OrderBy(p => p.StartTime)) try { if (p.MainModule!.FileName.StartsWith(data, StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        Svc.Run(service, "--restore", "--data", data, "--pipe", pipe);
        if (Task()) Svc.Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Delete", "/TN", task, "/F");
    }
}, 200);

await Test("split tunnel", async s =>
{
    await Consent(s);
    var direct = Curl("https://speed.cloudflare.com/__down?bytes=3000000", "-m", "40");
    await s.Do("routing.save", new RoutingRule { Match = RouteMatch.Domain, Pattern = "example.com", Target = RouteTarget.Block }, 60);
    var snap = await s.Get<DashboardSnapshot>("snapshot");
    Check(snap.Tunnel is { State: TunnelState.Up, Nature: TunnelNature.LocalInterception }, "engine is up and calls itself local, not a VPN");
    Check(NetConfig.RouteTo(IPAddress.Parse("1.1.1.1")) != physical.Luid, "default route leads into the engine");
    Check(Curl("https://example.com").Code != 0, "blocked domain fails");
    Check(CurlOk(Ip1), "other traffic passes through the engine");
    using (var u = new UdpClient())
    {
        await u.SendAsync(DnsQuery("example.net"), "1.1.1.1", 53);
        var a = await u.ReceiveAsync(new CancellationTokenSource(5000).Token);
        Check(a.Buffer.Length > 30, "UDP passes through the engine");
    }
    var via = Curl("https://speed.cloudflare.com/__down?bytes=3000000", "-m", "40");
    Say($"    3 MB direct: {direct.Out} | through engine: {via.Out}");
    Check(via.Code == 0, "3 MB arrives complete");
    await s.Do("routing.save", new RoutingRule { Match = RouteMatch.Application, Pattern = curl, Target = RouteTarget.Block }, 60);
    Check(Curl(Ip1).Code != 0, "application rule applies to curl");
    Check(await Reach("1.1.1.1", 443), "application rule does not apply to this program");
    s.Kill();
    await Eventually(() => Task.FromResult(Curl(Ip1).Code == 0), "killed service: traffic flows normally again");
});

await Test("socks tunnel and kill switch", async s =>
{
    await Consent(s);
    Check(CurlOk(Ip1, "--interface", PhysicalIp()), "a program can bind itself to the normal connection before the tunnel starts");
    int port;
    var proxy = LocalServer.Socks5("user", "pass");
    port = proxy.Port;
    try
    {
        var p = await s.Get<TunnelProfile>("profile.proxy", new SaveProxyRequest(null, "Test proxy", ProfileKind.Socks5, "127.0.0.1", port, "user", "pass", false));
        // This program hosts the proxy, so its own traffic must leave directly. This is the split tunneling rule for applications.
        await s.Do("routing.save", new RoutingRule { Match = RouteMatch.Application, Pattern = self, Target = RouteTarget.Direct }, 60);
        await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { ActiveProfileId = p.Id, KillSwitch = true }, 60);
        await s.Do("mode.set", new SetModeRequest(PrivacyMode.Tunnel), 90);
        var t = (await s.Get<DashboardSnapshot>("snapshot")).Tunnel;
        Check(t is { State: TunnelState.Up, Nature: TunnelNature.ExternalProxy, KillSwitchArmed: true }, "tunnel is up with the kill switch");
        proxy.Log.Clear();
        var c = Curl(Ip2);
        Say($"    curl via proxy: {c}; proxy saw: {string.Join(", ", proxy.Log)}");
        Check(c.Code == 0 && proxy.Log.Any(x => x.Contains("1.0.0.1", StringComparison.Ordinal)), "curl really went through the proxy");
        Check(Curl(Ip1, "--interface", PhysicalIp()).Code != 0, "kill switch blocks a socket that bypasses the tunnel");
        var leak = await s.Get<LeakReport>("leaks.test", null, 40);
        Say("    leak report: " + string.Join(" | ", leak.Findings));
        Check(leak.RouteLeak == false, "leak test finds no route leak");

        proxy.Dispose();
        Check(Curl(Ip2).Code != 0, "proxy down: traffic stops instead of leaking");
        await Eventually(async () => (await s.Get<DashboardSnapshot>("snapshot")).Tunnel.State is TunnelState.Degraded or TunnelState.Down, "the failure is noticed", 30);
        await Eventually(async () => (await s.Get<DashboardSnapshot>("snapshot")).Tunnel.State == TunnelState.Down, "reconnecting starts", 30);
        Check(Curl(Ip1, "--interface", PhysicalIp()).Code != 0, "kill switch holds while reconnecting");
        proxy = LocalServer.Socks5("user", "pass", port);
        await Eventually(async () => (await s.Get<DashboardSnapshot>("snapshot")).Tunnel.State == TunnelState.Up, "tunnel reconnects by itself", 45);
        await Eventually(() => Task.FromResult(Curl(Ip2).Code == 0), "traffic flows after the reconnect");
        s.Kill();
        await Eventually(() => Task.FromResult(Curl(Ip1, "--interface", PhysicalIp()).Code == 0), "killed service: kill switch is gone, the PC is not locked out");
        Svc.Run(service, "--restore", "--data", s.Data, "--pipe", s.Pipe);
    }
    finally { proxy.Dispose(); }
});

await Test("speed limits", async s =>
{
    await Consent(s);
    const string Down = "https://speed.cloudflare.com/__down?bytes=", Up = "https://speed.cloudflare.com/__up";
    static double Mbit(string curlOut) => double.Parse(curlOut.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture) * 8 / 1e6;
    var free = Curl(Down + "3000000", "-m", "60");
    double line = Mbit(free.Out);
    Say($"    without NEXUS: {line:0.0} Mbit/s");
    Check(free.Code == 0 && line > 1.6, "the line is fast enough for this test");
    var rule = new TrafficPolicy { Name = "curl", Path = curl, DownBps = 1_000_000, UpBps = 1_000_000 };
    await s.Do("traffic.save", rule);
    await s.Do("traffic.enable", new EnableRequest(true), 60);
    var snap = await s.Get<DashboardSnapshot>("snapshot");
    Check(snap.Tunnel is { State: TunnelState.Up, Nature: TunnelNature.LocalInterception }, "engine is up and calls itself local, not a VPN");
    Check(NetState.Read().Dns == before.Dns, "Windows DNS settings are untouched");
    // No download may be faster than the limit. That it is reached as well needs a line without losses at that moment, so one of three has to.
    // How exact the limit is gets measured on this PC in "engine performance".
    bool reached = false;
    for (int i = 0; i < 3 && !reached; i++)
    {
        var slow = Curl(Down + "700000", "-m", "60");
        Say($"    download with a 1 Mbit/s limit: {Mbit(slow.Out):0.00} Mbit/s, {slow}");
        Check(Mbit(slow.Out) < 1.1, "a download stays under its limit");
        reached = slow.Code == 0 && Mbit(slow.Out) > 0.7;
    }
    Check(reached, "and uses it");
    var t = await s.Get<TrafficStatus>("traffic");
    Check(t.Policies[0].Effective, "the rule is reported as active");
    // The line's own upload speed varies, so this only shows that uploads arrive and stay under the limit.
    // How exact the upload limit is gets measured on this PC in "engine performance".
    string file = Path.Combine(s.Data, "up.bin");
    File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(300_000));
    var w = Stopwatch.StartNew();
    (int Code, string Out) up = (1, "");
    for (int i = 0; i < 3; i++)
    {
        w.Restart();
        up = Curl(Up, "-m", "30", "--data-binary", "@" + file);
        Say($"    upload with a 1 Mbit/s limit: {300_000 * 8 / 1e6 / w.Elapsed.TotalSeconds:0.00} Mbit/s, {up}");
        if (up.Code == 0 && up.Out.StartsWith("200", StringComparison.Ordinal)) break;
    }
    Check(up.Code == 0 && up.Out.StartsWith("200", StringComparison.Ordinal) && 300_000 * 8 / 1e6 / w.Elapsed.TotalSeconds < 1.15, "an upload arrives and stays under its limit");
    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
    {
        w.Restart();
        var b = await http.GetByteArrayAsync(Down + "3000000");
        double other = b.Length * 8 / 1e6 / w.Elapsed.TotalSeconds;
        Say($"    another program at the same time: {other:0.0} Mbit/s");
        Check(other > Math.Min(1.5, line * 0.5), "a program without a rule is not slowed down");
    }
    await s.Do("traffic.boost", new BoostRequest(rule.Id, 5));
    var boosted = Curl(Down + "3000000", "-m", "60");
    Say($"    with the boost: {Mbit(boosted.Out):0.0} Mbit/s");
    Check(boosted.Code == 0 && Mbit(boosted.Out) > 1.3, "the boost lifts the limit without a restart");
    s.Kill();
    await Eventually(() => Task.FromResult(Curl(Ip1).Code == 0), "killed service: traffic flows normally again");
    await s.StartAsync();
    await Eventually(async () => (await s.Get<TrafficStatus>("traffic")).EngineRunning, "the restarted service enforces the limits again", 30);
    await s.Do("traffic.enable", new EnableRequest(false), 60);
    Check(NetState.Read() == before && CurlOk(Ip1), "switching off returns to the normal connection");
});

await Test("speed of sites and ports", async s =>
{
    await Consent(s);
    const string Down = "https://speed.cloudflare.com/__down?bytes=";
    static double Mbit(string curlOut) => double.Parse(curlOut.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture) * 8 / 1e6;
    async Task<double> Fastest(int bytes) { double best = 0; for (int i = 0; i < 3 && best < 1.3; i++) { var r = Curl(Down + bytes, "-m", "40"); Say($"      {r}"); if (r.Code == 0) best = Math.Max(best, Mbit(r.Out)); await Task.Delay(100); } return best; }
    await s.Do("traffic.enable", new EnableRequest(true), 60);
    Check(await Fastest(2_000_000) > 1.6, "the line is fast enough for this test");
    var rule = new TrafficPolicy { Name = "part", Target = TrafficTarget.Device, DownBps = 1_000_000, Hosts = ["cloudflare.com"] };
    await s.Do("traffic.save", rule);
    Check(await Fastest(500_000) is > 0.4 and < 1.1, "a site stays under its limit");
    await s.Do("traffic.save", rule with { Hosts = ["example.org"] });
    Check(await Fastest(2_000_000) > 1.3, "other sites do not");
    await s.Do("traffic.save", rule with { Hosts = [], Ports = "443" });
    Check(await Fastest(500_000) is > 0.4 and < 1.1, "a port stays under its limit");
    await s.Do("traffic.save", rule with { Hosts = [], Ports = "8000-9000" });
    Check(await Fastest(2_000_000) > 1.3, "other ports do not");
    await s.Do("traffic.save", rule with { Hosts = [] });
    await s.Do("traffic.save", new TrafficPolicy { Name = "full", Path = curl, Exempt = true });
    Check(await Fastest(2_000_000) > 1.3, "full speed passes the limit of the whole PC");
    var slow = Task.Run(() => Svc.Run(curl, "--ssl-revoke-best-effort", "-sS", "-m", "15", "--limit-rate", "100k", "-o", "NUL", Down + "1500000"));
    await Eventually(async () => (await s.Get<List<ConnectionInfo>>("connections")).Any(c => c.ExecutablePath?.Equals(curl, StringComparison.OrdinalIgnoreCase) == true && c.DownloadBps > 0), "a single connection shows its speed", 12);
    await slow;
    await s.Do("traffic.enable", new EnableRequest(false), 60);
});

await Test("allowance and vpn-only", async s =>
{
    var q = new QuotaPolicy { Name = "curl", Target = TrafficTarget.Application, Path = curl, Period = QuotaPeriod.Day, LimitBytes = 1_000_000, Action = QuotaAction.Block };
    await s.Do("quota.save", q);
    Check(CurlOk(Ip1), "the program works while there is allowance left");
    var d = Curl("https://speed.cloudflare.com/__down?bytes=1500000", "-m", "60");
    Say($"    curl: {d}");
    await Eventually(async () => (await s.Get<List<QuotaStatus>>("quotas"))[0].ActiveAction == QuotaAction.Block, "the allowance is used up", 20);
    Say($"    counted {(await s.Get<List<QuotaStatus>>("quotas"))[0].Used} bytes");
    Check(Curl(Ip1).Code != 0, "the program is blocked");
    Check(await Reach("1.1.1.1", 443), "other programs are not");
    Check((await s.Get<List<Notification>>("history.notifications", new LimitRequest(20))).Count(n => n.Kind is NotificationKind.QuotaReached) == 1, "one notification was sent");
    await s.Do("quota.exception", new QuotaExceptionRequest(q.Id, 5));
    Check(CurlOk(Ip1), "an exception opens it again");
    await s.Do("quota.exception", new QuotaExceptionRequest(q.Id, 0));
    Check(Curl(Ip1).Code != 0, "ending the exception blocks it again");
    await s.Do("quota.delete", new IdRequest(q.Id));
    Check(CurlOk(Ip1), "deleting the allowance opens it");

    await s.Do("vpnonly.set", new VpnOnlyRequest(curl, true));
    Check(Curl(Ip1).Code != 0, "VPN-only program without a tunnel is blocked");
    Check(await Reach("1.1.1.1", 443), "other programs are not");
    await Consent(s);
    using var proxy = LocalServer.Socks5("user", "pass");
    var p = await s.Get<TunnelProfile>("profile.proxy", new SaveProxyRequest(null, "Test proxy", ProfileKind.Socks5, "127.0.0.1", proxy.Port, "user", "pass", false));
    await s.Do("routing.save", new RoutingRule { Match = RouteMatch.Application, Pattern = self, Target = RouteTarget.Direct }, 60);
    Check(Curl(Ip1).Code != 0, "local routing alone does not count as a tunnel");
    await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { ActiveProfileId = p.Id }, 60);
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.Tunnel), 90);
    Check(CurlOk(Ip2), "it connects through the tunnel");
    Check(Curl(Ip1, "--interface", PhysicalIp()).Code != 0, "it cannot bypass the tunnel, even without a kill switch");
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.Standard), 90);
    Check(Curl(Ip1).Code != 0, "it is blocked again when the tunnel is off");
    await s.Do("vpnonly.set", new VpnOnlyRequest(curl, false));
    Check(CurlOk(Ip1), "it works again after removing the rule");
});

// Everything stays on this PC: the made-up address leads through the adapter and the engine to a local proxy, so the
// internet line does not limit the result. The extra proxy step makes the figures slightly worse than in normal use.
// The address is a private one, because tools such as NetLimiter apply their internet limits to every public address.
await Test("engine performance", async s =>
{
    await Consent(s);
    const string Fake = "10.231.77.9";
    // In its own folder, because NEXUS refuses to limit programs in the folder of its service.
    string home = Path.Combine(outDir, "probe"), probe = Path.Combine(home, "probe.exe");
    Directory.CreateDirectory(home);
    foreach (var f in Directory.EnumerateFiles(AppContext.BaseDirectory).Where(f => Path.GetExtension(f) is ".dll" or ".json")) File.Copy(f, Path.Combine(home, Path.GetFileName(f)), true);
    File.Copy(self, probe, true);
    using var source = new LocalServer(async (_, st, _, ct) => { var b = new byte[64 * 1024]; while (true) await st.WriteAsync(b, ct); });
    using var echo = LocalServer.Echo();
    long taken = 0;
    using var sink = new LocalServer(async (_, st, _, ct) => { var b = new byte[64 * 1024]; int n; while ((n = await st.ReadAsync(b, ct)) > 0) Interlocked.Add(ref taken, n); });
    using var stop = new CancellationTokenSource();
    using var flood = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); // Sends 20 Mbit/s to whoever asks.
    _ = Task.Run(async () => { while (true) { var to = (await flood.ReceiveAsync(stop.Token)).RemoteEndPoint; _ = Task.Run(async () => { var b = new byte[1250]; var t = Stopwatch.StartNew(); for (long n = 0; t.Elapsed.TotalSeconds < 6 && !stop.IsCancellationRequested;) { if (n < t.Elapsed.TotalSeconds * 2000) { await flood.SendAsync(b, to); n++; } else await Task.Delay(1); } }); } });
    int udp = ((IPEndPoint)flood.Client.LocalEndPoint!).Port;
    using var proxy = LocalServer.Socks5("user", "pass", map: (h, port) => h == Fake ? ("127.0.0.1", port) : (h, port));
    var p = await s.Get<TunnelProfile>("profile.proxy", new SaveProxyRequest(null, "Test proxy", ProfileKind.Socks5, "127.0.0.1", proxy.Port, "user", "pass", false));
    await s.Do("routing.save", new RoutingRule { Match = RouteMatch.Application, Pattern = self, Target = RouteTarget.Direct }, 60);
    await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { ActiveProfileId = p.Id }, 60);
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.Tunnel), 90);
    double Measure(string what, string host, int port, int seconds = 4)
    {
        // Some firewalls cut the first connection of an unknown program to each new port while they decide about it.
        var r = Svc.Run(probe, "--probe", what, host, port.ToString(), seconds.ToString());
        for (int i = 0; i < 3 && (r.Code == 4 || r.Out == "0"); i++) { Say($"    {what} probe was cut off, trying again: {r.Out}"); Thread.Sleep(2000); r = Svc.Run(probe, "--probe", what, host, port.ToString(), seconds.ToString()); }
        Check(r.Code == 0, $"{what} probe ran: {r.Out}");
        return double.Parse(r.Out, System.Globalization.CultureInfo.InvariantCulture);
    }
    // Other work of this PC only ever makes round trips longer, by more than the limit at times. So both ways are measured
    // next to each other, up to three times, and the quietest moment counts. A slower engine is slower every time.
    double Added()
    {
        double least = double.MaxValue;
        for (int i = 0; i < 3 && least >= 1; i++)
        {
            double with = Measure("rtt", Fake, echo.Port), bare = Measure("rtt", "127.0.0.1", echo.Port);
            Say($"    P95 round trip {with:0.00} ms, without the engine {bare:0.00} ms");
            if (with >= bare) least = Math.Min(least, with - bare); // Otherwise the comparison itself was disturbed.
        }
        return least;
    }
    double speed = Measure("tcp", Fake, source.Port), added = Added();
    Say($"    engine only: {speed:0} Mbit/s, {added:0.00} ms added");
    var rule = new TrafficPolicy { Name = "probe", Path = probe, DownBps = 10_000_000_000 };
    await s.Do("traffic.save", rule);
    await s.Do("traffic.enable", new EnableRequest(true), 60);
    double shaped = Measure("tcp", Fake, source.Port), shapedAdded = Added();
    Say($"    with traffic management: {shaped:0} Mbit/s, {shapedAdded:0.00} ms added");
    await s.Do("traffic.save", rule with { DownBps = 50_000_000 });
    double tcp50 = Measure("tcp", Fake, source.Port);
    await s.Do("traffic.save", rule with { DownBps = 5_000_000 });
    double tcp5 = Measure("tcp", Fake, source.Port), udp5 = Measure("udp", Fake, udp);
    Say($"    limits: 50 -> {tcp50:0.0}, 5 -> {tcp5:0.00} (TCP), {udp5:0.00} (UDP) Mbit/s");
    await s.Do("traffic.save", rule with { DownBps = null, UpBps = 5_000_000 });
    Measure("up", Fake, sink.Port, 1);
    // Counted where the data arrives. The first second is left out because buffers fill at full speed.
    var sending = Task.Run(() => Svc.Run(probe, "--probe", "up", Fake, sink.Port.ToString(), "7"));
    await Task.Delay(2000);
    long mark = Interlocked.Read(ref taken); var span = Stopwatch.StartNew();
    await Task.Delay(4000);
    double up5 = (Interlocked.Read(ref taken) - mark) * 8 / 1e6 / span.Elapsed.TotalSeconds;
    var sent = await sending;
    Say($"    upload limit: 5 -> {up5:0.00} Mbit/s, {sent}");
    stop.Cancel();
    Check(sent.Code == 0 && up5 is > 4.2 and < 5.5, "the upload limit is exact");
    Check(tcp50 is > 42 and < 55 && tcp5 is > 4.2 and < 5.5 && udp5 is > 4.0 and < 5.5, "limits are exact for TCP and UDP");
    Check(Math.Min(speed, shaped) >= 300, "at least 300 Mbit/s");
    Check(Math.Max(added, shapedAdded) < 1, "less than 1 ms added at P95");
});

await Test("security", async s =>
{
    async Task<SecurityStatus> Now() => await s.Get<SecurityStatus>("security");
    var x = await s.Get<SecurityStatus>("security.scan", null, 30);
    foreach (var c in x.Checks.Where(c => c.Level != CheckLevel.Good && c.Id != "host-name")) Say($"    {c.Level}: {c.Title} {(c.Id is "hosts" or "dns" ? "" : c.Detail)}");
    Check(x.Checks.Single(c => c.Id == "nexus-firewall").Level == CheckLevel.Good, "the state of this PC is read");
    Check(x.Listeners.Any(l => l is { Port: 135, Path: not null }), "open ports are listed with their program");
    Check(x.Privacy.Single(p => p.Party == Party.InternetProvider).Items[0].Seen == Seen.Yes, "without protection the provider sees the sites");
    var mtu = await s.Get<MtuResult>("security.mtu", null, 60);
    Say($"    MTU {mtu.Mtu}, adapter {mtu.AdapterMtu}, silent {mtu.Silent}");
    Check(mtu.Mtu is >= 1200 and <= 1500 && mtu.AdapterMtu is not null, "the packet size is measured");

    // Lists: a real download, a real query through Windows, and an exception.
    await s.Do("security.lists", new BlocklistSettings { Lists = ["ads", "threats"] });
    await Eventually(async () => (x = await Now()).Lists.Count(l => l.Entries > 50_000) == 2, "both public lists are downloaded", 60);
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.PrivateDns), 60);
    async Task<bool> Resolves(string h) { Svc.Run(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns"); try { return (await Dns.GetHostAddressesAsync(h)).Length > 0; } catch (SocketException) { return false; } }
    Check(!await Resolves("www.criteo.com") && await Resolves("example.com"), "a listed site is not answered, others are");
    x = await Now();
    Check(x.ListBlocks > 0 && x.Privacy.Single(p => p.Party == Party.InternetProvider).Items[0].Seen == Seen.Partly, "the report follows Private DNS");
    await s.Do("security.lists", new BlocklistSettings { Lists = ["ads", "threats"], Allowed = ["*.criteo.com"] });
    Check(await Resolves("www.criteo.com"), "an exception opens the site again");
    await s.Do("mode.set", new SetModeRequest(PrivacyMode.Standard), 60);

    // An unsigned program in the temporary folder that contacts many addresses on the file sharing port.
    string dir = Path.Combine(Path.GetTempPath(), "nexus-system-test"), tool = Path.Combine(dir, "tool.exe");
    Directory.CreateDirectory(dir);
    try
    {
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f => Path.GetFileName(f).StartsWith("Nexus.SystemTests.", StringComparison.Ordinal) || Path.GetExtension(f) == ".dll")) File.Copy(f, f.EndsWith("Nexus.SystemTests.exe", StringComparison.Ordinal) ? tool : Path.Combine(dir, Path.GetFileName(f)), true);
        using var many = Process.Start(new ProcessStartInfo(tool, ["--probe", "many", "192.0.2.1", "445", "90"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            await Eventually(async () => (await Now()).Alerts.Any(a => a.Kind == AlertKind.RunsFromTemp && a.Subject.Equals(tool, StringComparison.OrdinalIgnoreCase)), "an unsigned program from the temporary folder is reported", 70);
            await Eventually(async () => (await Now()).Alerts.Any(a => a.Kind == AlertKind.ManyTargets && a.Subject.Equals(tool, StringComparison.OrdinalIgnoreCase)), "so are connections to many devices", 30);
        }
        finally { if (!many.HasExited) many.Kill(); many.WaitForExit(5000); }
        var alert = (await Now()).Alerts.First(a => a.Kind == AlertKind.RunsFromTemp);
        await s.Do("security.alert", new AlertRequest(alert.Id, true));
        Check((await Now()).Alerts.Single(a => a.Id == alert.Id).Known, "a known alert stays known");
        Check((await s.Get<List<Notification>>("history.notifications", new LimitRequest(50))).Count(n => n.Kind == NotificationKind.SecurityAlert && n.Subject?.Equals(tool, StringComparison.OrdinalIgnoreCase) == true) == 2, "each alert notified once");
    }
    finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
});

await Test("gaming", async s =>
{
    // The probe takes the name of a known game and keeps one connection busy with small web requests.
    string game = Path.Combine(outDir, "game", "cs2.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(game)!);
    foreach (var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f => Path.GetFileName(f).StartsWith("Nexus.SystemTests.", StringComparison.Ordinal) || Path.GetExtension(f) == ".dll")) File.Copy(f, f.EndsWith("Nexus.SystemTests.exe", StringComparison.Ordinal) ? game : Path.Combine(Path.GetDirectoryName(game)!, Path.GetFileName(f)), true);
    async Task<Process> Play()
    {
        for (int i = 0; ; i++)
        {
            var g = Process.Start(new ProcessStartInfo(game, ["--probe", "play", "1.1.1.1", "80", "100"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            await Task.Delay(3000);
            if (!g.HasExited || i == 3) return g; // A firewall may cut the first connection of an unknown program.
            Say($"    the test game was cut off, trying again: {g.StandardOutput.ReadToEnd()}");
        }
    }
    async Task<ActiveGame?> Active() => (await s.Get<GamingStatus>("gaming")).Active;
    async Task Measured(string what)
    {
        try { await Eventually(async () => await Active() is { Source: LatencySource.Connection, Latency.Samples: >= 5 }, what, 45); }
        catch { var a = await Active(); Say($"    seen: {a?.Server} {a?.Source} {a?.Note} {a?.Latency} router {a?.Router}"); throw; }
    }
    await s.Do("gaming.settings", new GamingSettings { Profile = GamingProfile.Competitive });
    var settings = await s.Get<NexusSettings>("settings");
    await s.Do("settings.save", settings with { DriverConsent = true, LinkDownBps = 8_000_000, LinkUpBps = 4_000_000 });

    using (var play = await Play())
    {
        await Eventually(async () => await Active() is { Game.Name: "Counter-Strike 2" }, "the game is noticed", 15);
        await Measured("Windows measures the connection of the game");
        var a = (await Active())!;
        var ping = (await new Ping().SendPingAsync(IPAddress.Parse("1.1.1.1"), 2000)).RoundtripTime;
        Say($"    server {a.Server}: median {a.Latency.Median:0.0} ms, jitter {a.Latency.Jitter:0.0} ms; ordinary ping {ping} ms; router {a.Router.Median:0.0} ms");
        Check(a.Server == "1.1.1.1:80" && a.Latency.Median is > 0.3 and < 1000, "the right server, with a plausible figure");
        Check(a is { BackgroundReduced: false, BackgroundNote: not null }, "it says that nothing is held back yet, and why");
        string? refused = null;
        try { await s.Do("traffic.enable", new EnableRequest(true), 60); } catch (NexusException e) { refused = e.Message; }
        Check(refused?.StartsWith("A game is running", StringComparison.Ordinal) == true && !play.HasExited, "the engine is not started under a running game");
        play.Kill();
    }
    await Eventually(async () => await Active() is null, "the end of the game is noticed", 25);

    await s.Do("traffic.enable", new EnableRequest(true), 60);
    using (var play = await Play())
    {
        await Eventually(async () => await Active() is { BackgroundReduced: true, BackgroundDownBps: 1_200_000 }, "other programs are held back with Traffic Management", 15);
        await Measured("the real connection is measured behind the packet engine");
        var a = (await Active())!;
        Say($"    through the engine: median {a.Latency.Median:0.0} ms");
        Check(a.Latency.Median > 0.3, "not the connection inside this PC");
        // The share is for all other programs together, so what the browser of the user loads meanwhile comes out of it too.
        async Task<long> Loaded() => (await s.Get<List<AppTraffic>>("apps")).Where(x => x.ExecutablePath is { } p && !p.Equals(game, StringComparison.OrdinalIgnoreCase) && !p.Equals(service, StringComparison.OrdinalIgnoreCase)).Sum(x => x.BytesReceived ?? 0);
        long loaded = await Loaded();
        var clock = Stopwatch.StartNew();
        var r = Curl("https://speed.cloudflare.com/__down?bytes=2000000", "-m", "40");
        double seconds = clock.Elapsed.TotalSeconds;
        await Task.Delay(1500); // The counters are updated once a second.
        double all = (await Loaded() - loaded) * 8 / 1e6 / seconds;
        Say($"    another program: {r}; all other programs together: {all:0.00} Mbit/s");
        var speed = double.Parse(r.Out.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture) * 8 / 1e6;
        Check((r.Code == 0 || r.Code == 28 && all - speed > 0.2) && speed < 1.5 && Math.Max(speed, all) > 0.7, "other programs get their share of 1.2 Mbit/s and not more");
        play.Kill();
    }
    await Eventually(async () => await Active() is null && (await s.Get<TrafficStatus>("traffic")).Policies.Count == 0, "the limits end with the game", 25);
    var lab = await s.Get<LabReport>("gaming.lab", new LabRequest("1.1.1.1", null, 10_000_000), 90);
    foreach (var x in lab.Results) Say($"    {x.Case}: quiet {x.Idle.Median:0.0}/{x.Idle.P95:0.0} ms, full {x.Load.Median:0.0}/{x.Load.P95:0.0} ms, {x.ThroughputBps / 1e6:0.0} Mbit/s, {x.Bytes / 1e6:0.0} MB {x.Error}");
    Say($"    {lab.Best}: {lab.Verdict}");
    Check(lab.Results[0] is { Error: null, Idle.Median: not null, Load.Median: not null } && lab.Results[1] is { Error: null }, "both direct cases are measured while the engine runs");
    Check(lab.Results.All(x => x.Bytes <= 10_000_000) && lab.Results[2].Error is not null, "no more data than allowed, and no VPN figure without a VPN");
    await s.Do("traffic.enable", new EnableRequest(false), 60);
});

await Test("automation", async s =>
{
    // A program that really fills the line, with about 200 MB from a public speed test file. The entered speed is 40% too high
    // on purpose, because with the right one Traffic Management leaves nothing to do. NEXUS_LINE_MBIT names the real speed.
    int lineMbit = int.TryParse(Environment.GetEnvironmentVariable("NEXUS_LINE_MBIT"), out var n) ? n : 20;
    string loader = Path.Combine(outDir, "loader", "loader.exe");
    Directory.CreateDirectory(Path.GetDirectoryName(loader)!);
    foreach (var f in Directory.GetFiles(AppContext.BaseDirectory).Where(f => Path.GetFileName(f).StartsWith("Nexus.SystemTests.", StringComparison.Ordinal) || Path.GetExtension(f) == ".dll")) File.Copy(f, f.EndsWith("Nexus.SystemTests.exe", StringComparison.Ordinal) ? loader : Path.Combine(Path.GetDirectoryName(loader)!, Path.GetFileName(f)), true);
    async Task<IntelligenceStatus> Now() => await s.Get<IntelligenceStatus>("intelligence");
    await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { DriverConsent = true, LinkDownBps = lineMbit * 14 / 10 * 1_000_000L, LinkUpBps = 5_000_000 });
    await s.Do("traffic.enable", new EnableRequest(true), 60);
    await s.Do("intelligence.settings", new IntelligenceSettings { Ping = true });
    await Eventually(async () => (await Now()).Now.DelayMs is not null, "the quiet line is measured", 60);
    Say($"    quiet: {(await Now()).Condition}, extra delay {(await Now()).Now.DelayMs:0} ms, router {(await Now()).Now.RouterMs:0.0} ms");
    using var load = Process.Start(new ProcessStartInfo(loader, ["--probe", "load", "0.0.0.0", "443", "140"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
    try
    {
        IntelligenceStatus x = await Now();
        void Loading() { if (load.HasExited) Check(false, "the line stays full: " + load.StandardOutput.ReadToEnd()); }
        try { await Eventually(async () => { Loading(); return (x = await Now()).Advice.Any(a => a is { Appliable: true, Automatic: true }); }, "the download that fills the line is named", 45); }
        // Public servers slow an address down after a while. Then the line is not full and there is nothing to judge.
        catch (InvalidOperationException) when (!load.HasExited && x.Now.DownBps < lineMbit * 0.7e6) { throw new SkippedException($"the download server delivered only {x.Now.DownBps / 1e6:0.0} Mbit/s, which does not fill a line of {lineMbit} Mbit/s"); }
        // Some lines stay quick while they are full. Then nothing has to wait, and "busy" without advice is the right answer.
        catch (InvalidOperationException) when (!load.HasExited && x is { Condition: NetworkCondition.Busy, Now.DelayMs: < NetworkJudge.HighDelayMs }) { throw new SkippedException($"the line is full, but its extra delay is only {x.Now.DelayMs:0} ms, and advice starts at {NetworkJudge.HighDelayMs:0} ms"); }
        finally { Say($"    under load: {x.Condition}, extra delay {x.Now.DelayMs:0} ms, {x.Now.DownBps / 1e6:0.0} Mbit/s; {string.Join(" | ", x.Advice.Select(a => a.Title + ": " + a.Reason))}"); }
        Check(x.Advice.Any(a => a.Id == "line-high"), "so is the line speed that was entered too high");
        Check(x.Actions.Count == 0 && x.Policies.Count == 0, "a recommendation changes nothing");
        await s.Do("intelligence.settings", new IntelligenceSettings { Level = AutomationLevel.Automatic });
        await Eventually(async () => (x = await Now()).Actions is [{ Automatic: true, State: ActionState.Measuring }] && x.Policies is [{ DownBps: not null }], "the automatic level holds it back", 15);
        await Eventually(async () => { Loading(); return (x = await Now()).Actions[0].State != ActionState.Measuring; }, "the effect is judged after a minute", 80);
        var a = x.Actions[0];
        double speed = (await s.Get<List<AppTraffic>>("apps")).Where(p => loader.Equals(p.ExecutablePath, StringComparison.OrdinalIgnoreCase)).Sum(p => p.DownloadBps ?? 0); // Other programs of this PC are not limited.
        Say($"    {a.Title}: {a.State}, before {a.BeforeMs:0} ms, after {a.AfterMs:0} ms, {a.Result} Limit {a.DownBps / 1e6:0.0}, now {speed / 1e6:0.0} Mbit/s");
        Check(a.State == ActionState.Active ? a.AfterMs < a.BeforeMs * 0.8 && speed < a.DownBps * 1.25 : a.State == ActionState.NoGain && x.Policies.Count == 0, "it stays only because it helped");
        if (a.State == ActionState.Active) await s.Do("intelligence.undo", new IdRequest(a.Id));
        x = await Now();
        Check(x.Policies.Count == 0 && !x.Actions[0].Open && !x.Advice.Any(v => v.Id == a.Rule), "undone, and not tried again today");
        Check((await s.Get<List<Notification>>("history.notifications", new LimitRequest(50))).Count(n => n.Kind == NotificationKind.Automation) == 1, "one notification for one action");
    }
    finally { if (!load.HasExited) load.Kill(); load.WaitForExit(5000); }
    await s.Do("traffic.enable", new EnableRequest(false), 60);
});

await Test("wireguard tunnel", async s =>
{
    await Consent(s);
    var (serverKey, clientKey) = (Keys.New(), Keys.New());
    int port = Random.Shared.Next(41000, 48000);
    string psk = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    using var server = new WireGuardAdapter("NEXUS Test Server", Guid.NewGuid());
    server.Configure(new WireGuardConfig { PrivateKey = serverKey.Private, Addresses = [], ListenPort = port, PeerPublicKey = clientKey.Public, PresharedKey = psk, EndpointHost = "127.0.0.1", EndpointPort = 9, AllowedIps = [new Cidr(IPAddress.Parse("10.66.0.2"), 32)] }, new IPEndPoint(IPAddress.Loopback, 9));
    server.SetUp(true);
    // The same form that "nexus-gateway add" prints.
    string Conf(string serverPublic) => $"[Interface]\nPrivateKey = {clientKey.Private}\nAddress = 10.66.0.2/32, fd86:6e78::2/128\nDNS = 1.1.1.1\nMTU = 1420\n\n[Peer]\nPublicKey = {serverPublic}\nPresharedKey = {psk}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = 127.0.0.1:{port}\nPersistentKeepalive = 5\n";
    var good = await s.Get<TunnelProfile>("profile.import", new ImportWireGuardRequest("Home", Conf(serverKey.Public)));
    var bad = await s.Get<TunnelProfile>("profile.import", new ImportWireGuardRequest("Wrong key", Conf(Keys.New().Public)));
    Say($"    test handshake: {await s.Get<double>("profile.test", new IdRequest(good.Id)):0} ms");
    await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { ActiveProfileId = bad.Id, KillSwitch = true }, 60);
    string? error = null;
    try { await s.Do("mode.set", new SetModeRequest(PrivacyMode.Tunnel), 60); } catch (NexusException e) { error = e.Message; }
    Say($"    wrong key: {error}");
    Check(error?.Contains("did not answer", StringComparison.Ordinal) == true, "wrong server key is reported as a failure");
    Check(CurlOk(Ip1), "the normal connection still works after the failure");

    await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { ActiveProfileId = good.Id }, 60);
    // The test server has no internet exit, so encrypted DNS cannot work; only the tunnel itself is checked here.
    await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { AllowPlainDnsFallback = true }, 60);
    string? dns = null;
    try { await s.Do("mode.set", new SetModeRequest(PrivacyMode.Tunnel), 90); } catch (NexusException e) { dns = e.Message; }
    Say($"    mode result: {dns ?? "ok"}");
    if (dns is not null) { Check(dns.Contains("DNS", StringComparison.Ordinal), "only DNS failed, because the test server has no internet"); Check(CurlOk(Ip1), "everything was undone"); }
    // The tunnel itself, without the DNS part.
    var link = new TunnelManager(new OneProfile(good, WireGuardConfig.Parse(Conf(serverKey.Public))), new NoFirewall(), new Nexus.Infrastructure.NetworkJournal(Path.Combine(s.Data, "t.json")), new Notifier(TimeProvider.System), TimeProvider.System, self, Microsoft.Extensions.Logging.Abstractions.NullLogger<TunnelManager>.Instance);
    await using (link)
    {
        await link.StartAsync(new TunnelPlan { ProfileId = good.Id }, default);
        Check(link.Status is { State: TunnelState.Up, Nature: TunnelNature.ExternalWireGuard, LastHandshake: not null }, "handshake completed, tunnel is up");
        Check(NetConfig.RouteTo(IPAddress.Parse("1.1.1.1")) != physical.Luid, "default route leads into WireGuard");
        ulong rx = server.Stats().RxBytes;
        // Fifty at a time, and again if some were lost: UDP promises nothing.
        using var u = new UdpClient();
        async Task<bool> Arrived() { for (int i = 0; i < 50; i++) await u.SendAsync(new byte[1000], "8.8.8.8", 4321); await Task.Delay(300); return server.Stats().RxBytes - rx > 50_000; }
        await Eventually(Arrived, "the server decrypts the traffic that programs send to the internet");
        Say($"    server received {server.Stats().RxBytes - rx} bytes");
    }
    // The panel names a server at another address while the kill switch is on. 192.0.2.1 is reserved and never answers.
    var source = new OneProfile(good, WireGuardConfig.Parse(Conf(serverKey.Public)));
    var wall = new NoFirewall();
    await using (var moved = new TunnelManager(source, wall, new Nexus.Infrastructure.NetworkJournal(Path.Combine(s.Data, "m.json")), new Notifier(TimeProvider.System), TimeProvider.System, self, Microsoft.Extensions.Logging.Abstractions.NullLogger<TunnelManager>.Instance))
    {
        await moved.StartAsync(new TunnelPlan { ProfileId = good.Id, KillSwitch = true }, default);
        Check(wall.Allowed is [{ Port: var p }] && p == port && wall.Engaged, "the kill switch lets the first server through");
        int released = wall.Released;
        source.Config = WireGuardConfig.Parse(Conf(serverKey.Public).Replace($"127.0.0.1:{port}", "192.0.2.1:51820", StringComparison.Ordinal));
        await moved.RebuildAsync();
        await Eventually(() => Task.FromResult(wall.Allowed is [{ Port: 51820 }] && moved.Status.State != TunnelState.Up), "the new server is let through before it has answered", 6);
        Check(wall.Engaged && wall.Released == released, "the kill switch never opened");
        source.Config = WireGuardConfig.Parse(Conf(serverKey.Public));
        await moved.RebuildAsync();
        await Eventually(() => Task.FromResult(wall.Allowed is [{ Port: var q }] && q == port && moved.Status.State == TunnelState.Up), "back at the first server the tunnel stands again", 30);
    }
    Check(CurlOk(Ip1), "normal connection is back after disconnecting");
});

if (ran == 0) { Say($"NO TEST RAN: nothing matches \"{filter}\""); return 3; }
Say(failed == 0 ? skipped == 0 ? "ALL PASSED" : $"NO FAILURE, {skipped} SKIPPED" : $"{failed} FAILED");
return failed == 0 ? 0 : 1;

static string PhysicalIp()
{
    int index = (int)NetConfig.Physical([])!.Index;
    return NetworkInterface.GetAllNetworkInterfaces().First(n => n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties()?.Index == index)
        .GetIPProperties().UnicastAddresses.First(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Address.ToString();
}
static async Task Consent(Svc s) => await s.Do("settings.save", await s.Get<NexusSettings>("settings") with { DriverConsent = true });
static byte[] DnsQuery(string name)
{
    var b = new List<byte> { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
    foreach (var l in name.Split('.')) { b.Add((byte)l.Length); b.AddRange(System.Text.Encoding.ASCII.GetBytes(l)); }
    b.AddRange([0, 0, 1, 0, 1]);
    return [.. b];
}

/// <summary>A separate program for the tests, so that rules can tell it apart from the test itself. Prints one number.</summary>
static class Probe
{
    public static async Task<int> Run(string kind, string host, int port, int seconds)
    {
        var to = new IPEndPoint(IPAddress.Parse(host), port);
        double result;
        var t = Stopwatch.StartNew();
        double warm = 0.8, from = 0;
        long bytes = 0;
        if (kind == "many")
        {
            // 192.0.2.0/24 is reserved for documentation, so nobody is contacted.
            var all = Enumerable.Range(1, 40).Select(i => { var c = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); _ = c.ConnectAsync(IPAddress.Parse($"192.0.2.{i}"), port); return c; }).ToList();
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            foreach (var c in all) c.Dispose();
            result = all.Count;
        }
        else if (kind == "load")
        {
            using var web = new HttpClient();
            // A server that refuses more downloads is left alone at once, and the test says why it could not go on.
            HttpRequestException? refused = null;
            async Task Pull() { var b = new byte[64 * 1024]; while (t.Elapsed.TotalSeconds < seconds && refused is null) { try { using var r = await web.GetStreamAsync(new Uri("https://proof.ovh.net/files/1Gb.dat")); int n; while ((n = await r.ReadAsync(b)) > 0) Interlocked.Add(ref bytes, n); } catch (HttpRequestException e) when (e.StatusCode is not null) { refused = e; } catch (HttpRequestException) { await Task.Delay(1000); } catch (IOException) { await Task.Delay(1000); } } }
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Pull()));
            if (refused is not null) { Console.Write($"the download server refused after {bytes / 1e6:0} MB: {refused.Message}"); return 5; }
            result = bytes / 1e6;
        }
        else if (kind == "udp")
        {
            using var u = new UdpClient();
            await u.SendAsync(new byte[] { 1 }, to);
            using var end = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            try { while (true) { var r = await u.ReceiveAsync(end.Token); if (t.Elapsed.TotalSeconds < warm) from = t.Elapsed.TotalSeconds; else bytes += r.Buffer.Length; } } catch (OperationCanceledException) { }
            result = bytes * 8 / 1e6 / (t.Elapsed.TotalSeconds - from);
        }
        else
        {
            using var c = new TcpClient { NoDelay = true };
            await c.ConnectAsync(to);
            double connect = t.Elapsed.TotalSeconds;
            if (connect > 2) { Console.Write($"connecting took {connect:0.0} s"); return 4; }
            t.Restart();
            var s = c.GetStream();
            if (kind == "play")
            {
                var b = new byte[16 * 1024];
                while (t.Elapsed.TotalSeconds < seconds) { await s.WriteAsync("GET /robots.txt HTTP/1.1\r\nHost: 1.1.1.1\r\n\r\n"u8.ToArray()); if (await s.ReadAsync(b) == 0) return 3; await Task.Delay(500); }
                result = 0;
            }
            else if (kind == "up")
            {
                var b = new byte[64 * 1024];
                using var end = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
                try { while (true) { await s.WriteAsync(b, end.Token); bytes += b.Length; } } catch (OperationCanceledException) { }
                result = bytes * 8 / 1e6 / t.Elapsed.TotalSeconds;
            }
            else if (kind == "tcp")
            {
                var b = new byte[256 * 1024];
                while (t.Elapsed.TotalSeconds < seconds) { int n = await s.ReadAsync(b); if (n == 0) return 3; if (t.Elapsed.TotalSeconds < warm) from = t.Elapsed.TotalSeconds; else bytes += n; }
                result = bytes * 8 / 1e6 / (t.Elapsed.TotalSeconds - from);
            }
            else
            {
                var b = new byte[64];
                var l = new List<double>();
                while (t.Elapsed.TotalSeconds < seconds) { long x = Stopwatch.GetTimestamp(); await s.WriteAsync(b); await s.ReadExactlyAsync(b); l.Add(Stopwatch.GetElapsedTime(x).TotalMilliseconds); await Task.Delay(2); }
                if (l.Count < 200) { Console.Write($"only {l.Count} round trips in {t.Elapsed.TotalSeconds:0.0} s, the longest took {(l.Count == 0 ? 0 : l.Max()):0} ms, connected after {connect * 1000:0} ms"); return 5; }
                result = l.Skip(20).Order().ElementAt((int)((l.Count - 20) * 0.95));
            }
        }
        Console.Write(result.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        return 0;
    }
}

sealed record NetState(string Dns, string Routes)
{
    public static NetState Read() => new(
        string.Join("; ", NetworkInterface.GetAllNetworkInterfaces().Where(n => n.GetIPProperties().GatewayAddresses.Count > 0 && n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).OrderBy(n => n.Id, StringComparer.Ordinal)
            .Select(n => $"{n.Name}={string.Join(",", n.GetIPProperties().DnsAddresses)}")),
        NetConfig.RouteTo(IPAddress.Parse("1.1.1.1"))?.ToString() ?? "none");
}

/// <summary>Runs the real service executable with its own data folder and pipe.</summary>
sealed class Svc(string exe, string data, params string[] more) : IDisposable
{
    Process? _p;
    NamedPipeClientStream? _c;
    string _pipe = "nexus-system-" + Guid.NewGuid().ToString("N");
    long _id;
    public string Data => data;
    public string Pipe => _pipe;

    public async Task StartAsync()
    {
        _p = Process.Start(new ProcessStartInfo(exe, ["--data", data, "--pipe", _pipe, "--verbose", .. more]) { UseShellExecute = false, CreateNoWindow = true })!;
        _c = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await _c.ConnectAsync(20_000);
    }

    /// <summary>Uses a service that somebody else started.</summary>
    public async Task AttachAsync(string pipe)
    {
        _c?.Dispose();
        _c = new NamedPipeClientStream(".", _pipe = pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await _c.ConnectAsync(20_000);
    }
    public NamedPipeClientStream Connection => _c!;
    public int ServerId() => GetNamedPipeServerProcessId(_c!.SafePipeHandle, out uint id) ? (int)id : throw new IOException("Not connected.");
    /// <summary>.NET tells the exit code only of processes that this one has started.</summary>
    public static int ExitCodeOf(Process p) => GetExitCodeProcess(p.SafeHandle, out uint code) ? (int)code : throw new System.ComponentModel.Win32Exception();
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out uint code);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint id);

    public async Task<T> Get<T>(string method, object? body = null, int seconds = 30)
    {
        long id = ++_id;
        await IpcProtocol.WriteAsync(_c!, new IpcMessage { Id = id, Method = method, Body = body is null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), IpcProtocol.Json) }, default);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while (true)
        {
            var m = await IpcProtocol.ReadAsync(_c!, IpcProtocol.MaxFrame, cts.Token) ?? throw new IOException("Service closed the pipe.");
            if (m.Id != id) continue;
            if (m.Error is not null) throw new NexusException(m.Error);
            return m.Body is { } b ? b.Deserialize<T>(IpcProtocol.Json)! : default!;
        }
    }
    public Task Do(string method, object? body = null, int seconds = 30) => Get<object?>(method, body, seconds);

    public void Kill() { if (_p is { HasExited: false }) { _p.Kill(); _p.WaitForExit(5000); } _c?.Dispose(); }
    public void Dispose() => Kill();

    public static (int Code, string Out) Run(string file, params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var err = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        p.WaitForExit(60_000);
        return (p.ExitCode, (o + " " + err.Result).Trim());
    }
}

/// <summary>A condition outside of NEXUS was missing, so the test proves nothing.</summary>
sealed class SkippedException(string why) : Exception(why);

sealed class OneProfile(TunnelProfile p, WireGuardConfig c) : IProfileSource
{
    public WireGuardConfig Config = c;
    public TunnelProfile? Find(Guid id) => p.Id == id ? p : null;
    public WireGuardConfig WireGuard(Guid id) => Config;
    public ProxyCredentials Credentials(Guid id) => new(null, null);
}

/// <summary>Blocks nothing and notes what the kill switch would let through.</summary>
sealed class NoFirewall : IFirewallEngine
{
    public FirewallStatus Status => new(false, 0, 0, 0, false, null);
    public event Action<BlockedConnection>? Blocked { add { } remove { } }
    public void Apply(IReadOnlyList<FirewallRule> rules, FirewallPolicy policy, IReadOnlyList<string> allowedApps) { }
    public IReadOnlyList<IPEndPoint> Allowed = [];
    public bool Engaged;
    public int Released;
    public void EngageKillSwitch(KillSwitchPlan plan) { Allowed = plan.AllowedEndpoints; Engaged = true; }
    public void ReleaseKillSwitch() { Engaged = false; Released++; }
    public void SetDnsLeakGuard(string? allowedApp) { }
    public void SetIpv6Block(bool enabled) { }
    public void SetIpv6BlockFor(IReadOnlyList<string>? apps) { }
    public void SetQuotaBlock(IReadOnlyList<string>? apps) { }
    public void SetVpnOnly(IReadOnlyList<VpnOnlyRule> rules) { }
}

/// <summary>X25519 public key derivation (RFC 7748) for throwaway test keys. Not constant-time, never used in the product.</summary>
static class Keys
{
    static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    public static (string Private, string Public) New()
    {
        var k = RandomNumberGenerator.GetBytes(32);
        k[0] &= 248; k[31] = (byte)((k[31] & 127) | 64);
        BigInteger x2 = 1, z2 = 0, x3 = 9, z3 = 1;
        int swap = 0;
        static BigInteger M(BigInteger v) { v %= P; return v < 0 ? v + P : v; }
        for (int t = 254; t >= 0; t--)
        {
            int bit = (k[t >> 3] >> (t & 7)) & 1;
            if ((swap ^ bit) == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
            swap = bit;
            BigInteger a = M(x2 + z2), aa = M(a * a), b = M(x2 - z2), bb = M(b * b), e = M(aa - bb), c = M(x3 + z3), d = M(x3 - z3), da = M(d * a), cb = M(c * b);
            x3 = M(BigInteger.Pow(da + cb, 2)); z3 = M(9 * BigInteger.Pow(da - cb, 2));
            x2 = M(aa * bb); z2 = M(e * (aa + 121665 * e));
        }
        if (swap == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
        var u = M(x2 * BigInteger.ModPow(z2, P - 2, P)).ToByteArray(isUnsigned: true);
        Array.Resize(ref u, 32);
        return (Convert.ToBase64String(k), Convert.ToBase64String(u));
    }
}
