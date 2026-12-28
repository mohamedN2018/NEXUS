using System.Net;
using Nexus.Domain;

namespace Nexus.Tests;

public class DomainTests
{
    static DateTime At(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-12-28 23:30", true)]  // Monday evening
    [InlineData("2026-12-29 05:59", true)]  // Tuesday early morning still belongs to Monday's window
    [InlineData("2026-12-29 06:00", false)]
    [InlineData("2026-12-29 23:30", false)] // Tuesday is not selected
    public void Overnight_schedule_belongs_to_its_start_day(string at, bool active) =>
        Assert.Equal(active, new RuleSchedule(1 << (int)DayOfWeek.Monday, new(22, 0), new(6, 0)).IsActive(At(at)));

    [Fact]
    public void Expired_and_disabled_rules_are_not_effective()
    {
        var now = DateTimeOffset.UtcNow;
        var r = new FirewallRule { Name = "x", RemoteCidr = "1.2.3.4" };
        Assert.True(r.IsEffective(now));
        Assert.False((r with { ExpiresAt = now }).IsEffective(now));
        Assert.False((r with { Enabled = false }).IsEffective(now));
    }

    [Theory]
    [InlineData("10.1.2.3/8", "10.0.0.0/8", "10.200.1.1", "11.0.0.1")]
    [InlineData("2001:db8::1/32", "2001:db8::/32", "2001:db8:ffff::1", "2001:db9::1")]
    [InlineData("0.0.0.0/0", "0.0.0.0/0", "8.8.8.8", "::1")]
    public void Cidr_masks_and_matches(string text, string normal, string inside, string outside)
    {
        Assert.True(Cidr.TryParse(text, out var c));
        Assert.Equal(normal, c.ToString());
        Assert.True(c.Contains(IPAddress.Parse(inside)));
        Assert.False(c.Contains(IPAddress.Parse(outside)));
    }

    [Theory]
    [InlineData("1")] [InlineData("10.0.0.0/33")] [InlineData("::/129")] [InlineData("a/8")] [InlineData("1.2.3.4/8/8")] [InlineData("")]
    public void Cidr_rejects_invalid(string text) => Assert.False(Cidr.TryParse(text, out _));

    [Theory]
    [InlineData("example.com", "example.com", true)]
    [InlineData("example.com", "www.Example.com.", true)]
    [InlineData("example.com", "badexample.com", false)]
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("*.example.com", "a.b.example.com", true)]
    public void Domain_patterns(string pattern, string name, bool match) => Assert.Equal(match, DomainPattern.Matches(pattern, name));

    [Theory]
    [InlineData("https://Example.com/path?q=1", "example.com")]
    [InlineData("example.com:8443", "example.com")]
    [InlineData("مثال.إختبار", "xn--mgbh0fb.xn--kgbechtv")]
    [InlineData("file:///c:/x", null)]
    [InlineData("localhost", null)]
    [InlineData("a b.com", null)]
    [InlineData("exa\r\nmple.com", null)]
    public void Host_normalisation(string input, string? host)
    {
        Assert.Equal(host is not null, DomainPattern.TryNormalizeHost(input, out var h));
        if (host is not null) Assert.Equal(host, h);
    }

    static SiteEvidence Ok => new() { Host = "h", SystemDns = DnsOutcome.Answered, TcpConnected = true, TlsCompleted = true, HttpStatus = 200 };

    public static TheoryData<SiteEvidence, FailureCause> Evidence => new()
    {
        { Ok, FailureCause.None },
        { Ok with { HttpStatus = 403 }, FailureCause.None },
        { Ok with { HttpStatus = 503 }, FailureCause.ServerError },
        { Ok with { HttpStatus = 451 }, FailureCause.ServerRefused },
        { Ok with { HttpTimedOut = true, HttpStatus = null }, FailureCause.HttpTimeout },
        { Ok with { TlsNameMismatch = true, TlsCertificateValid = false }, FailureCause.CertificateMismatch },
        { Ok with { TlsCertificateValid = false }, FailureCause.TlsFailure },
        { Ok with { TlsCompleted = false, TlsWithoutNameCompleted = true }, FailureCause.TlsNameFiltering },
        { Ok with { TlsCompleted = false, TlsWithoutNameCompleted = false }, FailureCause.TlsFailure },
        { Ok with { TcpConnected = false }, FailureCause.IpBlockedOrUnroutable },
        { Ok with { TcpConnected = false, TcpConnectedViaAlternative = true }, FailureCause.DnsBlocked },
        { Ok with { SystemDns = DnsOutcome.NxDomain, AlternativeResolversAnswering = 2 }, FailureCause.DnsBlocked },
        { Ok with { SystemDns = DnsOutcome.Sinkhole, AlternativeResolversAnswering = 2 }, FailureCause.DnsBlocked },
        { Ok with { SystemDns = DnsOutcome.NxDomain, AlternativeResolversNxDomain = 3 }, FailureCause.DomainNotFound },
        { Ok with { SystemDns = DnsOutcome.Timeout, AlternativeResolversAnswering = 1 }, FailureCause.DnsFailure },
        { Ok with { InternetReachable = false }, FailureCause.Offline },
        { Ok with { BlockedByLocalRule = true, InternetReachable = false }, FailureCause.LocalRule },
    };

