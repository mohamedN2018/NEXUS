using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;
using Nexus.Infrastructure;

namespace Nexus.Tests;

public class PolicyTests
{
    static readonly DateTimeOffset Now = new(2026, 5, 4, 12, 0, 0, TimeSpan.Zero);
    const string Exe = @"C:\Apps\Chat\app-1.2\chat.exe";
    static TrafficPolicy P(PolicySource s, TrafficTarget t, string? path, long? down = null, TrafficPriority? prio = null) => new() { Name = $"{s}-{t}", Source = s, Target = t, Path = path, DownBps = down, Priority = prio };
    static string[] Names(TrafficDecision d) => [.. d.Limits.Select(l => l.Name).Order(StringComparer.Ordinal)];

    [Fact]
    public void Users_quota_and_device_limits_all_apply()
    {
        var d = PolicyArbiter.Resolve([P(PolicySource.User, TrafficTarget.Device, null, 50_000_000), P(PolicySource.User, TrafficTarget.Application, Exe, 5_000_000), P(PolicySource.Quota, TrafficTarget.Application, Exe, 1_000_000)], Exe, Now);
        Assert.Equal(["Quota-Application", "User-Application", "User-Device"], Names(d));
    }

    [Fact]
    public void The_most_specific_user_rule_wins()
    {
        var d = PolicyArbiter.Resolve([P(PolicySource.User, TrafficTarget.Folder, @"C:\Apps", 1_000_000), P(PolicySource.User, TrafficTarget.Folder, @"C:\Apps\Chat\", 2_000_000)], Exe, Now);
        Assert.Equal(2_000_000, Assert.Single(d.Limits).DownBps);
        d = PolicyArbiter.Resolve([P(PolicySource.User, TrafficTarget.Application, Exe, 3_000_000), P(PolicySource.User, TrafficTarget.Folder, @"C:\Apps\Chat", 2_000_000)], Exe, Now);
        Assert.Equal(3_000_000, Assert.Single(d.Limits).DownBps);
    }

    [Theory]
    [InlineData(PolicySource.Gaming)]
    [InlineData(PolicySource.Intelligence)]
    public void Automation_never_touches_a_program_with_a_user_rule(PolicySource source)
    {
        var auto = P(source, TrafficTarget.Background, null, 1_000_000, TrafficPriority.Low);
        Assert.Equal((1, TrafficPriority.Low), (PolicyArbiter.Resolve([auto], Exe, Now).Limits.Count, PolicyArbiter.Resolve([auto], Exe, Now).Priority));
        var d = PolicyArbiter.Resolve([auto, P(PolicySource.User, TrafficTarget.Application, Exe, 9_000_000)], Exe, Now);
        Assert.Equal((9_000_000, TrafficPriority.Normal), (Assert.Single(d.Limits).DownBps, d.Priority));
        // A device-wide limit is not a decision about this program, so automation may still act.
        Assert.Equal(2, PolicyArbiter.Resolve([auto, P(PolicySource.User, TrafficTarget.Device, null, 9_000_000)], Exe, Now).Limits.Count);
    }

    [Fact]
    public void Gaming_wins_over_general_automation_and_spares_the_game()
    {
        var game = P(PolicySource.Gaming, TrafficTarget.Background, null, 2_000_000) with { Except = [@"D:\Games\Shooter"] };
        var auto = P(PolicySource.Intelligence, TrafficTarget.Background, null, 1_000_000);
        Assert.Equal(["Gaming-Background"], Names(PolicyArbiter.Resolve([auto, game], Exe, Now)));
        Assert.Empty(PolicyArbiter.Resolve([game], @"D:\Games\Shooter\bin\game.exe", Now).Limits);
        Assert.Single(PolicyArbiter.Resolve([game], null, Now).Limits);
    }

    [Fact]
    public void Boost_schedule_and_expiry()
    {
        var p = P(PolicySource.User, TrafficTarget.Application, Exe, 1_000_000);
        var auto = P(PolicySource.Intelligence, TrafficTarget.Background, null, 500_000);
        Assert.Empty(PolicyArbiter.Resolve([p with { BoostUntil = Now.AddMinutes(1) }, auto], Exe, Now).Limits);
        Assert.Single(PolicyArbiter.Resolve([p with { BoostUntil = Now }], Exe, Now).Limits);
        Assert.Empty(PolicyArbiter.Resolve([p with { ExpiresAt = Now }], Exe, Now).Limits);
        Assert.Empty(PolicyArbiter.Resolve([p with { Enabled = false }], Exe, Now).Limits);
        var t = TimeOnly.FromDateTime(Now.LocalDateTime);
        Assert.Empty(PolicyArbiter.Resolve([p with { Schedule = new RuleSchedule(127, t.AddHours(1), t.AddHours(2)) }], Exe, Now).Limits);
    }

    [Fact]
    public void Folder_matching_respects_name_borders()
    {
        Assert.True(AppPath.InFolder(@"C:\Apps\Chat", Exe));
        Assert.False(AppPath.InFolder(@"C:\Apps\Ch", Exe));
        Assert.False(AppPath.InFolder(@"C:\Apps\Chat", @"C:\Apps\Chat"));
    }

    [Fact]
    public void Validation()
    {
        var ok = P(PolicySource.User, TrafficTarget.Application, Exe, 1_000_000);
        Assert.Null(ok.Validate());
        Assert.NotNull((ok with { DownBps = 1000 }).Validate());
        Assert.NotNull((ok with { DownBps = null }).Validate());
        Assert.NotNull((ok with { Path = "chat.exe" }).Validate());
        Assert.NotNull((ok with { Target = TrafficTarget.Folder, Path = @"C:\" }).Validate());
        Assert.NotNull((ok with { Exempt = true }).Validate());
        Assert.Null((ok with { DownBps = null, Exempt = true, Hosts = ["example.com"], Addresses = ["203.0.113.0/24"], Ports = "80, 443, 5000-6000" }).Validate());
        Assert.NotNull((ok with { Hosts = ["not a site"] }).Validate());
        Assert.NotNull((ok with { Addresses = ["example.com"] }).Validate());
        foreach (var ports in new[] { "0", "70000", "9-5", "a", "1-2-3", "-5" }) Assert.NotNull((ok with { Ports = ports }).Validate());
    }

    static TrafficFlow Flow(string host = "cdn.example.com", string ip = "203.0.113.7", int port = 443, TransportProtocol t = TransportProtocol.Tcp) => new(Exe, System.Net.IPAddress.Parse(ip), port, t, host);

    [Fact]
    public void A_rule_for_some_connections_leaves_the_others_alone()
    {
        var p = P(PolicySource.User, TrafficTarget.Application, Exe, 1_000_000);
        Assert.True((p with { Hosts = ["example.com"] }).Matches(Flow()));
        Assert.False((p with { Hosts = ["example.com"] }).Matches(Flow("notexample.com")));
        Assert.False((p with { Hosts = ["example.com"] }).Matches(new TrafficFlow(Exe))); // The name is not known.
        Assert.True((p with { Addresses = ["203.0.113.0/24"] }).Matches(Flow()));
        Assert.False((p with { Addresses = ["203.0.113.0/24"] }).Matches(Flow(ip: "198.51.100.1")));
        Assert.True((p with { Ports = "80, 400-500" }).Matches(Flow()));
        Assert.False((p with { Ports = "80, 400-500" }).Matches(Flow(port: 501)));
        Assert.False((p with { Protocol = TransportProtocol.Udp }).Matches(Flow()));
        Assert.False((p with { Hosts = ["example.com"], Ports = "80" }).Matches(Flow())); // All conditions together.
    }

    [Fact]
    public void A_rule_for_a_site_applies_on_top_of_the_program()
    {
        var app = P(PolicySource.User, TrafficTarget.Application, Exe, 9_000_000, TrafficPriority.Low);
        var site = P(PolicySource.User, TrafficTarget.Application, Exe, 1_000_000, TrafficPriority.Critical) with { Name = "site", Hosts = ["example.com"] };
        var d = PolicyArbiter.Resolve([app, site], Flow(), Now);
        Assert.Equal((["User-Application", "site"], TrafficPriority.Critical), (Names(d), d.Priority), new Same());
        d = PolicyArbiter.Resolve([app, site], Flow("other.org"), Now);
        Assert.Equal((["User-Application"], TrafficPriority.Low), (Names(d), d.Priority), new Same());
    }
    sealed class Same : IEqualityComparer<(string[] A, TrafficPriority B)> { public bool Equals((string[] A, TrafficPriority B) x, (string[] A, TrafficPriority B) y) => x.A.SequenceEqual(y.A) && x.B == y.B; public int GetHashCode((string[] A, TrafficPriority B) o) => 0; }

    [Fact]
    public void Full_speed_lifts_every_limit_but_a_used_up_allowance()
    {
        TrafficPolicy device = P(PolicySource.User, TrafficTarget.Device, null, 2_000_000), quota = P(PolicySource.Quota, TrafficTarget.Application, Exe, 500_000), full = P(PolicySource.User, TrafficTarget.Application, Exe) with { Exempt = true };
        Assert.Empty(PolicyArbiter.Resolve([device, full], Exe, Now).Limits);
        Assert.Equal(["Quota-Application"], Names(PolicyArbiter.Resolve([device, quota, full], Exe, Now)));
        Assert.Single(PolicyArbiter.Resolve([device, full with { Hosts = ["example.com"] }], Flow("other.org"), Now).Limits);
        Assert.Empty(PolicyArbiter.Resolve([device, full with { Hosts = ["example.com"] }], Flow(), Now).Limits);
    }

    [Fact]
    public void A_limit_that_is_switched_off_keeps_its_number()
    {
        var p = P(PolicySource.User, TrafficTarget.Application, Exe, 1_000_000) with { DownOff = true };
        Assert.Empty(PolicyArbiter.Resolve([p], Exe, Now).Limits);
        Assert.Equal((1_000_000, null), (p.DownBps, p.LimitDown));
        Assert.Single(PolicyArbiter.Resolve([p with { UpBps = 1_000_000 }], Exe, Now).Limits);
    }
}

public class QuotaTests
{
    static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
    static QuotaPolicy Q(long limit = 1_000_000_000) => new() { Name = "q", LimitBytes = limit };

    [Theory]
    [InlineData(QuotaPeriod.Day, 1, "2026-02-03T22:30Z", "2026-02-04T00:00", "2026-02-05T00:00")] // Already the next day in Cairo.
    [InlineData(QuotaPeriod.Month, 15, "2026-02-14T12:00Z", "2026-01-15T00:00", "2026-02-15T00:00")]
    [InlineData(QuotaPeriod.Month, 15, "2026-02-15T12:00Z", "2026-02-15T00:00", "2026-03-15T00:00")]
    [InlineData(QuotaPeriod.Month, 1, "2026-12-31T12:00Z", "2026-12-01T00:00", "2027-01-01T00:00")]
    [InlineData(QuotaPeriod.Week, 6, "2026-02-04T12:00Z", "2026-01-31T00:00", "2026-02-07T00:00")] // Weeks from Saturday.
    [InlineData(QuotaPeriod.Week, 3, "2026-02-04T12:00Z", "2026-02-04T00:00", "2026-02-11T00:00")]
    public void Periods_follow_local_time(QuotaPeriod p, int reset, string now, string from, string to)
    {
        var w = QuotaCalendar.Window(p, reset, DateTimeOffset.Parse(now), Cairo);
        Assert.Equal((DateTime.Parse(from), DateTime.Parse(to)), (TimeZoneInfo.ConvertTime(w.Start, Cairo).DateTime, TimeZoneInfo.ConvertTime(w.End, Cairo).DateTime));
    }

    [Fact]
    public void A_day_without_midnight_starts_when_the_clock_exists_again()
    {
        // Egypt moves the clock at midnight in spring. Every hour of the year must fall into its own window.
        for (var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); t.Year == 2026; t = t.AddHours(1))
        {
            var w = QuotaCalendar.Window(QuotaPeriod.Day, 1, t, Cairo);
            Assert.True(w.Start <= t && t < w.End, $"{t}: {w}");
            Assert.InRange((w.End - w.Start).TotalHours, 23, 25);
        }
    }

    [Fact]
    public void Warns_once_per_step_and_again_in_the_next_period()
    {
        var now = new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero);
        var q = Q();
        QuotaState? s = null;
        List<int> steps = [];
        foreach (long used in new long[] { 100, 510, 520, 850, 930, 999, 1001, 1200 }) { var r = QuotaEvaluator.Evaluate(q, used * 1_000_000, s, now, Cairo); s = r.State; if (r.NewStep is { } n) steps.Add(n); }
        Assert.Equal([50, 80, 90, 100], steps);
        Assert.Equal(80, QuotaEvaluator.Evaluate(q, 850_000_000, s, now.AddMonths(1), Cairo).NewStep);
    }

    [Fact]
    public void Action_starts_at_the_limit_and_pauses_for_an_exception()
    {
        var now = new DateTimeOffset(2026, 2, 10, 12, 0, 0, TimeSpan.Zero);
        var q = Q() with { Action = QuotaAction.Block };
        Assert.Null(QuotaEvaluator.Evaluate(q, 999_999_999, null, now, Cairo).Status.ActiveAction);
        Assert.Equal(QuotaAction.Block, QuotaEvaluator.Evaluate(q, 1_000_000_000, null, now, Cairo).Status.ActiveAction);
        Assert.Null(QuotaEvaluator.Evaluate(q with { ExceptionUntil = now.AddHours(1) }, 2_000_000_000, null, now, Cairo).Status.ActiveAction);
        Assert.Equal(7, (q with { Direction = QuotaDirection.Upload }).Count(5, 7));
        Assert.Equal(12, q.Count(5, 7));
    }

    [Fact]
    public void Quota_block_spares_the_local_network()
    {
        var all = FilterCompiler.QuotaBlock(null);
        Assert.Contains(all, f => !f.Permit && f.AppPath is null && f.Layer == FilterLayer.OutboundV4);
        Assert.Contains(all, f => f.Permit && f.Remote?.ToString() == "192.168.0.0/16" && f.Weight > 5);
        var one = FilterCompiler.QuotaBlock([@"C:\a.exe"]);
        Assert.All(one.Where(f => !f.Permit), f => Assert.Equal(@"C:\a.exe", f.AppPath));
        Assert.Empty(FilterCompiler.QuotaBlock([]));
    }

    [Fact]
    public void Vpn_only_program_reaches_tunnel_interfaces_and_nothing_else()
    {
        var up = FilterCompiler.VpnOnly([new VpnOnlyRule(@"C:\a.exe", [42])]);
        Assert.All(up.Where(f => f.Permit && !f.LoopbackOnly), f => Assert.Equal((ulong?)42, f.InterfaceLuid));
        Assert.Equal(4, up.Count(f => !f.Permit && f.AppPath == @"C:\a.exe"));
        Assert.DoesNotContain(FilterCompiler.VpnOnly([new VpnOnlyRule(@"C:\a.exe", [])]), f => f.Permit && !f.LoopbackOnly);
        Assert.All(FilterCompiler.Ipv6BlockFor([@"C:\a.exe"]), f => Assert.Equal(FilterLayer.OutboundV6, f.Layer));
    }
}

public class UsageTests
{
    static FlowEvent E(FlowEventKind k, int pid, string remote, ushort port, uint bytes) => new(k, new FlowKey(TransportProtocol.Tcp, pid, FlowKey.FromAddress(IPAddress.Parse("192.168.1.5")), 5000, FlowKey.FromAddress(IPAddress.Parse(remote)), port), bytes);
    static MonitoringEngine Engine() => new(new DomainMap(), new Notifier(TimeProvider.System), TimeProvider.System, NullLogger<MonitoringEngine>.Instance);

    [Fact]
    public void Only_internet_traffic_is_counted_and_each_byte_once()
    {
        using var e = Engine();
        int me = Environment.ProcessId;
        e.OnFlow(E(FlowEventKind.Received, me, "1.1.1.1", 443, 1000));
        e.OnFlow(E(FlowEventKind.Sent, me, "1.1.1.1", 443, 10));
        e.OnFlow(E(FlowEventKind.Received, me, "192.168.1.9", 445, 5000));
        var u = Assert.Single(e.DrainUsage());
        Assert.Equal((Environment.ProcessPath!.ToLowerInvariant(), 1000L, 10L), (u.App.ToLowerInvariant(), u.Down, u.Up));
        Assert.Empty(e.DrainUsage());

        // The packet engine and tunnel servers carry bytes that were already counted for their program.
        e.SetCarriers(null, [new IPEndPoint(IPAddress.Parse("203.0.113.7"), 51820)]);
        e.OnFlow(E(FlowEventKind.Received, 4, "203.0.113.7", 51820, 777));
        Assert.Empty(e.DrainUsage());
        e.SetCarriers(me, []);
        e.OnFlow(E(FlowEventKind.Received, me, "1.1.1.1", 443, 1000));
        Assert.Empty(e.DrainUsage());
        e.SetCarriers(null, []);
        e.OnFlow(E(FlowEventKind.Received, me, "1.1.1.1", 443, 5));
        Assert.Equal(5, Assert.Single(e.DrainUsage()).Down);
    }

    [Theory]
    [InlineData("8.8.8.8", true)] [InlineData("172.32.0.1", true)] [InlineData("172.16.0.1", false)] [InlineData("172.31.255.1", false)] [InlineData("10.1.1.1", false)]
    [InlineData("192.168.0.1", false)] [InlineData("169.254.1.1", false)] [InlineData("224.0.0.251", false)] [InlineData("255.255.255.255", false)] [InlineData("127.0.0.1", false)]
    [InlineData("2606:4700::1", true)] [InlineData("fe80::1", false)] [InlineData("fd00::1", false)] [InlineData("ff02::fb", false)] [InlineData("::1", false)]
    public void Internet_addresses(string ip, bool internet) => Assert.Equal(internet, MonitoringEngine.IsInternet(FlowKey.FromAddress(IPAddress.Parse(ip))));

    [Fact]
    public void Version_1_database_is_upgraded_with_its_data_and_a_backup()
    {
        using var d = new TempDir();
        var file = d.File("n.db");
        using (var r = new SqliteRepository(file)) { r.SaveSettings(new NexusSettings { HistoryDays = 9 }); r.AddAudit("a", "b"); }
        using (var c = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            c.Open();
            using var x = c.CreateCommand();
            // Exactly what version 1.0 wrote: no new tables, and settings without the new fields.
            x.CommandText = """DROP TABLE app_usage; DROP TABLE record; UPDATE document SET json='{"mode":"Standard","historyDays":9,"driverConsent":true}' WHERE kind='settings'; PRAGMA user_version=1;""";
            x.ExecuteNonQuery();
        }
        using (var r = new SqliteRepository(file))
        {
            Assert.Equal((9, true, false), (r.LoadSettings().HistoryDays, r.LoadSettings().DriverConsent, r.LoadSettings().TrafficControl));
            Assert.Single(r.QueryAudit(10));
            var h = new DateTimeOffset(2026, 1, 1, 5, 0, 0, default);
            r.AddAppUsage(h, [new("a.exe", 10, 1), new("b.exe", 1, 1)]);
            r.AddAppUsage(h, [new("a.exe", 5, 0)]);
            r.AddAppUsage(h.AddHours(1), [new("a.exe", 100, 0)]);
            Assert.Equal(new AppUsage("a.exe", 115, 1), r.QueryAppUsage(h, h.AddHours(2))[0]);
            Assert.Equal(15, Assert.Single(r.QueryAppUsageByHour(h, h.AddHours(1), "A.EXE")).Down);
            Assert.Equal(h, r.FirstAppUsage());
            r.AddRecord("k", h, new AppUsage("x", 1, 2));
            Assert.Equal("x", Assert.Single(r.QueryRecords<AppUsage>("k", h, 5)).App);
        }
        Assert.True(File.Exists(file + ".v1.bak"));
        using var again = new SqliteRepository(file);
        Assert.Equal(9, again.LoadSettings().HistoryDays);
    }
}

/// <summary>Runs the real packet engine in memory: a program's TCP stack on one side, real sockets on the other.</summary>
sealed class EngineRig : IDisposable
{
    static readonly IPAddress Self = IPAddress.Parse("10.255.77.1");
    sealed class Wire : IPacketDevice
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, TcpFlow> Flows = new();
        readonly System.Threading.Channels.Channel<byte[]> _in = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(), _out = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        public TunStack? Stack;
        public void Write(ReadOnlySpan<byte> p) => _in.Writer.TryWrite(p.ToArray());
        public sealed class Outgoing(Wire w) : IPacketDevice { public void Write(ReadOnlySpan<byte> p) => w._out.Writer.TryWrite(p.ToArray()); }
        public void Run(CancellationToken ct)
        {
            _ = Task.Run(async () => { await foreach (var p in _in.Reader.ReadAllAsync(ct)) if (IpPacket.TryParse(p, out var x) && Flows.TryGetValue(x.DestinationPort, out var f)) f.OnPacket(x); }, ct);
            _ = Task.Run(async () => { await foreach (var p in _out.Reader.ReadAllAsync(ct)) Stack!.OnPacket(p); }, ct);
        }
    }
    readonly Wire _wire = new();
    readonly CancellationTokenSource _stop = new();
    int _port = 20000;
    public BandwidthShaper Shaper { get; } = new(TimeProvider.System);

    /// <param name="app">Gives each connection its program, by destination port.</param>
    public EngineRig(Func<string> app)
    {
        _wire.Stack = new TunStack(_wire, Self, (_, _) => new(RouteTarget.Direct, null, ""), async (_, dest, ct) =>
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await s.ConnectAsync(IPAddress.Loopback, dest.Port, ct);
            return new NetworkStream(s, true);
        }, (_, _) => Task.FromResult<IUdpChannel?>(new DirectUdp(_ => { })), new TunnelHooks { FindProcess = (_, _) => app(), FindDomain = _ => null, ResolveDns = (q, _) => Task.FromResult(q) }, NullLogger.Instance, Shaper);
        _wire.Stack.Start();
        _wire.Run(_stop.Token);
    }

    internal async Task<TcpFlow> ConnectAsync(int port)
    {
        ushort local = (ushort)Interlocked.Increment(ref _port);
        var f = new TcpFlow(new Wire.Outgoing(_wire), IpPacket.ToUInt(Self), local, IpPacket.ToUInt(IPAddress.Parse("203.0.113.9")), (ushort)port);
        _wire.Flows[local] = f;
        f.Connect();
        await f.Established.WaitAsync(TimeSpan.FromSeconds(5));
        return f;
    }

    public void Dispose() { _stop.Cancel(); _wire.Stack!.Dispose(); }

    public static LocalServer Source() => new(async (_, s, _, ct) => { var b = new byte[64 * 1024]; while (true) await s.WriteAsync(b, ct); });
    public static LocalServer Sink(Action<int> count) => new(async (_, s, _, ct) => { var b = new byte[64 * 1024]; int n; while ((n = await s.ReadAsync(b, ct)) > 0) count(n); });

    /// <summary>Megabits per second that arrive within the time, after a short start.</summary>
    internal static async Task<double> Receive(Stream s, double seconds, double warmup = 0.4)
    {
        var b = new byte[64 * 1024];
        var t = Stopwatch.StartNew();
        long bytes = 0; double from = 0;
        while (t.Elapsed.TotalSeconds < warmup + seconds)
        {
            int n = await s.ReadAsync(b);
            if (n == 0) break;
            if (t.Elapsed.TotalSeconds < warmup) { from = t.Elapsed.TotalSeconds; continue; }
            bytes += n;
        }
        return bytes * 8 / 1e6 / (t.Elapsed.TotalSeconds - from);
    }
}

/// <summary>Measures real time, so it runs alone after all other tests. A virus scanner can stop the whole process for seconds while it checks newly built files.</summary>
[CollectionDefinition("Timing", DisableParallelization = true)]
public class TimingCollection;

[Collection("Timing")]
public class ShaperTests(Xunit.Abstractions.ITestOutputHelper output)
{
    static TrafficPolicy Limit(string path, double? down = null, double? up = null, TrafficPriority? p = null) => new() { Name = path, Path = path, DownBps = (long?)(down * 1e6), UpBps = (long?)(up * 1e6), Priority = p };

    [Theory]
    [InlineData(2)]
    [InlineData(20)]
    public async Task Download_limit_is_kept_and_shared_by_all_connections(double mbit)
    {
        using var source = EngineRig.Source();
        using var rig = new EngineRig(() => "a.exe");
        rig.Shaper.Update([Limit("a.exe", down: mbit)], null, null);
        var flows = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => rig.ConnectAsync(source.Port)));
        // All connections are counted over the same fixed time. Timing each one from read to read would include extra waiting.
        var bytes = new long[flows.Length];
        for (int i = 0; i < flows.Length; i++) { int n = i; _ = Task.Run(async () => { var b = new byte[64 * 1024]; while (true) Interlocked.Add(ref bytes[n], await flows[n].ReadAsync(b)); }); }
        await Task.Delay(1000);
        var start = bytes.ToArray(); var t = Stopwatch.StartNew();
        await Task.Delay(3000);
        var got = bytes.Select((b, i) => (b - start[i]) * 8 / 1e6 / t.Elapsed.TotalSeconds).ToArray();
        output.WriteLine($"limit {mbit}: {string.Join(" + ", got.Select(g => g.ToString("0.00")))} = {got.Sum():0.00}");
        Assert.InRange(got.Sum(), mbit * 0.85, mbit * 1.1);
        Assert.All(got, g => Assert.True(g > mbit / 3 * 0.3, "a connection was starved"));
        Assert.True(rig.Shaper.Usage()[0].DelayedBytes > 0);
    }

