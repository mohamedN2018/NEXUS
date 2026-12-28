namespace Nexus.Domain;

public enum GameSource { Steam, Epic, KnownList, Manual }
public enum GamingProfile { Competitive, Casual, Streaming, Downloads, Cloud }

/// <summary>A game on this PC. The path is its folder or its program file.</summary>
public sealed record Game(string Path, string Name, GameSource Source);

/// <summary>What the user decided about one game.</summary>
public sealed record GameChoice
{
    public required string Path { get; init; }
    public string? Name { get; init; }
    /// <summary>Null keeps the standard profile.</summary>
    public GamingProfile? Profile { get; init; }
    /// <summary>Found by mistake, for example a tool that came from a game store.</summary>
    public bool Ignored { get; init; }
    public bool Manual { get; init; }

    public string? Validate()
    {
        if (!System.IO.Path.IsPathFullyQualified(Path) || Path.Length > 1024 || Path.StartsWith(@"\\", StringComparison.Ordinal)) return "Choose a program or folder on this PC.";
        if (System.IO.Path.GetPathRoot(Path)!.TrimEnd('\\') == Path.TrimEnd('\\')) return "Choose a program folder, not a whole drive.";
        if (Name is { Length: 0 or > 200 }) return "The name must be 1-200 characters.";
        return null;
    }
}

public sealed record GamingSettings
{
    public bool Detect { get; init; } = true;
    /// <summary>Slows other programs down while a game runs. Needs Traffic Management.</summary>
    public bool ReduceBackground { get; init; } = true;
    /// <summary>Sends small pings to the game server and the router while a game runs.</summary>
    public bool Measure { get; init; } = true;
    public GamingProfile Profile { get; init; } = GamingProfile.Casual;
}

/// <summary>
/// What a profile does. Shares are parts of the line speed that all other programs get together; null means no limit,
/// only a lower priority. No profile changes the route of a running game.
/// </summary>
public sealed record GamingPlan(double? BackgroundDown, double? BackgroundUp, int MeasureSeconds, bool KeepStreaming)
{
    public static GamingPlan For(GamingProfile p) => p switch
    {
        GamingProfile.Competitive => new(0.15, 0.15, 2, false),
        GamingProfile.Streaming => new(0.30, 0.15, 3, true),
        GamingProfile.Downloads => new(null, null, 5, false),
        GamingProfile.Cloud => new(0.15, 0.25, 2, false),
        _ => new(0.50, 0.50, 5, false),
    };
}

