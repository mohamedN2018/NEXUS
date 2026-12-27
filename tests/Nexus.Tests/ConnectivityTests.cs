using System.Net;
using System.Net.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Connectivity;
using Nexus.Infrastructure;

namespace Nexus.Tests;

public class ConnectivityTests
{
    sealed class FakeDns : IDnsService
    {
        public List<DnsAnswerInfo> Answers = [];
        public HashSet<string> Blocked = [];
        public DnsStatus Status => new();
        public Task<IReadOnlyList<DnsAnswerInfo>> CompareAsync(string h, CancellationToken ct) => Task.FromResult<IReadOnlyList<DnsAnswerInfo>>(Answers);
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string h, CancellationToken ct) => Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Loopback]);
        public Task CheckHealthAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<LeakReport> TestLeaksAsync(CancellationToken ct) => throw new NotSupportedException();
        public void FlushCache() { }
        public void SetOverrides(IReadOnlyDictionary<string, string> m) { }
        public void SetBlockedDomains(IReadOnlyList<string> p) { }
        public bool IsBlocked(string h) => Blocked.Contains(h);
        public event Action<DnsQueryRecord>? QueryServed { add { } remove { } }
    }
    sealed class NoRoutes : IRouteConnector { public Task<Stream> ConnectAsync(Guid p, string h, int port, CancellationToken ct) => throw new NexusException("no"); }

    static SiteProber Prober(int port, FakeDns? dns = null, DnsOutcome outcome = DnsOutcome.Answered, string ip = "127.0.0.1", bool internet = true) => new(dns ?? new FakeDns(), new PlainEgress(), new NoRoutes())
    {
        HttpsPort = port, HttpPort = port,
        SystemResolver = (_, _) => Task.FromResult<(DnsOutcome, IReadOnlyList<IPAddress>)>((outcome, outcome == DnsOutcome.Answered ? [IPAddress.Parse(ip)] : [])),
        InternetCheck = _ => Task.FromResult(internet),
        // The local test certificates are self-signed; name mismatches must still be reported.
        CertificateFilter = (_, e) => e & ~SslPolicyErrors.RemoteCertificateChainErrors,
    };
    static async Task<FailureCause> Cause(SiteProber p) => SiteDiagnosis.Classify((await p.ProbeAsync("site.test", true, default)).Evidence).Cause;

    [Theory]
    [InlineData(200, FailureCause.None)] [InlineData(404, FailureCause.None)] [InlineData(502, FailureCause.ServerError)] [InlineData(451, FailureCause.ServerRefused)]
    public async Task Http_status_is_classified(int status, FailureCause cause) { using var s = LocalServer.Https("site.test", status); Assert.Equal(cause, await Cause(Prober(s.Port))); }

    [Fact]
    public async Task Block_page_certificate_is_detected_and_no_request_is_sent_to_it()
    {
        using var s = LocalServer.Https("blockpage.test", 200);
        Assert.Equal(FailureCause.CertificateMismatch, await Cause(Prober(s.Port)));
        Assert.DoesNotContain(s.Log, l => l.StartsWith("GET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sni_filtering_is_told_apart_from_a_broken_server()
    {
        using var filtered = LocalServer.Https("site.test", 200, cutOnName: n => n == "site.test");
        Assert.Equal(FailureCause.TlsNameFiltering, await Cause(Prober(filtered.Port)));
        using var broken = LocalServer.Https("site.test", 200, cutOnName: _ => true);
        Assert.Equal(FailureCause.TlsFailure, await Cause(Prober(broken.Port)));
    }

    [Fact]
    public async Task Refused_connection_offline_and_local_rule()
    {
        int closed; using (var t = LocalServer.Echo()) closed = t.Port;
        Assert.Equal(FailureCause.IpBlockedOrUnroutable, await Cause(Prober(closed)));
        Assert.Equal(FailureCause.Offline, await Cause(Prober(closed, internet: false)));
        Assert.Equal(FailureCause.LocalRule, await Cause(Prober(closed, new FakeDns { Blocked = ["site.test"] })));
    }

    [Fact]
    public async Task False_dns_answers_are_detected()
    {
        using var s = LocalServer.Https("site.test", 200);
        var dns = new FakeDns { Answers = [new("a", true, DnsOutcome.Answered, ["127.0.0.1"], 5, null), new("b", true, DnsOutcome.Answered, ["127.0.0.1"], 5, null)] };
        Assert.Equal(FailureCause.DnsBlocked, await Cause(Prober(s.Port, dns, DnsOutcome.NxDomain)));
        // Forged but routable address: nothing listens on 127.0.0.2, the real server is on 127.0.0.1.
        Assert.Equal(FailureCause.DnsBlocked, await Cause(Prober(s.Port, dns, ip: "127.0.0.2")));
    }

    [Fact]
    public async Task Slow_site_is_reported_as_slow_with_measured_time()
    {
        using var s = LocalServer.Https("site.test", 200, delayMs: 700);
        var c = SiteMonitor.ToCheck(await Prober(s.Port).ProbeAsync("site.test", false, default), 500, DateTimeOffset.UtcNow, "Direct");
        Assert.Equal(SiteStatus.Slow, c.Status);
        Assert.InRange(c.Timings.HttpMs!.Value, 650, 3000);
    }

    [Fact]
    public async Task Silent_server_is_an_http_timeout() { using var s = LocalServer.Https("site.test", null); Assert.Equal(FailureCause.HttpTimeout, await Cause(Prober(s.Port))); }

    // ---- Fix Connection ----

    sealed class ScriptedProber(Func<ProbeResult> current, Func<IReadOnlyList<string>, bool> address, Func<Guid, bool> route) : ISiteProber
    {
        public static ProbeResult Good(double ms = 100) => new(new SiteEvidence { Host = "h.test", SystemDns = DnsOutcome.Answered, TcpConnected = true, TlsCompleted = true, HttpStatus = 200 }, new SiteTimings { TcpMs = ms }, "1.1.1.1");
        public static ProbeResult Bad(Func<SiteEvidence, SiteEvidence> f) => new(f(Good().Evidence), new SiteTimings(), "1.1.1.1");
        public Task<ProbeResult> ProbeAsync(string h, bool deep, CancellationToken ct) => Task.FromResult(current());
        public Task<ProbeResult> ProbeAddressesAsync(string h, IReadOnlyList<string> a, CancellationToken ct) => Task.FromResult(address(a) ? Good() : Bad(e => e with { TcpConnected = false }));
        public Task<ProbeResult> ProbeViaAsync(string h, Guid id, CancellationToken ct) => Task.FromResult(route(id) ? Good() : Bad(e => e with { TcpConnected = false }));
        public Task<bool> InternetReachableAsync(CancellationToken ct) => Task.FromResult(true);
    }

    sealed class Actions : IRecoveryActions
    {
        public List<string> Log = [];
        public bool PrivateDnsActive { get; set; }
        public IReadOnlyList<TunnelProfile> Profiles { get; set; } = [];
        public Task EnablePrivateDnsAsync(CancellationToken ct) { PrivateDnsActive = true; Log.Add("dns on"); return Task.CompletedTask; }
        public Task UseResolverAsync(string h, string r, string why, CancellationToken ct) { Log.Add($"resolver {r}"); return Task.CompletedTask; }
        public Task RouteAsync(string h, TunnelProfile p, string why, CancellationToken ct) { Log.Add($"route {p.Name}"); return Task.CompletedTask; }
        public Task RevertAsync(string h, CancellationToken ct) { Log.Add("revert"); return Task.CompletedTask; }
        public void FlushDns() { }
    }

    static readonly FakeDns TwoResolvers = new() { Answers = [new("bad-doh", true, DnsOutcome.Answered, ["6.6.6.6"], 5, null), new("good-doh", true, DnsOutcome.Answered, ["1.1.1.1"], 9, null)] };
    static ProbeResult DnsBlocked() => ScriptedProber.Bad(e => e with { SystemDns = DnsOutcome.NxDomain, AlternativeResolversAnswering = 2 });
    static ProbeResult IpBlocked() => ScriptedProber.Bad(e => e with { TcpConnected = false });
    static TunnelProfile Profile(string n) => new() { Name = n, Kind = ProfileKind.Socks5, Host = "p", Port = 1 };

    [Fact]
    public async Task Dns_blocking_is_fixed_with_a_resolver_that_was_proven_to_work()
    {
        var a = new Actions();
        var p = new ScriptedProber(() => a.Log.Contains("resolver good-doh") ? ScriptedProber.Good() : DnsBlocked(), ips => ips.Contains("1.1.1.1"), _ => false);
        var r = await new ConnectionFixer(p, TwoResolvers).FixAsync("h.test", true, true, 2500, a, default);
        Assert.True(r is { Reachable: true, Changed: true, Cause: FailureCause.DnsBlocked });
        Assert.Equal(["dns on", "resolver good-doh"], a.Log);
    }

    [Fact]
    public async Task Useless_change_is_reverted()
    {
        var a = new Actions();
        var r = await new ConnectionFixer(new ScriptedProber(DnsBlocked, _ => true, _ => false), TwoResolvers).FixAsync("h.test", true, true, 2500, a, default);
        Assert.False(r.Reachable);
        Assert.Equal("revert", a.Log.Last());
    }

    [Fact]
    public async Task Nothing_changes_without_permission()
    {
        var a = new Actions { Profiles = [Profile("P")] };
        await new ConnectionFixer(new ScriptedProber(DnsBlocked, _ => true, _ => true), TwoResolvers).FixAsync("h.test", false, false, 2500, a, default);
        await new ConnectionFixer(new ScriptedProber(IpBlocked, _ => true, _ => true), TwoResolvers).FixAsync("h.test", false, false, 2500, a, default);
        Assert.Empty(a.Log);
    }

    [Fact]
    public async Task Ip_blocking_uses_a_healthy_route_or_says_honestly_that_one_is_needed()
    {
        var none = await new ConnectionFixer(new ScriptedProber(IpBlocked, _ => true, _ => true), TwoResolvers).FixAsync("h.test", true, true, 2500, new Actions(), default);
        Assert.False(none.Reachable);
        Assert.Contains("WireGuard or proxy profile", none.Summary);

        TunnelProfile dead = Profile("Dead"), live = Profile("Live");
        var a = new Actions { Profiles = [dead, live] };
        var r = await new ConnectionFixer(new ScriptedProber(() => a.Log.Contains("route Live") ? ScriptedProber.Good() : IpBlocked(), _ => false, id => id == live.Id), TwoResolvers).FixAsync("h.test", true, true, 2500, a, default);
        Assert.True(r.Reachable);
        Assert.Equal(["route Live"], a.Log);
    }

    [Fact]
    public async Task Server_side_failure_changes_nothing()
    {
        var a = new Actions { Profiles = [Profile("P")] };
        var r = await new ConnectionFixer(new ScriptedProber(() => ScriptedProber.Bad(e => e with { HttpStatus = 503 }), _ => true, _ => true), TwoResolvers).FixAsync("h.test", true, true, 2500, a, default);
        Assert.Equal((FailureCause.ServerError, false), (r.Cause, r.Changed));
        Assert.Empty(a.Log);
    }

    [Fact]
    public async Task Monitor_records_history_and_notifies_on_transitions()
    {
        using var d = new TempDir();
        using var repo = new SqliteRepository(d.File("n.db"));
        var n = new Notifier(TimeProvider.System);
        var kinds = new List<NotificationKind>();
        n.Published += x => kinds.Add(x.Kind);
        bool up = true;
        var m = new SiteMonitor(new ScriptedProber(() => up ? ScriptedProber.Good() : IpBlocked(), _ => true, _ => true), repo, n, TimeProvider.System, NullLogger<SiteMonitor>.Instance);
        m.Add("https://H.test/x", 1);
        await m.RunDueAsync(default);
        up = false; await m.CheckAsync("h.test", default);
        up = true; await m.CheckAsync("h.test", default);
        Assert.Equal([NotificationKind.WebsiteDown, NotificationKind.WebsiteRecovered], kinds);
        var e = Assert.Single(m.Sites);
        Assert.Equal((30, 3), (e.IntervalSeconds, repo.QuerySiteChecks("h.test", 10).Count));
        Assert.InRange(e.UptimePercent!.Value, 66, 67);
    }
}
