namespace Nexus.Domain;

/// <summary>Manual: measures only. Recommended: proposes, and the user decides. Automatic: also applies the few safe, temporary actions by itself.</summary>
public enum AutomationLevel { Manual, Recommended, Automatic }

public sealed record IntelligenceSettings
{
    public AutomationLevel Level { get; init; } = AutomationLevel.Recommended;
    /// <summary>Off by default, because it contacts a server. Without it, only connections that exist anyway are measured. The automatic level always uses it.</summary>
    public bool Ping { get; init; }
}

/// <summary>Local: between this PC and the router. Outside: behind the router, but not caused by this PC.</summary>
public enum NetworkCondition { Unknown, Good, Busy, Congested, LocalProblem, OutsideProblem, Offline }

/// <summary>One look at the network. Null fields could not be measured. Delay is the waiting time that comes on top of the way itself.</summary>
public readonly record struct NetworkSample(DateTimeOffset At, double? DelayMs, double? RttMs, double? RouterMs, double? DnsMs, double DownBps, double UpBps);

/// <summary>Five minutes of samples, kept for the history.</summary>
public sealed record NetworkPeriod(DateTimeOffset At, double? DelayMs, double? RttMs, double? RouterMs, double? DnsMs, double DownBps, double UpBps, NetworkCondition Condition);

public static class NetworkJudge
{
    /// <summary>A queue of this length is felt in calls, games and browsing.</summary>
    public const double HighDelayMs = 60;
    public const double SlowRouterMs = 25;
    public const double HeavyUse = 0.6;
    /// <summary>One bad moment is no condition.</summary>
    public const int Needed = 3;