    [Theory, MemberData(nameof(Evidence))]
    public void Diagnosis_follows_the_evidence(SiteEvidence e, FailureCause cause) => Assert.Equal(cause, SiteDiagnosis.Classify(e).Cause);

    [Fact]
    public void Dns_changes_are_never_offered_for_ip_or_sni_blocking()
    {
        Assert.False(SiteDiagnosis.DnsChangeCanHelp(FailureCause.IpBlockedOrUnroutable));
        Assert.False(SiteDiagnosis.DnsChangeCanHelp(FailureCause.TlsNameFiltering));
        Assert.False(SiteDiagnosis.RouteChangeCanHelp(FailureCause.ServerError));
    }

    [Fact]
    public void Health_score_ignores_missing_data()
    {
        Assert.Null(HealthScore.ForNetwork(null, 20, 0, 100));
        Assert.Equal(0, HealthScore.ForNetwork(false, 20, 0, 100));
        Assert.Equal(100, HealthScore.ForNetwork(true, null, null, null));
        Assert.True(HealthScore.ForNetwork(true, 400, 4, 50) < 65);
        Assert.Null(HealthScore.ForSite([], 1000));
    }

    [Fact]
    public void Routing_prefers_application_then_most_specific_domain()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        RoutingRule[] rules =
        [
            new() { Match = RouteMatch.Domain, Pattern = "example.com", Target = RouteTarget.Direct },
            new() { Match = RouteMatch.Domain, Pattern = "video.example.com", Target = RouteTarget.Profile, ProfileId = a },
            new() { Match = RouteMatch.Application, Pattern = @"C:\app.exe", Target = RouteTarget.Block },
        ];
        Assert.Equal(a, RoutePolicy.Decide(rules, b, null, "x.video.example.com").ProfileId);
        Assert.Equal(RouteTarget.Direct, RoutePolicy.Decide(rules, b, null, "www.example.com").Target);
        Assert.Equal(RouteTarget.Block, RoutePolicy.Decide(rules, b, @"c:\APP.exe", "video.example.com").Target);
        Assert.Equal(b, RoutePolicy.Decide(rules, b, null, null).ProfileId);
        Assert.Equal(RouteTarget.Direct, RoutePolicy.Decide(rules, null, null, null).Target);
    }

    const string Key = "aGVsbG8gd29ybGQgaGVsbG8gd29ybGQgaGVsbG8gd28=";
    internal static string Wg(string extra = "", string endpoint = "vpn.example.com:51820") => $"[Interface]\nPrivateKey = {Key}\nAddress = 10.0.0.2/32, fd00::2/128\nDNS = 10.0.0.1\n{extra}\n[Peer] # server\nPublicKey = {Key}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = {endpoint}\nPersistentKeepalive = 25\n";

    /// <summary>Exactly what "nexus-gateway add" prints (server/gateway/nexus_gateway.py).</summary>
    [Fact]
    public void Reads_the_configuration_of_the_NEXUS_gateway()
    {
        string key = Convert.ToBase64String(new byte[32]);
        var c = WireGuardConfig.Parse($"[Interface]\nPrivateKey = {key}\nAddress = 10.86.0.2/32, fd86:6e78::2/128\nDNS = 1.1.1.1\nMTU = 1420\n\n[Peer]\nPublicKey = {key}\nPresharedKey = {key}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = vpn.example.com:51820\nPersistentKeepalive = 25\n");
        Assert.Equal(("vpn.example.com", 51820, 1420, 25, key), (c.EndpointHost, c.EndpointPort, c.Mtu, c.KeepAlive, c.PresharedKey));
        Assert.Equal((2, 2), (c.Addresses.Count, c.AllowedIps.Count));
    }

    [Fact]
    public void WireGuard_config_is_parsed()
    {
        var c = WireGuardConfig.Parse(Wg("MTU = 1380"));
        Assert.Equal(("vpn.example.com", 51820, 1380, 25), (c.EndpointHost, c.EndpointPort, c.Mtu, c.KeepAlive));
        Assert.Equal(["10.0.0.2/32", "fd00::2/128"], c.Addresses.Select(a => a.ToString()));
        Assert.Equal("fd00::1", WireGuardConfig.Parse(Wg(endpoint: "[fd00::1]:5")).EndpointHost);
    }

    [Theory]
    [InlineData("PostUp = calc.exe", "PostUp")]
    [InlineData("MTU = 99999", "MTU")]
    public void WireGuard_config_rejects_dangerous_or_invalid_lines(string line, string mentions) => Assert.Contains(mentions, Assert.Throws<FormatException>(() => WireGuardConfig.Parse(Wg(line))).Message);

    [Fact]
    public void Firewall_rule_validation()
    {
        Assert.NotNull(new FirewallRule { Name = "empty" }.Validate());
        Assert.NotNull(new FirewallRule { Name = "p", PortFrom = 90, PortTo = 80 }.Validate());
        Assert.NotNull(new FirewallRule { Name = "d", Domain = "example.com", PortFrom = 80 }.Validate());
        Assert.NotNull(new FirewallRule { Name = "a", ApplicationPath = "app.exe" }.Validate());
        Assert.Null(new FirewallRule { Name = "ok", RemoteCidr = "1.2.3.0/24", Protocol = TransportProtocol.Tcp, PortFrom = 443 }.Validate());
    }
}
