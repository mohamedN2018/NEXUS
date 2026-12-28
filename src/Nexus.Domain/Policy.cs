namespace Nexus.Domain;

/// <summary>Who asked for a traffic policy. Automatic sources never override what the user or a quota decided.</summary>
public enum PolicySource { User, Quota, Gaming, Intelligence }
public enum TrafficPriority { Low, Normal, High }
/// <summary>Background means every application except the listed ones; only automatic sources use it.</summary>
public enum TrafficTarget { Device, Application, Folder, Background }

/// <summary>
/// One bandwidth rule. All traffic that matches shares its limit, so two processes of one program do not get it twice.
/// Limits are in bits per second; null means "no limit in this direction".
/// </summary>
public sealed record TrafficPolicy
{
    public const long MinBps = 64_000, MaxBps = 100_000_000_000;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public TrafficTarget Target { get; init; } = TrafficTarget.Application;
    /// <summary>Program file or folder. A folder covers programs whose file moves with every update.</summary>
    public string? Path { get; init; }
    public IReadOnlyList<string> Except { get; init; } = [];
    public long? DownBps { get; init; }
    public long? UpBps { get; init; }
    public TrafficPriority? Priority { get; init; }
    public RuleSchedule? Schedule { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    /// <summary>Until then the limits are lifted, but the policy still counts as the user's decision for the program.</summary>
    public DateTimeOffset? BoostUntil { get; init; }
    public bool Enabled { get; init; } = true;
    public PolicySource Source { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public bool IsEffective(DateTimeOffset now) => Enabled && (ExpiresAt is null || ExpiresAt > now) && (Schedule is null || Schedule.IsActive(now.LocalDateTime));
    public bool Boosted(DateTimeOffset now) => BoostUntil > now;

    public bool Matches(string? exe) => Target switch
    {
        TrafficTarget.Device => true,
        // An unknown program is background: a game is always known by its file.
        TrafficTarget.Background => exe is null || !Except.Any(e => AppPath.Covers(e, exe)),
        TrafficTarget.Application => exe is not null && exe.Equals(Path, StringComparison.OrdinalIgnoreCase),
        _ => exe is not null && Path is not null && AppPath.InFolder(Path, exe),
    };

    /// <summary>Returns null when valid, otherwise a user-readable reason.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 200) return "Rule name must be 1-200 characters.";
        if (!Enum.IsDefined(Target) || (Priority is { } p && !Enum.IsDefined(p))) return "The request is missing its data.";
        if (Target is TrafficTarget.Application or TrafficTarget.Folder && !AppPath.IsLocal(Path)) return "Application path must be a full path.";
        if (Target == TrafficTarget.Folder && System.IO.Path.GetPathRoot(Path)!.TrimEnd('\\') == Path!.TrimEnd('\\')) return "Choose a program folder, not a whole drive.";
        if (DownBps is < MinBps or > MaxBps || UpBps is < MinBps or > MaxBps) return "A speed limit must be at least 64 kbit/s.";
        if (DownBps is null && UpBps is null && Priority is null) return "Set a speed limit or a priority.";
        return null;
    }
}

public static class AppPath
{
    /// <summary>
    /// A full path that starts with a drive letter. A path to another computer must never be stored: the service would look
    /// for the file, and Windows would sign in to that computer with the account of this PC.
    /// </summary>
    public static bool IsLocal([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? path) => path is { Length: > 3 and <= 1024 } && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' && Path.IsPathFullyQualified(path);

    public static bool InFolder(string folder, string exe)
    {
        folder = folder.TrimEnd('\\');
        return exe.Length > folder.Length + 1 && exe[folder.Length] == '\\' && exe.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An entry may name a program file or a folder.</summary>
    public static bool Covers(string entry, string exe) => exe.Equals(entry, StringComparison.OrdinalIgnoreCase) || InFolder(entry, exe);
}

/// <summary>What applies to one program right now. Traffic must pass every limit in the list.</summary>
public sealed record TrafficDecision(IReadOnlyList<TrafficPolicy> Limits, TrafficPriority Priority, string PriorityReason)
{
    public static readonly TrafficDecision None = new([], TrafficPriority.Normal, "default");
}

/// <summary>
/// The single place where policies of all modules meet. Blocking is separate: the firewall and kill switch act below
/// this layer, so nothing decided here can open a blocked connection.
/// </summary>
public static class PolicyArbiter
{
    public static TrafficDecision Resolve(IReadOnlyList<TrafficPolicy> policies, string? exe, DateTimeOffset now)
    {
        if (policies.Count == 0) return TrafficDecision.None;
        TrafficPolicy? app = null, game = null, auto = null;
        List<TrafficPolicy>? limits = null;
        foreach (var p in policies)
        {
            if (!p.IsEffective(now) || !p.Matches(exe)) continue;
            switch (p.Source)
            {
                // The exact program wins over its folder, and a deeper folder over a higher one.
                case PolicySource.User when p.Target is TrafficTarget.Application or TrafficTarget.Folder:
                    if (app is null || Rank(p) > Rank(app)) app = p;
                    break;
                case PolicySource.User or PolicySource.Quota: Limit(p); break;
                case PolicySource.Gaming: if (game is null || Rank(p) > Rank(game)) game = p; break;
                default: if (auto is null || Rank(p) > Rank(auto)) auto = p; break;
            }
        }
        if (app is not null) Limit(app);
        var automatic = app is null ? game ?? auto : null;
        if (automatic is not null) Limit(automatic);
        var chosen = app?.Priority is not null ? app : game?.Priority is not null ? game : auto?.Priority is not null ? auto : null;
        // A user's own rule without a priority still keeps automatic modules from changing the program's priority.
        if (app is not null && app.Priority is null) chosen = null;
        return new(limits ?? [], chosen?.Priority ?? TrafficPriority.Normal, chosen?.Name ?? "default");

        void Limit(TrafficPolicy p) { if (p is { DownBps: not null } or { UpBps: not null } && !p.Boosted(now)) (limits ??= []).Add(p); }
        static int Rank(TrafficPolicy p) => p.Target switch { TrafficTarget.Application => int.MaxValue, TrafficTarget.Folder => p.Path!.Length, TrafficTarget.Background => 1, _ => 0 };
    }
}
