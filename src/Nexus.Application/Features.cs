using Nexus.Domain;

namespace Nexus.Application;

// Requests and results of the feature modules. Everything here crosses the pipe, so it holds no secrets.

public sealed record UsageReportRequest(QuotaPeriod Period, int Offset = 0, int ResetDay = 1, string? App = null);

/// <summary>Internet traffic of one period. Points are hours for a day and local days otherwise.</summary>
public sealed record UsageReport
{
    public required DateTimeOffset From { get; init; }
    public required DateTimeOffset To { get; init; }
    public required long Down { get; init; }
    public required long Up { get; init; }
    public required IReadOnlyList<AppUsage> Apps { get; init; }
    public required IReadOnlyList<UsageBucket> Points { get; init; }
    /// <summary>First hour with stored data. Earlier parts of the period are unknown, not zero.</summary>
    public DateTimeOffset? DataSince { get; init; }
}

public sealed record QuotaExceptionRequest(Guid Id, int Minutes);

public sealed record TrafficPolicyStatus(TrafficPolicy Policy, bool Effective, double DownBps, double UpBps, bool Limiting, bool Boosted);

public sealed record TrafficStatus
{
    public required bool Enabled { get; init; }
    /// <summary>Limits are enforced only while this is true.</summary>
    public required bool EngineRunning { get; init; }
    public string? Error { get; init; }
    public long? LinkDownBps { get; init; }
    public long? LinkUpBps { get; init; }
    /// <summary>Fastest speed seen on this line in the last days; a hint for the line speed, not a measurement of it.</summary>
    public long? PeakDownBps { get; init; }
    public long? PeakUpBps { get; init; }
    public required IReadOnlyList<TrafficPolicyStatus> Policies { get; init; }
    public required IReadOnlyList<string> VpnOnlyApps { get; init; }
    /// <summary>VPN-only programs that cannot connect right now because no tunnel is up.</summary>
    public IReadOnlyList<string> OfflineApps { get; init; } = [];
}

public sealed record EnableRequest(bool Enabled);
public sealed record BoostRequest(Guid Id, int Minutes);
public sealed record LinkSpeedRequest(long? DownBps, long? UpBps);
public sealed record VpnOnlyRequest(string ApplicationPath, bool Enabled);

// ---- Gaming ----------------------------------------------------------------------------------------------------------

public sealed record GameRow(Game Game, GamingProfile? Profile, bool Ignored, bool Running);

public sealed record ActiveGame
{
    public required Game Game { get; init; }
    public required GamingProfile Profile { get; init; }
    public required DateTimeOffset Since { get; init; }
    /// <summary>Address with the most game traffic. Null while none is seen.</summary>
    public string? Server { get; init; }
    public TransportProtocol? Protocol { get; init; }
    public LatencySource Source { get; init; }
    /// <summary>Why there is no figure, or what limits it.</summary>
    public string? Note { get; init; }
    public LatencyStats Latency { get; init; } = LatencyStats.Empty;
    public LatencyStats Router { get; init; } = LatencyStats.Empty;
    public IReadOnlyList<LatencySample> Points { get; init; } = [];
    public IReadOnlyList<LatencySample> RouterPoints { get; init; } = [];
    /// <summary>Other programs are held back right now.</summary>
    public bool BackgroundReduced { get; init; }
    public long? BackgroundDownBps { get; init; }
    public long? BackgroundUpBps { get; init; }
    /// <summary>Why other programs are not held back although the profile wants it.</summary>
    public string? BackgroundNote { get; init; }
}

public sealed record GamingStatus
{
    public required GamingSettings Settings { get; init; }
    public ActiveGame? Active { get; init; }
    public required IReadOnlyList<GameRow> Games { get; init; }
    public LabState Lab { get; init; } = new();
}

public sealed record LabState
{
    public bool Running { get; init; }
    public RouteCase? Case { get; init; }
    public bool UnderLoad { get; init; }
    public LabReport? Last { get; init; }
}

public sealed record LabReport(DateTimeOffset At, string Target, bool IsGameServer, string? VpnName, IReadOnlyList<RouteResult> Results, RouteCase? Best, string Verdict);
/// <summary>LoadBytes is the most that one case may download; zero measures the quiet line only.</summary>
public sealed record LabRequest(string? Target, Guid? ProfileId, long LoadBytes);
public sealed record GameHistoryRequest(int Days = 30);