    public static double? Median(IEnumerable<double?> values)
    {
        var v = values.OfType<double>().Order().ToList();
        return v.Count == 0 ? null : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    public static bool Heavy(double down, double up, double? lineDown, double? lineUp) => down > lineDown * HeavyUse || up > lineUp * HeavyUse;

    /// <param name="lineDown">Speed of the line, or the fastest speed seen on it. Null when nothing is known.</param>
    public static NetworkCondition Judge(IReadOnlyList<NetworkSample> samples, bool? internet, double? lineDown, double? lineUp)
    {
        if (internet == false) return NetworkCondition.Offline;
        if (samples.Count < Needed) return NetworkCondition.Unknown;
        var last = samples.Skip(samples.Count - Needed).ToList();
        double? delay = Median(last.Select(s => s.DelayMs)), router = Median(last.Select(s => s.RouterMs));
        bool heavy = Heavy(last.Average(s => s.DownBps), last.Average(s => s.UpBps), lineDown, lineUp);
        // A single value among empty samples is no proof either.
        bool high = delay >= HighDelayMs && last.Count(s => s.DelayMs >= HighDelayMs) >= 2;
        if (router >= SlowRouterMs && !heavy) return NetworkCondition.LocalProblem;
        if (delay is null) return NetworkCondition.Unknown; // An answer of the router says nothing about the line behind it.
        if (high) return heavy ? NetworkCondition.Congested : NetworkCondition.OutsideProblem;
        return heavy ? NetworkCondition.Busy : NetworkCondition.Good;
    }
}

public sealed record AppLoad(string Path, string Name, double DownBps, double UpBps, bool UserRule);
public sealed record DnsProviderState(string Id, string Name, double? LatencyMs, bool? Healthy);

/// <summary>Everything the rules look at. What is not known is null, and then the rule that needs it stays silent.</summary>
public sealed record AdvisorInput
{
    public required DateTimeOffset Now { get; init; }
    public NetworkCondition Condition { get; init; }
    public double? DelayMs { get; init; }
    public double? RouterMs { get; init; }
    public double? LineDownBps { get; init; }
    public double? LineUpBps { get; init; }
    public bool LineKnown { get; init; }
    /// <summary>What this PC uses now.</summary>
    public double DownBps { get; init; }
    public double UpBps { get; init; }
    public AppLoad? Busiest { get; init; }
    public bool TrafficOn { get; init; }
    public bool Enforcing { get; init; }
    public bool GameRunning { get; init; }
    /// <summary>Periods of five minutes in the last 24 hours in which the line was congested.</summary>
    public int CongestedPeriods { get; init; }
    public bool DnsOn { get; init; }
    /// <summary>In the order of the user.</summary>
    public IReadOnlyList<DnsProviderState> Dns { get; init; } = [];
    public IReadOnlyList<QuotaStatus> Quotas { get; init; } = [];
    public bool VpnWanted { get; init; }
    public bool VpnUp { get; init; }
    public bool KillSwitch { get; init; }
    public bool LargePacketsLost { get; init; }
    public RouteCase? BestRoute { get; init; }
    /// <summary>Things that were tried and did not help, or that the user does not want.</summary>
    public IReadOnlySet<string> Silenced { get; init; } = new HashSet<string>();
}

/// <summary>
/// A recommendation with its reason and expected effect. Appliable means NEXUS can do it and undo it by itself. Automatic
/// means it may also happen without a question at that level; everything else always waits for the user.
/// </summary>
public sealed record Advice(string Id, string Title, string Reason, string Expected, PageId? Page = null, bool Appliable = false, bool Automatic = false)
{
    public string? Subject { get; init; }
    public long? DownBps { get; init; }
    public long? UpBps { get; init; }
}

/// <summary>Fixed rules without any learning model, so that every result can be explained.</summary>
public static class Advisor
{
    public const string Hold = "hold:", DnsFirst = "dns:";
    public static readonly TimeSpan HoldFor = TimeSpan.FromMinutes(30);
    const double HoldShare = 0.6;
    const long MinHoldBps = 1_000_000;
    static string N(double v) => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    static string Day(DateTimeOffset t) => t.LocalDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static IReadOnlyList<Advice> Run(AdvisorInput x)
    {
        var list = new List<Advice>();
        void Add(Advice a) { if (!x.Silenced.Contains(a.Id)) list.Add(a); }

        // A game has its own profile, and a rule of the user is a decision that stays.
        if (x is { Condition: NetworkCondition.Congested, GameRunning: false, Busiest: { UserRule: false } app, DelayMs: { } delay })
        {
            bool down = app.DownBps > x.LineDownBps * NetworkJudge.HeavyUse * 0.7, up = app.UpBps > x.LineUpBps * NetworkJudge.HeavyUse * 0.7;
            if ((down || up) && x.Enforcing)
                Add(new(Hold + app.Path.ToLowerInvariant(), $"Hold {app.Name} back for 30 minutes", $"{app.Name} fills the line, and everything else waits {N(delay)} ms longer than normal.", "Pages, calls and games react faster. The download takes longer. NEXUS undoes it if it does not help.", PageId.Traffic, true, true)
                {
                    Subject = app.Path, DownBps = down ? Math.Max(MinHoldBps, (long)(Math.Min(app.DownBps, x.LineDownBps!.Value) * HoldShare)) : null, UpBps = up ? Math.Max(MinHoldBps / 4, (long)(Math.Min(app.UpBps, x.LineUpBps!.Value) * HoldShare)) : null,
                });
        }
        if (!x.TrafficOn && (x.CongestedPeriods >= 3 || x.Condition == NetworkCondition.Congested))
            Add(new("traffic-on", "Turn on Traffic Management", "Downloads on this PC filled the line, and everything else had to wait.", "Important programs go first. Turning it on cuts open connections once, so choose the moment yourself.", PageId.Traffic));
        else if (x is { TrafficOn: true, LineKnown: false })
            Add(new("line-speed", "Enter the speed of your line", "Without it, priorities and gaming profiles cannot work.", "NEXUS can then keep a small reserve free, so that no queue builds up in the router.", PageId.Traffic));

        // With the right figure Traffic Management keeps the queue away, so a queue means that the line is slower than entered.
        else if (x is { Enforcing: true, Condition: NetworkCondition.Congested })
        {
            var (used, line) = x.DownBps > x.LineDownBps * NetworkJudge.HeavyUse ? (x.DownBps, x.LineDownBps!.Value) : (x.UpBps, x.LineUpBps ?? 0);
            if (used < line * 0.9) Add(new("line-high", "Enter a lower line speed", $"The line is full at {N(used / 1e6)} Mbit/s, but {N(line / 1e6)} Mbit/s is entered.", "With the right figure, Traffic Management keeps the queue away by itself.", PageId.Traffic));
        }

        if (x.Condition == NetworkCondition.LocalProblem && x.RouterMs is { } router)
            Add(new("local", "Improve the connection to your router", $"Your router needs {N(router)} ms to answer. Normal is under 5 ms.", "A cable, the 5 GHz band or a shorter distance usually helps. No setting in NEXUS can do this."));
        if (x is { Condition: NetworkCondition.OutsideProblem, DelayMs: { } wait })
            Add(new("outside", "The delay does not come from this PC", $"Connections wait {N(wait)} ms longer than normal, although this PC uses little of the line.", "Check for downloads on other devices. If there are none, ask your provider.", PageId.Lan));

        if (x.DnsOn && x.Dns.Count > 1 && x.Dns[0] is { LatencyMs: { } now, Healthy: true } first && x.Dns.Skip(1).Where(d => d is { Healthy: true, LatencyMs: not null }).MinBy(d => d.LatencyMs) is { } fast && now - fast.LatencyMs >= 15 && fast.LatencyMs <= now * 0.6)
            Add(new(DnsFirst + fast.Id, $"Use {fast.Name} as the first DNS provider", $"{fast.Name} answers in {N(fast.LatencyMs!.Value)} ms, {first.Name} in {N(now)} ms.", "New sites open a little faster. This provider then sees which names you look up, so NEXUS never changes it without asking.", PageId.Dns, true) { Subject = fast.Id });

        if (x is { VpnWanted: true, VpnUp: false })
            Add(new("vpn-down", "The tunnel is not connected", x.KillSwitch ? "NEXUS keeps trying. The kill switch blocks the internet until the tunnel is back." : "NEXUS keeps trying. Until then traffic leaves without the tunnel.", x.KillSwitch ? "Check the server and its address, or choose another profile." : "Turn on the kill switch if nothing may leave without the tunnel.", PageId.Vpn));
        if (x.LargePacketsLost)
            Add(new("mtu", "Lower the packet size", "The last test showed that large packets disappear on the way.", "Sites that hang will load. Set a smaller MTU in your router or in the WireGuard profile.", PageId.Exposure));
        if (x is { VpnUp: false, BestRoute: RouteCase.Vpn or RouteCase.VpnQos })
            Add(new("route-vpn", "Your VPN was the better route in the last test", "Route Lab measured less delay through the VPN than on the direct way.", "Test again before you rely on it, because routes change during the day.", PageId.RouteLab));
        foreach (var q in x.Quotas)
            if (QuotaForecast.UsedUpAt(q, x.Now) is { } end)
                Add(new("quota:" + q.Policy.Id, $"The allowance {q.Policy.Name} will not last", $"At the present rate it is used up on {Day(end)}, before the period ends.", "See which programs use the most, and limit them or raise the allowance.", PageId.Usage));
        return list;
    }
}

public static class QuotaForecast
{
    /// <summary>When the allowance ends at the present rate. Null when it lasts, is used up already, or too little time has passed to tell.</summary>
    public static DateTimeOffset? UsedUpAt(QuotaStatus q, DateTimeOffset now)
    {
        var whole = q.PeriodEnd - q.PeriodStart;
        var gone = now - q.PeriodStart;
        if (q.Reached || !q.Policy.Enabled || q.Used <= 0 || gone < whole * 0.2) return null;
        var end = q.PeriodStart + gone * ((double)q.Policy.LimitBytes / q.Used);
        return end < q.PeriodEnd - whole * 0.05 ? end : null;
    }
}

/// <summary>Measuring: applied, result still open. NoGain: undone, because it did not help. Undone: taken back by the user.</summary>
public enum ActionState { Measuring, Active, Ended, NoGain, Undone }

/// <summary>One change made by NEXUS, with everything needed to explain it and to take it back.</summary>
public sealed record AutomationAction
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Rule { get; init; }
    public required DateTimeOffset At { get; init; }
    /// <summary>False when the user pressed the button.</summary>
    public required bool Automatic { get; init; }
    public required string Title { get; init; }
    public required string Reason { get; init; }
    public required string Expected { get; init; }
    public string? Subject { get; init; }
    public ActionState State { get; init; }
    public DateTimeOffset? EndsAt { get; init; }
    public double? BeforeMs { get; init; }
    public double? AfterMs { get; init; }
    public string? Result { get; init; }
    public long? DownBps { get; init; }
    public long? UpBps { get; init; }
    public IReadOnlyList<string>? OrderBefore { get; init; }
    public IReadOnlyList<string>? OrderAfter { get; init; }
    public bool Open => State is ActionState.Measuring or ActionState.Active;
}

public static class ActionJudge
{
    /// <summary>True: clearly better. False: no real gain. Null: cannot be told.</summary>
    public static bool? Helped(double? before, double? after) => before is { } b && after is { } a ? b - a >= Math.Max(5, b * 0.2) : null;
}