/// <summary>Turns a running game into bandwidth policies. The user's own rules and data allowances always win over them.</summary>
public static class GamingPolicies
{
    public const long MinShareBps = 1_000_000;
    static readonly Guid GameId = new("7a5d1c00-3b2e-4f7a-9d10-0c1e5a9b0001"), BackgroundId = new("7a5d1c00-3b2e-4f7a-9d10-0c1e5a9b0002");
    static readonly HashSet<string> Voice = new(["discord.exe", "ts3client_win64.exe", "teamspeak.exe", "mumble.exe", "steamwebhelper.exe", "steam.exe"], StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Streaming = new(["obs64.exe", "obs32.exe", "streamlabs obs.exe", "streamlabs desktop.exe", "xsplit.core.exe", "twitchstudio.exe"], StringComparer.OrdinalIgnoreCase);

    /// <param name="online">Files of the programs that use the network now, to find voice chat and streaming programs.</param>
    public static IReadOnlyList<TrafficPolicy> Build(Game game, GamingProfile profile, long? linkDown, long? linkUp, IEnumerable<string> online, DateTimeOffset started)
    {
        var plan = GamingPlan.For(profile);
        bool isFile = game.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        var spared = online.Where(p => System.IO.Path.GetFileName(p) is var n && ((Voice.Contains(n) && !IsStore(n)) || (plan.KeepStreaming && Streaming.Contains(n)))).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        return
        [
            new() { Id = GameId, Name = game.Name, Target = isFile ? TrafficTarget.Application : TrafficTarget.Folder, Path = game.Path, Priority = TrafficPriority.High, Source = PolicySource.Gaming, Reason = "The game goes first.", CreatedAt = started },
            new()
            {
                Id = BackgroundId, Name = game.Name, Target = TrafficTarget.Background, Except = [game.Path, .. spared], Priority = TrafficPriority.Low, Source = PolicySource.Gaming, Reason = "Other programs wait while a game runs.", CreatedAt = started,
                DownBps = Share(plan.BackgroundDown, linkDown), UpBps = Share(plan.BackgroundUp, linkUp),
            },
        ];
        static long? Share(double? part, long? link) => part is { } p && link is { } l ? Math.Max(MinShareBps, (long)(l * p)) : null;
        // The Steam client is where the downloads happen that a game must be protected from.
        static bool IsStore(string n) => n.StartsWith("steam", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Where a latency figure comes from. Connection: Windows measured the game's own TCP connection. Ping: an echo request
/// to the same server address, which a server may treat differently from game traffic.
/// </summary>
public enum LatencySource { None, Connection, Ping, TestPoint }

/// <summary>One attempt. A null value is an attempt without an answer. Busy: the line was in heavy use at that moment.</summary>
public readonly record struct LatencySample(DateTimeOffset At, double? Ms, bool Busy = false);

/// <summary>Null fields could not be measured. They are never filled with a guess.</summary>
public sealed record LatencyStats
{
    public double? Median { get; init; }
    public double? P95 { get; init; }
    public double? Jitter { get; init; }
    public double? LossPercent { get; init; }
    public int Samples { get; init; }

    public static readonly LatencyStats Empty = new();
    /// <summary>Below this number of attempts, one lost packet would look like a bad line.</summary>
    public const int MinForLoss = 20;

    public static LatencyStats From(IReadOnlyCollection<LatencySample> samples, bool countLoss = true)
    {
        var ok = samples.Where(s => s.Ms is not null).Select(s => s.Ms!.Value).ToList();
        // A server that never answers is a server that does not answer pings, not a line with 100% loss.
        if (ok.Count == 0) return new() { Samples = samples.Count };
        var sorted = ok.Order().ToList();
        return new()
        {
            Samples = samples.Count, Median = At(sorted, 0.5), P95 = sorted.Count >= MinForLoss ? At(sorted, 0.95) : null,
            // Mean change between neighbours, as in RFC 3550 without its smoothing.
            Jitter = ok.Count >= 3 ? ok.Zip(ok.Skip(1), (a, b) => Math.Abs(a - b)).Average() : null,
            LossPercent = countLoss && samples.Count >= MinForLoss ? (samples.Count - ok.Count) * 100.0 / samples.Count : null,
        };
        static double At(List<double> v, double q) { double i = (v.Count - 1) * q; int n = (int)i; return n + 1 < v.Count ? v[n] + (v[n + 1] - v[n]) * (i - n) : v[n]; }
    }
}

/// <summary>One finished game, kept in the history on this PC.</summary>
public sealed record GameSession
{
    public required string Game { get; init; }
    public required string Path { get; init; }
    public required GamingProfile Profile { get; init; }
    public required DateTimeOffset Start { get; init; }
    public required DateTimeOffset End { get; init; }
    public LatencySource Source { get; init; }
    public required LatencyStats Latency { get; init; }
    /// <summary>The same measurement, only from moments when the line was in heavy use.</summary>
    public LatencyStats? Busy { get; init; }
    /// <summary>Internet traffic of the game in both directions.</summary>
    public long Bytes { get; init; }
    /// <summary>True when other programs were really held back, not only when that was wanted.</summary>
    public bool BackgroundReduced { get; init; }
}

public enum RouteCase { Direct, DirectQos, Vpn, VpnQos }

public sealed record RouteResult
{
    public required RouteCase Case { get; init; }
    public LatencyStats Idle { get; init; } = LatencyStats.Empty;
    public LatencyStats Load { get; init; } = LatencyStats.Empty;
    public double? ThroughputBps { get; init; }
    public long Bytes { get; init; }
    /// <summary>Why there is no result.</summary>
    public string? Error { get; init; }
}

public static class RouteVerdict
{
    /// <summary>A difference that a player could notice and that is larger than normal variation.</summary>
    public const double MinMs = 5, MinShare = 0.10;

    static double? Score(RouteResult r) => r.Error is null ? (r.Load.P95 ?? r.Load.Median ?? r.Idle.Median) : null;
    static double? Loss(RouteResult r) => r.Load.LossPercent ?? r.Idle.LossPercent;

    /// <summary>
    /// The case that was measurably better than the plain direct connection, or null. Loss counts first, because a lost
    /// packet hurts a game more than a few milliseconds.
    /// </summary>
    public static (RouteCase? Best, string Text) Compare(IReadOnlyList<RouteResult> results)
    {
        if (results.FirstOrDefault(r => r.Case == RouteCase.Direct) is not { } direct || Score(direct) is not { } baseMs) return (null, "The direct connection could not be measured, so there is nothing to compare with.");
        var others = results.Where(r => r.Case != RouteCase.Direct && Score(r) is not null).ToList();
        if (others.Count == 0) return (null, "Only the direct connection could be measured.");
        var usable = others.Where(r => (Loss(r) ?? 0) <= (Loss(direct) ?? 0) + 1).OrderBy(r => Score(r)).ToList();
        if (usable.FirstOrDefault() is { } best && baseMs - Score(best) is { } gain && gain >= MinMs && gain >= baseMs * MinShare) return (best.Case, "This one was measurably better than the plain direct connection.");
        return (null, "No clear difference. The plain direct connection is a good choice.");
    }
}
