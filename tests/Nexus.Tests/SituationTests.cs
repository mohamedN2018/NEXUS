using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Infrastructure;

namespace Nexus.Tests;

public class SituationTests
{
    [Theory]
    [InlineData("v2.0.1", "2.0.0", "2.0.1")]
    [InlineData("v2.10.0", "2.9.3", "2.10.0")]
    [InlineData("v2.0.0", "2.0.0", null)]
    [InlineData("v1.4.0", "2.0.0", null)]
    [InlineData("v3", "2.0.0", null)]
    [InlineData("v2.1.0-beta", "2.0.0", null)]
    [InlineData("https://example.com", "2.0.0", null)]
    [InlineData(null, "2.0.0", null)]
    public void Only_a_newer_finished_version_is_told(string? tag, string current, string? expected) => Assert.Equal(expected, Release.Newer(tag, current));

    static readonly DateTime Noon = new(2026, 3, 4, 12, 0, 0);
    static readonly IReadOnlyList<(string, NetworkKind)> Home = [("Home WiFi", NetworkKind.Private)], Cafe = [("Cafe", NetworkKind.Public)];
    static readonly Situation Work = new() { Name = "Work", Schedule = new RuleSchedule(127, new(9, 0), new(17, 0)) }, Game = new() { Name = "Game", WithGame = true },
        Public = new() { Name = "Public", OnPublicNetworks = true }, Own = new() { Name = "Own", Networks = ["cafe"] };
    static readonly IReadOnlyList<Situation> All = [Public, Work, Game, Own];

    [Fact]
    public void The_choice_of_the_user_goes_before_game_time_and_network()
    {
        (string?, SituationReason) Choose(bool automatic, Guid? manual, bool game, DateTime at, IReadOnlyList<(string, NetworkKind)> nets) { var (m, r) = SituationArbiter.Choose(All, automatic, manual, game, at, nets); return (m?.Name, r); }
        Assert.Equal(("Public", SituationReason.Manual), Choose(true, Public.Id, true, Noon, Home));
        Assert.Equal(("Public", SituationReason.Manual), Choose(false, Public.Id, false, Noon, Home));
        Assert.Equal(("Game", SituationReason.Game), Choose(true, null, true, Noon, Cafe));
        Assert.Equal(("Work", SituationReason.Time), Choose(true, null, false, Noon, Cafe));
        Assert.Equal(("Own", SituationReason.Network), Choose(true, null, false, Noon.AddHours(8), Cafe));
        Assert.Equal(("Public", SituationReason.Network), Choose(true, null, false, Noon.AddHours(8), [("Airport", NetworkKind.Public)]));
        Assert.Equal((null, SituationReason.None), Choose(true, null, false, Noon.AddHours(8), Home));
        Assert.Equal((null, SituationReason.None), Choose(false, null, true, Noon, Cafe));
        Assert.Equal((null, SituationReason.None), Choose(true, Guid.NewGuid(), false, Noon.AddHours(8), Home)); // A deleted mode.
    }

    [Fact]
    public void Standard_modes_are_valid_and_start_nothing_before_the_user_agrees()
    {
        var s = new SituationSettings();
        Assert.Null(s.Validate());
        Assert.False(s.Automatic);
        Assert.Null(s.Manual);
        Assert.NotNull((s with { Modes = [Work, Work] }).Validate());
        Assert.NotNull((Work with { Privacy = PrivacyLevel.Own }).Validate());
    }

    [Fact]
    public void Privacy_levels_and_their_lists_match_both_ways()
    {
        foreach (var l in Enum.GetValues<PrivacyLevel>().Where(l => l != PrivacyLevel.Own)) Assert.Equal(l, PrivacyLevels.Of([.. PrivacyLevels.Lists(l)]));
        Assert.Equal(PrivacyLevel.Own, PrivacyLevels.Of(["ads"]));
        var known = Nexus.Engine.Security.Blocklist.Sources.Select(s => s.Id).ToHashSet();
        Assert.All(Enum.GetValues<PrivacyLevel>().SelectMany(PrivacyLevels.Lists), id => Assert.Contains(id, known));
    }

    [Fact]
    public void Incoming_block_leaves_the_way_out_the_address_and_this_pc_alone()
    {
        var f = FilterCompiler.Incoming();
        Assert.All(f, x => Assert.True(x.Layer is FilterLayer.InboundV4 or FilterLayer.InboundV6));
        Assert.Equal(2, f.Count(x => !x.Permit));
        Assert.Contains(f, x => x.LoopbackOnly);
        Assert.Contains(f, x => x is { Permit: true, RemotePort.From: 67 });
    }

    static NetworkFacts Facts(string mac = "AA:00:00:00:00:01", string gateway = "192.168.1.1", params string[] dns) => new("eth", gateway, mac, dns, [new(gateway, mac)]);

    [Fact]
    public void A_change_of_router_or_dns_counts_only_within_one_connection()
    {
        Assert.False(NetworkWatch.RouterChanged(null, Facts()));
        Assert.False(NetworkWatch.RouterChanged(Facts(), Facts()));
        Assert.True(NetworkWatch.RouterChanged(Facts(), Facts("AA:00:00:00:00:02")));
        Assert.False(NetworkWatch.RouterChanged(Facts(), Facts("AA:00:00:00:00:02", "192.168.2.1")));
        Assert.True(NetworkWatch.DnsChanged(Facts(), Facts(dns: "203.0.113.5")));
        Assert.False(NetworkWatch.DnsChanged(Facts(dns: "203.0.113.5"), Facts())); // Back to automatic is no danger.
        Assert.False(NetworkWatch.DnsChanged(null, Facts(dns: "203.0.113.5")));
    }

    [Fact]
    public void Talks_are_added_up_by_program_and_destination()
    {
        using var d = new TempDir();
        using var r = new SqliteRepository(d.File("t.db"));
        var now = DateTimeOffset.UtcNow;
        ConnectionInfo C(string path, string remote, string? domain, long sent, DateTimeOffset at) => new() { Protocol = TransportProtocol.Tcp, LocalAddress = "a", LocalPort = 1, RemoteAddress = remote, RemotePort = 443, State = "Closed", ProcessId = 1, ProcessName = Path.GetFileNameWithoutExtension(path), ExecutablePath = path, Domain = domain, BytesSent = sent, BytesReceived = 2 * sent, LastSeen = at };
        r.AddConnections([C(@"C:\a\x.exe", "203.0.113.1", null, 5, now), C(@"C:\a\x.exe", "203.0.113.1", "example.com", 7, now), C(@"C:\b\x.exe", "203.0.113.1", null, 1, now), C(@"C:\a\x.exe", "203.0.113.2", null, 1, now.AddDays(-3))]);
        var one = Assert.Single(r.QueryTalks(null, @"c:\A\X.exe", now.AddDays(-1)));
        Assert.Equal(("example.com", 2L, 12L, 24L), (one.Domain, one.Connections, one.Sent, one.Received));
        Assert.Equal(2, r.QueryTalks(null, null, now.AddDays(-1)).Count);
        Assert.Equal(3, r.QueryTalks("x", null, now.AddDays(-7)).Count);
    }
}