// ---- Security ----------------------------------------------------------------------------------------------------------

/// <summary>Which public lists are on, and the sites that stay reachable although a list contains them.</summary>
public sealed record BlocklistSettings
{
    public IReadOnlyList<string> Lists { get; init; } = [];
    public IReadOnlyList<string> Allowed { get; init; } = [];
    public string? Validate() => Allowed.Count > 1000 ? "At most 1000 sites can be excepted." : Allowed.Any(a => !DomainPattern.IsValid(a)) ? "Enter a valid domain." : null;
}

public sealed record BlocklistStatus(string Id, string Name, string Homepage, bool On, int Entries, DateTimeOffset? Updated, string? Error, bool Busy);

public sealed record MtuResult(DateTimeOffset At, string Target, string Path, int? Mtu, int? AdapterMtu, bool Silent)
{
    public string Verdict => Mtu is not { } m ? "The test point did not answer, so nothing can be said."
        : Silent ? "Large packets disappear on the way without a message. Some sites may load slowly or not at all. Often a router or VPN with a wrong MTU is the reason."
        : m < 1280 ? "This is unusually small. Some connections may fail."
        : m < 1500 ? "Normal for DSL (PPPoE), mobile networks and tunnels. Windows adapts to it by itself."
        : "Full size. Nothing to do.";
}

public sealed record SecurityStatus
{
    public DateTimeOffset? ScannedAt { get; init; }
    public IReadOnlyList<SecurityCheck> Checks { get; init; } = [];
    public IReadOnlyList<PartyReport> Privacy { get; init; } = [];
    public IReadOnlyList<Listener> Listeners { get; init; } = [];
    public IReadOnlyList<SecurityAlert> Alerts { get; init; } = [];
    public BlocklistSettings Blocklist { get; init; } = new();
    public IReadOnlyList<BlocklistStatus> Lists { get; init; } = [];
    /// <summary>Lists work only while Windows asks NEXUS for names.</summary>
    public bool DnsThroughNexus { get; init; }
    public long ListBlocks { get; init; }
    public MtuResult? Mtu { get; init; }
}

public sealed record AlertRequest(string Id, bool Known);

// ---- Intelligence ------------------------------------------------------------------------------------------------------

/// <summary>A rule that is in force now. Source and Text are fixed texts; Name comes from the user or a program.</summary>
public sealed record AppliedPolicy(string Source, string Name, string? Text, long? DownBps, long? UpBps, int Page);

public sealed record IntelligenceStatus
{
    public required IntelligenceSettings Settings { get; init; }
    public NetworkCondition Condition { get; init; }
    public string Explanation { get; init; } = "";
    /// <summary>Medians of the last half minute.</summary>
    public NetworkSample Now { get; init; }
    public bool LineKnown { get; init; }
    public double? LineDownBps { get; init; }
    public double? LineUpBps { get; init; }
    public IReadOnlyList<Advice> Advice { get; init; } = [];
    public IReadOnlyList<AppliedPolicy> Policies { get; init; } = [];
    public IReadOnlyList<AutomationAction> Actions { get; init; } = [];
}

public sealed record AdviceRequest(string Id);
public sealed record NetworkHistoryRequest(int Hours = 24);

// ---- Control panel -----------------------------------------------------------------------------------------------------

public sealed record EnrollRequest(string Panel, string Code, string Name);
public sealed record LeaveRequest(bool Force);
/// <summary>An empty token removes the stored one.</summary>
public sealed record PanelAdminRequest(string Panel, string? Token);
public enum PanelAction { Approve, Suspend, Revoke }
public sealed record PanelDeviceRequest(Guid Id, PanelAction Action);
public sealed record PanelCodeRequest(int Account, bool Approve);

/// <summary>What the panel said last, and how the contact is. Holds no key and no token.</summary>
public sealed record ControlStatus
{
    public string? Panel { get; init; }
    public ManagedDevice? Device { get; init; }
    /// <summary>The panel does not know this PC any more.</summary>
    public bool Removed { get; init; }
    public Guid? ProfileId { get; init; }
    /// <summary>The tunnel to the gateway is the one in use.</summary>
    public bool Connected { get; init; }
    public DateTimeOffset? LastContact { get; init; }
    public string? Error { get; init; }
    /// <summary>Address of the panel for which an access token of an administrator is stored.</summary>
    public string? AdminPanel { get; init; }
}
