using System.Globalization;
using System.Net;

namespace Nexus.Domain;

/// <summary>Who asked for a traffic policy. Automatic sources never override what the user or a quota decided.</summary>
public enum PolicySource { User, Quota, Gaming, Intelligence }
/// <summary>Critical goes before everything else. New values stand at the end, because rules are stored with them.</summary>
public enum TrafficPriority { Low, Normal, High, Critical }
/// <summary>Background means every application except the listed ones; only automatic sources use it.</summary>
public enum TrafficTarget { Device, Application, Folder, Background }
/// <summary>Together: all connections of a rule share its limit. Connection: each connection gets the whole limit for itself.</summary>
public enum LimitShare { Together, Connection }

/// <summary>What is known about one connection when its rules are chosen. Host is null when no name was seen.</summary>
public readonly record struct TrafficFlow(string? Exe, IPAddress? Remote = null, int Port = 0, TransportProtocol Protocol = TransportProtocol.Tcp, string? Host = null);

/// <summary>
/// One bandwidth rule. All traffic that matches shares its limit, so two processes of one program do not get it twice.
/// Limits are in bits per second; null means "no limit in this direction". A rule with sites, addresses, ports or a
/// protocol concerns only these connections, and its limit applies on top of the limit of the program.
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
    /// <summary>The number stays while its limit is switched off, so that it can be switched on again.</summary>
    public bool DownOff { get; init; }
    public bool UpOff { get; init; }
    public long? LimitDown => DownOff ? null : DownBps;
    public long? LimitUp => UpOff ? null : UpBps;
    public bool Limits => LimitDown is not null || LimitUp is not null;
    public LimitShare Share { get; init; }
    /// <summary>These connections pass every speed limit of the user and of automation. A used-up allowance still counts.</summary>
    public bool Exempt { get; init; }
    /// <summary>Domains such as "example.com", which includes everything below it.</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];
    /// <summary>Addresses or networks such as "203.0.113.0/24".</summary>
    public IReadOnlyList<string> Addresses { get; init; } = [];
    /// <summary>Remote ports and ranges such as "80, 443, 5000-6000".</summary>
    public string? Ports { get; init; }
    public TransportProtocol? Protocol { get; init; }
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

    /// <summary>Only a part of the traffic of its target is meant.</summary>
    public bool Filtered => Hosts.Count > 0 || Addresses.Count > 0 || !string.IsNullOrWhiteSpace(Ports) || Protocol is not null;

    /// <summary>The same traffic as another rule. Two such rules would contradict each other.</summary>
    public bool SameTraffic(TrafficPolicy o) => Target == o.Target && string.Equals(Path, o.Path, StringComparison.OrdinalIgnoreCase) && Protocol == o.Protocol && (Ports ?? "").Replace(" ", "") == (o.Ports ?? "").Replace(" ", "") &&
        Hosts.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(o.Hosts) && Addresses.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(o.Addresses);

    public bool Matches(in TrafficFlow f)
    {
        if (!Matches(f.Exe)) return false;
        if (!Filtered) return true;
        if (Protocol is { } p && p != f.Protocol) return false;
        int port = f.Port;
        if (!string.IsNullOrWhiteSpace(Ports) && !(PortRanges(Ports)?.Any(r => port >= r.From && port <= r.To) == true)) return false;
        if (Addresses.Count > 0) { var ip = f.Remote; if (ip is null || !Addresses.Any(a => Cidr.TryParse(a, out var c) && c.Contains(ip))) return false; }
        if (Hosts.Count > 0) { var host = f.Host; if (host is null || !Hosts.Any(h => DomainPattern.Matches(h, host))) return false; }
        return true;
    }

    /// <summary>Null when the text is not a list of ports.</summary>
    public static IReadOnlyList<(int From, int To)>? PortRanges(string? text)
    {
        var all = new List<(int, int)>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var x = part.Split('-', StringSplitOptions.TrimEntries);
            if (x.Length > 2 || !int.TryParse(x[0], NumberStyles.None, CultureInfo.InvariantCulture, out int from) || !int.TryParse(x[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int to) || from < 1 || to > 65535 || from > to) return null;
            all.Add((from, to));
        }
        return all.Count is 0 or > 50 ? null : all;
    }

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
        if (!Enum.IsDefined(Target) || !Enum.IsDefined(Share) || Protocol is { } t && !Enum.IsDefined(t) || Hosts is null || Addresses is null || (Priority is { } p && !Enum.IsDefined(p))) return "The request is missing its data.";
        if (Target is TrafficTarget.Application or TrafficTarget.Folder && !AppPath.IsLocal(Path)) return "Application path must be a full path.";
        if (Target == TrafficTarget.Folder && System.IO.Path.GetPathRoot(Path)!.TrimEnd('\\') == Path!.TrimEnd('\\')) return "Choose a program folder, not a whole drive.";
        if (DownBps is < MinBps or > MaxBps || UpBps is < MinBps or > MaxBps) return "A speed limit must be at least 64 kbit/s.";
        if (Hosts.Count > 100 || Addresses.Count > 100) return "At most 100 sites and 100 addresses are possible in one rule.";
        if (Hosts.Any(h => !DomainPattern.IsValid(h))) return "Enter a valid domain.";
        if (Addresses.Any(a => !Cidr.TryParse(a, out _))) return "Enter valid addresses, such as 203.0.113.7 or 203.0.113.0/24.";
        if (!string.IsNullOrWhiteSpace(Ports) && PortRanges(Ports) is null) return "Port range is not valid.";
        if (Exempt && (DownBps is not null || UpBps is not null)) return "Choose either a speed limit or full speed.";
        if (DownBps is null && UpBps is null && Priority is null && !Exempt) return "Set a speed limit or a priority.";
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
    public static TrafficDecision Resolve(IReadOnlyList<TrafficPolicy> policies, string? exe, DateTimeOffset now) => Resolve(policies, new TrafficFlow(exe), now);
    public static TrafficDecision Resolve(IReadOnlyList<TrafficPolicy> policies, in TrafficFlow flow, DateTimeOffset now)
    {
        if (policies.Count == 0) return TrafficDecision.None;
        TrafficPolicy? app = null, game = null, auto = null, part = null;
        bool exempt = false;
        List<TrafficPolicy>? limits = null;
        foreach (var p in policies)
        {
            if (!p.IsEffective(now) || !p.Matches(flow)) continue;
            if (p is { Source: PolicySource.User, Exempt: true } && (p.Filtered || p.Target == TrafficTarget.Device)) exempt = true;
            switch (p.Source)
            {
                // A rule for some connections comes on top, and its priority is the more exact one.
                case PolicySource.User when p.Filtered:
                    Limit(p);
                    if (p.Priority is not null && (part is null || Rank(p) > Rank(part))) part = p;
                    break;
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
        if (part is not null) chosen = part;
        if (exempt || app?.Exempt == true) limits?.RemoveAll(l => l.Source != PolicySource.Quota);
        return new(limits ?? [], chosen?.Priority ?? TrafficPriority.Normal, chosen?.Name ?? "default");

        void Limit(TrafficPolicy p) { if (p.Limits && !p.Boosted(now)) (limits ??= []).Add(p); }
        static int Rank(TrafficPolicy p) => p.Target switch { TrafficTarget.Application => int.MaxValue, TrafficTarget.Folder => p.Path!.Length, TrafficTarget.Background => 1, _ => 0 };
    }
}