    [Fact]
    public async Task A_limit_for_each_connection_and_a_limit_for_one_port()
    {
        using var source = EngineRig.Source();
        using var other = EngineRig.Source();
        using var rig = new EngineRig(() => "a.exe");
        rig.Shaper.Update([Limit("a.exe", down: 4) with { Share = LimitShare.Connection, Ports = source.Port.ToString() }], null, null);
        var flows = await Task.WhenAll(rig.ConnectAsync(source.Port), rig.ConnectAsync(source.Port));
        var got = await Task.WhenAll(flows.Select(f => Task.Run(() => EngineRig.Receive(f, 2, 0.8))));
        Assert.All(got, g => Assert.InRange(g, 4 * 0.8, 4 * 1.15));
        Assert.True(rig.Shaper.Usage()[0] is { DelayedBytes: > 0, DownBps: > 0 });
        foreach (var f in flows) f.Abort();
        Assert.True(await EngineRig.Receive(await rig.ConnectAsync(other.Port), 1) > 60, "another port is free");
    }

    [Fact]
    public async Task Upload_limit_is_kept()
    {
        long received = 0;
        using var sink = EngineRig.Sink(n => Interlocked.Add(ref received, n));
        using var rig = new EngineRig(() => "a.exe");
        rig.Shaper.Update([Limit("a.exe", up: 8)], null, null);
        var f = await rig.ConnectAsync(sink.Port);
        using var stop = new CancellationTokenSource();
        _ = Task.Run(async () => { var b = new byte[16 * 1024]; while (!stop.IsCancellationRequested) await f.WriteAsync(b, stop.Token); });
        await Task.Delay(800);
        long a = Interlocked.Read(ref received);
        var t = Stopwatch.StartNew();
        await Task.Delay(3000);
        double mbit = (Interlocked.Read(ref received) - a) * 8 / 1e6 / t.Elapsed.TotalSeconds;
        stop.Cancel();
        output.WriteLine($"upload {mbit:0.00} of 8");
        Assert.InRange(mbit, 8 * 0.85, 8 * 1.1);
    }

