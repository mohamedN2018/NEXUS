using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Gaming;

namespace Nexus.Tests;

public class GamingTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 28, 18, 0, 0, TimeSpan.Zero);
    static List<LatencySample> Samples(params double?[] ms) => [.. ms.Select((m, i) => new LatencySample(T0.AddSeconds(i), m))];

    [Fact]
    public void Latency_figures_are_right()
    {
        var s = LatencyStats.From(Samples([.. Enumerable.Range(1, 100).Select(i => (double?)i)]));
        Assert.Equal(50.5, s.Median!.Value, 3);
        Assert.Equal(95.05, s.P95!.Value, 3);
        Assert.Equal(1, s.Jitter!.Value, 3);
        Assert.Equal(0, s.LossPercent);
        Assert.Equal(10, LatencyStats.From(Samples([.. Enumerable.Range(0, 20).Select(i => i % 10 == 0 ? null : (double?)30)])).LossPercent);
    }

    [Fact]
    public void Nothing_is_made_up_without_answers()
    {
        // A silent server is unknown. It is not 0 ms and not 100% loss.
        var s = LatencyStats.From(Samples([.. Enumerable.Repeat<double?>(null, 50)]));
        Assert.Null(s.Median); Assert.Null(s.LossPercent); Assert.Null(s.Jitter);
        Assert.Equal(50, s.Samples);
        // Too few samples for a percentile or a loss rate.
        s = LatencyStats.From(Samples(20, 22, null, 21));
        Assert.Equal(21, s.Median); Assert.Null(s.P95); Assert.Null(s.LossPercent);
    }

    [Fact]
    public void Steam_library_is_read_and_tools_are_skipped()
    {
        using var d = new TempDir();
        string root = d.File("Steam"), second = d.File("Lib2");
        foreach (var x in new[] { root, second }) Directory.CreateDirectory(Path.Combine(x, "steamapps"));
        File.WriteAllText(Path.Combine(root, @"steamapps\libraryfolders.vdf"), $"\"libraryfolders\"\n{{\n\"0\" {{ \"path\"\t\t\"{root.Replace("\\", @"\\")}\" }}\n\"1\" {{ \"path\"\t\t\"{second.Replace("\\", @"\\")}\" }}\n\"2\" {{ \"path\" \"\\\\\\\\server\\\\share\" }}\n}}");
        File.WriteAllText(Path.Combine(root, @"steamapps\appmanifest_730.acf"), "\"AppState\" { \"appid\" \"730\" \"name\" \"Counter-Strike 2\" \"installdir\" \"Counter-Strike Global Offensive\" }");
        File.WriteAllText(Path.Combine(root, @"steamapps\appmanifest_228980.acf"), "\"AppState\" { \"appid\" \"228980\" \"name\" \"Steamworks Common Redistributables\" \"installdir\" \"Steamworks Shared\" }");
        File.WriteAllText(Path.Combine(second, @"steamapps\appmanifest_1.acf"), "\"AppState\" { \"appid\" \"1\" \"name\" \"Bad\" \"installdir\" \"..\\\\..\\\\Windows\" }");
        File.WriteAllText(Path.Combine(second, @"steamapps\appmanifest_2.acf"), "\"AppState\" { \"appid\" \"2\" \"name\" \"Second\" \"installdir\" \"Second Game\" }");
        var games = GameCatalog.SteamGames(root).ToList();
        Assert.Equal(["Counter-Strike 2", "Second"], games.Select(g => g.Name));
        Assert.Equal(Path.Combine(second, @"steamapps\common\Second Game"), games[1].Path);
    }

    [Fact]
    public void Epic_manifests_are_read()
    {
        using var d = new TempDir();
        File.WriteAllText(d.File("a.item"), """{"DisplayName":"Fortnite","InstallLocation":"C:\\Games\\Fortnite","AppCategories":["public","games"]}""");
        File.WriteAllText(d.File("b.item"), """{"DisplayName":"Engine","InstallLocation":"C:\\UE_5","AppCategories":["engines"]}""");
        File.WriteAllText(d.File("c.item"), "not json");
        File.WriteAllText(d.File("e.item"), """{"DisplayName":"Remote","InstallLocation":"\\\\server\\share\\x","AppCategories":["games"]}""");
        Assert.Equal([new Game(@"C:\Games\Fortnite", "Fortnite", GameSource.Epic)], GameCatalog.EpicGames(d.Path));
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData("//server/share/x")]
    [InlineData(@"\\?\UNC\server\x")]
    [InlineData(@"C:\")]
    [InlineData("")]
    [InlineData(null)]
    public void Only_local_folders_are_opened(string? path) => Assert.Null(GameCatalog.Local(path));

    [Fact]
    public void Games_are_recognised_and_the_user_has_the_last_word()
    {
        var c = new GameCatalog();
        Assert.Equal("VALORANT", c.Find(@"D:\Riot\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe")!.Name);
        Assert.Null(c.Find(@"C:\Windows\explorer.exe"));
        c.Choices = [new() { Path = @"D:\Portable\MyGame", Manual = true, Name = "My game" }, new() { Path = @"D:\Tools\cs2.exe", Ignored = true }];
        Assert.Equal("My game", c.Find(@"D:\Portable\MyGame\bin\game.exe")!.Name);
        Assert.Null(c.Find(@"D:\Portable\MyGame\UnityCrashHandler64.exe"));
        Assert.Null(c.Find(@"D:\Portable\MyGameTools\x.exe"));
        Assert.Null(c.Find(@"D:\Tools\cs2.exe"));
        Assert.NotNull(c.Find(@"D:\Steam\cs2.exe"));
        Assert.True(GameCatalog.IsCloud(@"C:\x\GeForceNOW.exe"));
    }

    [Theory]
    [InlineData(@"\\server\x", false)]
    [InlineData(@"C:\", false)]
    [InlineData(@"relative\x", false)]
    [InlineData(@"D:\Games\X", true)]
    public void Choices_are_checked(string path, bool ok) => Assert.Equal(ok, new GameChoice { Path = path }.Validate() is null);

    [Fact]
    public void Profiles_hold_other_programs_back_but_not_the_game_or_voice()
    {
        var game = new Game(@"D:\Games\X", "X", GameSource.Steam);
        string[] online = [@"C:\Apps\Discord.exe", @"C:\Steam\steam.exe", @"C:\obs\obs64.exe", @"C:\chrome.exe"];
        var p = GamingPolicies.Build(game, GamingProfile.Competitive, 100_000_000, 20_000_000, online, T0);
        Assert.All(p, x => Assert.Null(x.Validate()));
        TrafficDecision For(string exe) => PolicyArbiter.Resolve(p, exe, T0);
        Assert.Equal(TrafficPriority.High, For(@"D:\Games\X\bin\x.exe").Priority);
        Assert.Empty(For(@"D:\Games\X\bin\x.exe").Limits);
        Assert.Empty(For(@"C:\Apps\Discord.exe").Limits);
        Assert.Equal(15_000_000, Assert.Single(For(@"C:\chrome.exe").Limits).DownBps);
        Assert.Equal(3_000_000, For(@"C:\Steam\steam.exe").Limits[0].UpBps); // Steam itself downloads.
        Assert.Single(For(@"C:\obs\obs64.exe").Limits);
        p = GamingPolicies.Build(game, GamingProfile.Streaming, 100_000_000, 20_000_000, online, T0);
        Assert.Empty(PolicyArbiter.Resolve(p, @"C:\obs\obs64.exe", T0).Limits);
        p = GamingPolicies.Build(game, GamingProfile.Downloads, 100_000_000, 20_000_000, online, T0);
        Assert.Equal((0, TrafficPriority.Low), (PolicyArbiter.Resolve(p, @"C:\chrome.exe", T0).Limits.Count, PolicyArbiter.Resolve(p, @"C:\chrome.exe", T0).Priority));
        // Without a known line speed a share cannot be calculated, and none is guessed.
        Assert.Null(GamingPolicies.Build(game, GamingProfile.Competitive, null, null, online, T0)[1].DownBps);
        // Slow lines keep a usable minimum.
        Assert.Equal(GamingPolicies.MinShareBps, GamingPolicies.Build(game, GamingProfile.Competitive, 2_000_000, 1_000_000, online, T0)[1].DownBps);
    }

    [Fact]
    public void A_users_rule_beats_the_gaming_profile()
    {
        var gaming = GamingPolicies.Build(new Game(@"D:\Games\X", "X", GameSource.Steam), GamingProfile.Competitive, 100_000_000, 20_000_000, [], T0);
        var user = new TrafficPolicy { Name = "chrome", Path = @"C:\chrome.exe", DownBps = 50_000_000 };
        Assert.Equal(50_000_000, Assert.Single(PolicyArbiter.Resolve([user, .. gaming], @"C:\chrome.exe", T0).Limits).DownBps);
    }

    static GameFlow Flow(TransportProtocol p, string remote, long bytes) => new(p, new(IPAddress.Parse("192.168.1.5"), 5000), IPEndPoint.Parse(remote), bytes);

    [Fact]
    public void Server_is_the_address_with_the_game_traffic()
    {
        var f = new ServerFinder();
        Assert.Null(f.Update([]));
        // A download from the web shop is larger, but the match runs over UDP.
        Assert.Equal("5.5.5.5:7777", f.Update([Flow(TransportProtocol.Tcp, "9.9.9.9:443", 200_000), Flow(TransportProtocol.Udp, "5.5.5.5:7777", 20_000), Flow(TransportProtocol.Udp, "8.8.8.8:53", 900_000)])!.Value.Remote.ToString());
        // A short burst elsewhere does not change the server.
        Assert.Equal("5.5.5.5:7777", f.Update([Flow(TransportProtocol.Udp, "6.6.6.6:7777", 30_000), Flow(TransportProtocol.Udp, "5.5.5.5:7777", 20_000)])!.Value.Remote.ToString());
        // A new match on another server does.
        GameFlow? now = null;
        for (int i = 0; i < 6; i++) now = f.Update([Flow(TransportProtocol.Udp, "6.6.6.6:7777", 30_000)]);
        Assert.Equal("6.6.6.6:7777", now!.Value.Remote.ToString());
        for (int i = 0; i < 40; i++) now = f.Update([]);
        Assert.Null(now);
    }

    [Fact]
    public async Task Ping_measures_an_address_that_answers_and_reports_silence_as_null()
    {
        Assert.InRange((await Icmp.PingAsync(IPAddress.Loopback, null))!.Value, 0, 50);
        Assert.Null(await Icmp.PingAsync(IPAddress.Parse("192.0.2.1"), null, 300)); // Reserved for documentation, so nobody answers.
        Assert.Null(await Icmp.PingAsync(IPAddress.IPv6Loopback, null));
    }

    static RouteResult R(RouteCase c, double? idle, double? load = null, double loss = 0, string? error = null) => new() { Case = c, Idle = new() { Median = idle, LossPercent = loss }, Load = new() { Median = load, P95 = load, LossPercent = loss }, Error = error };

    [Fact]
    public void Verdict_needs_a_real_difference()
    {
        Assert.Equal(RouteCase.DirectQos, RouteVerdict.Compare([R(RouteCase.Direct, 30, 180), R(RouteCase.DirectQos, 30, 38), R(RouteCase.Vpn, 45, 190)]).Best);
        Assert.Null(RouteVerdict.Compare([R(RouteCase.Direct, 30), R(RouteCase.Vpn, 27)]).Best); // 3 ms is noise.
        Assert.Null(RouteVerdict.Compare([R(RouteCase.Direct, 300), R(RouteCase.Vpn, 290)]).Best);
        Assert.Null(RouteVerdict.Compare([R(RouteCase.Direct, 60), R(RouteCase.Vpn, 30, null, 5)]).Best); // Faster, but it loses packets.
        Assert.Null(RouteVerdict.Compare([R(RouteCase.Direct, null, null, 0, "x"), R(RouteCase.Vpn, 30)]).Best);
        Assert.Null(RouteVerdict.Compare([R(RouteCase.Direct, 60), R(RouteCase.Vpn, null, null, 0, "not connected")]).Best);
    }

    sealed class LabRig : IDisposable
    {
        public readonly LocalServer Server;
        public long Served;
        public LabRig() => Server = new LocalServer(async (_, s, _, ct) =>
        {
            var b = new byte[4096];
            int n = await s.ReadAsync(b, ct);
            long size = long.Parse(System.Text.Encoding.ASCII.GetString(b, 0, n).Split("bytes=")[1].Split(' ')[0]);
            await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {size}\r\nConnection: close\r\n\r\n"), ct);
            var piece = new byte[16 * 1024];
            // About 40 Mbit/s for each connection, so that the download lasts long enough to measure.
            while (size > 0) { int k = (int)Math.Min(size, piece.Length); await s.WriteAsync(piece.AsMemory(0, k), ct); size -= k; Interlocked.Add(ref Served, k); await Task.Delay(3, ct); }
        });
        public void Dispose() => Server.Dispose();
    }

    [Fact]
    public async Task Route_lab_measures_every_case_and_never_downloads_more_than_allowed()
    {
        using var rig = new LabRig();
        var asked = new System.Collections.Concurrent.ConcurrentBag<IPAddress?>();
        var lab = new RouteLab(new PlainEgress(), (_, _) => throw new InvalidOperationException()) { LoadUrl = $"http://127.0.0.1:{rig.Server.Port}/?bytes=", IdleProbes = 25, Gap = TimeSpan.FromMilliseconds(5), LoadTime = TimeSpan.FromSeconds(1.5), Ping = (_, s) => { asked.Add(s); return Task.FromResult<double?>(20); } };
        IPAddress a = IPAddress.Parse("192.168.1.5"), b = IPAddress.Parse("10.8.0.2");
        var clockPace = 0L;
        var r = await lab.RunAsync(IPAddress.Loopback,
        [
            new(RouteCase.Direct, IEgress.Direct, a, null), new(RouteCase.DirectQos, IEgress.Direct, a, async (n, ct) => { Interlocked.Add(ref clockPace, n); await Task.Delay(20, ct); }),
            new(RouteCase.Vpn, Guid.NewGuid(), b, null, "This VPN is not connected. Connect it first."),
        ], 24_000_000, default);
        Assert.Equal([RouteCase.Direct, RouteCase.DirectQos, RouteCase.Vpn], r.Select(x => x.Case));
        Assert.Equal(20, r[0].Idle.Median); Assert.Equal(20, r[0].Load.Median);
        Assert.True(r[0].ThroughputBps > r[1].ThroughputBps, $"{r[0].ThroughputBps} > {r[1].ThroughputBps}");
        Assert.True(clockPace > 0);
        Assert.Equal("This VPN is not connected. Connect it first.", r[2].Error);
        Assert.Null(r[2].Idle.Median);
        Assert.True(rig.Served <= 48_000_000);
        Assert.DoesNotContain(b, asked);
    }

    [Fact]
    public async Task Route_lab_without_download_sends_no_request()
    {
        using var rig = new LabRig();
        var lab = new RouteLab(new PlainEgress(), (_, _) => throw new InvalidOperationException()) { LoadUrl = $"http://127.0.0.1:{rig.Server.Port}/?bytes=", IdleProbes = 25, Gap = TimeSpan.FromMilliseconds(1), Ping = (_, _) => Task.FromResult<double?>(null) };
        var r = await lab.RunAsync(IPAddress.Loopback, [new(RouteCase.Direct, IEgress.Direct, null, null)], 0, default);
        Assert.Equal("The address does not answer on this route.", r[0].Error);
        Assert.Equal(0, rig.Server.Connections);
    }
}