    [Fact]
    public async Task Changes_apply_to_open_connections()
    {
        using var source = EngineRig.Source();
        using var rig = new EngineRig(() => "a.exe");
        rig.Shaper.Update([Limit("a.exe", down: 2)], null, null);
        var f = await rig.ConnectAsync(source.Port);
        Assert.InRange(await EngineRig.Receive(f, 1.5, 0.8), 1.5, 2.4);
        rig.Shaper.Update([Limit("a.exe", down: 20)], null, null);
        Assert.InRange(await EngineRig.Receive(f, 1.5, 0.5), 16, 23);
        rig.Shaper.Update([], null, null);
        Assert.True(await EngineRig.Receive(f, 1) > 60, "removing the limit frees the connection");
    }

    [Fact]
    public async Task High_priority_gets_the_line_and_low_priority_keeps_a_minimum()
    {
        using var source = EngineRig.Source();
        var app = "low.exe";
        using var rig = new EngineRig(() => app);
        rig.Shaper.Update([Limit("low.exe", p: TrafficPriority.Low), Limit("game.exe", p: TrafficPriority.High)], 40_000_000, null);
        var low = await rig.ConnectAsync(source.Port);
        double alone = await EngineRig.Receive(low, 1.5, 0.8);
        app = "game.exe";
        var game = await rig.ConnectAsync(source.Port);
        var both = await Task.WhenAll(Task.Run(() => EngineRig.Receive(low, 2.5, 1.5)), Task.Run(() => EngineRig.Receive(game, 2.5, 1.5)));
        output.WriteLine($"low alone {alone:0.0}; together low {both[0]:0.0}, high {both[1]:0.0}");
        Assert.InRange(alone, 38 * 0.85, 38 * 1.1); // An unused line is not wasted.
        Assert.InRange(both[1], 38 * 0.8, 38 * 1.1);
        Assert.InRange(both[0], 0.5, 5);
        game.Abort();
        await Task.Delay(4000);
        Assert.True(await EngineRig.Receive(low, 1) > 25, "the line is free again after the game");
    }

    /// <summary>Not a limit but the gate for using the engine at all: it must be faster than usual internet lines.</summary>
    [Fact]
    public async Task Engine_speed_and_added_delay()
    {
        using var source = EngineRig.Source();
        using var echo = LocalServer.Echo();
        using var rig = new EngineRig(() => "a.exe");
        var one = await rig.ConnectAsync(source.Port);
        double free = await EngineRig.Receive(one, 1.5);
        one.Abort();
        rig.Shaper.Update([Limit("a.exe", down: 90_000)], null, null);
        var two = await rig.ConnectAsync(source.Port);
        double shaped = await EngineRig.Receive(two, 1.5);
        two.Abort();
        await Task.Delay(200);
        var ping = await rig.ConnectAsync(echo.Port);
        var direct = new TcpClient { NoDelay = true };
        await direct.ConnectAsync(IPAddress.Loopback, echo.Port);
        double viaEngine = await P95(ping), viaSocket = await P95(direct.GetStream());
        output.WriteLine($"engine {free:0} Mbit/s, with a shaper {shaped:0} Mbit/s; P95 round trip {viaEngine:0.000} ms against {viaSocket:0.000} ms");
        Assert.True(free > 300 && shaped > 300, $"{free:0} / {shaped:0} Mbit/s");
        Assert.True(viaEngine - viaSocket < 1.5, $"{viaEngine - viaSocket:0.00} ms");

        static async Task<double> P95(Stream s)
        {
            var b = new byte[64];
            var l = new List<double>();
            for (int i = 0; i < 600; i++) { long t = Stopwatch.GetTimestamp(); await s.WriteAsync(b); await s.ReadExactlyAsync(b); if (i >= 100) l.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); }
            return l.Order().ElementAt((int)(l.Count * 0.95));
        }
    }
}
