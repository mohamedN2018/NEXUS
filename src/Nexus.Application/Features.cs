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

/// <summary>Both days are included.</summary>
public sealed record UsageDaysRequest(DateOnly From, DateOnly To);

/// <summary>Traffic per local day, of NEXUS and of an imported history.</summary>
public sealed record UsageDaysReport
{
    public required IReadOnlyList<UsageDay> Days { get; init; }
    public DateOnly? FirstDay { get; init; }
    /// <summary>Days that were taken from the file of another program.</summary>
    public int Imported { get; init; }
}

public sealed record UsageImportRequest(IReadOnlyList<UsageDay> Days);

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
    public PrivacyLevel Level { get; init; }
    /// <summary>The lists let everything through until then.</summary>
    public DateTimeOffset? PausedUntil { get; init; }
}

public sealed record AlertRequest(string Id, bool Known);
/// <summary>Zero minutes: go on now.</summary>
public sealed record PauseRequest(double Minutes);
public sealed record LevelRequest(PrivacyLevel Level);

// ---- Who talks to whom ---------------------------------------------------------------------------------------------------

/// <summary>Null path: all programs.</summary>
public sealed record TalkRequest(string? Path, int Hours = 24);
/// <summary>One destination of one program within the chosen time.</summary>
public sealed record Talk(string Application, string? Path, string Address, string? Domain, int Port, long Connections, long Sent, long Received, DateTimeOffset Last);

// ---- Intelligence ------------------------------------------------------------------------------------------------------

/// <summary>A rule that is in force now. Source and Text are fixed texts; Name comes from the user or a program.</summary>
public sealed record AppliedPolicy(string Source, string Name, string? Text, long? DownBps, long? UpBps, PageId Page);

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

// ---- Ask before the first connection, and the internet lock --------------------------------------------------------------

/// <summary>A program wants to connect for the first time. Its first attempt was blocked; it connects by itself again after a yes.</summary>
public sealed record ConnectionQuestion
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    /// <summary>From a signature that Windows checked. Null: there is none, or it is not valid.</summary>
    public string? Publisher { get; init; }
    public required string Address { get; init; }
    public string? Domain { get; init; }
    public required int Port { get; init; }
    public required string Protocol { get; init; }
    public required DateTimeOffset At { get; init; }
    /// <summary>The file was allowed before and is another one now.</summary>
    public bool Changed { get; init; }
    public int Attempts { get; init; } = 1;
}

/// <summary>Run: until the program ends.</summary>
public enum AnswerFor { Always, Hour, Run }
public sealed record AnswerRequest(string Path, bool Allow, AnswerFor For);
public sealed record PolicyRequest(FirewallPolicy Policy);
public sealed record AllowRequest(string Path, bool Allowed);

/// <summary>Until is null while the lock stays on until somebody ends it.</summary>
public sealed record InternetLock(DateTimeOffset Since, DateTimeOffset? Until);
/// <summary>Null minutes: until it is ended.</summary>
public sealed record LockRequest(bool On, double? Minutes = null);

// ---- Countries and dangerous addresses -----------------------------------------------------------------------------------

/// <summary>Countries that one program, or every program when it is null, must not reach. The country is an estimate from the data that ships with NEXUS.</summary>
public sealed record CountryRule(Guid Id, string? ApplicationPath, IReadOnlyList<string> Countries, bool Enabled = true);

public sealed record AddressSettings
{
    public const int MaxCountries = 60;
    public IReadOnlyList<CountryRule> Rules { get; init; } = [];
    /// <summary>The public list of networks that belong to criminals (Spamhaus DROP).</summary>
    public bool Dangerous { get; init; }
    /// <summary>Addresses that stay reachable.</summary>
    public IReadOnlyList<string> Allowed { get; init; } = [];

    public string? Validate() =>
        Rules.Count > 50 ? "At most 50 rules are supported."
        : Rules.Any(r => r.Countries.Count == 0 || r.Countries.Any(c => c.Length != 2 || !c.All(char.IsAsciiLetterUpper))) ? "Choose at least one country."
        : Rules.Any(r => r.ApplicationPath is not null && !AppPath.IsLocal(r.ApplicationPath)) ? "Application path must be a full path."
        : Rules.Where(r => r.Enabled).SelectMany(r => r.Countries).Distinct().Count() > MaxCountries ? "At most 60 countries can be blocked at the same time."
        : Allowed.Count > 500 || Allowed.Any(a => !Cidr.TryParse(a, out _)) ? "IP address or range is not valid." : null;
}

public sealed record AddressStatus
{
    public required AddressSettings Settings { get; init; }
    /// <summary>Ranges that Windows checks now. Zero while nothing is blocked.</summary>
    public int Ranges { get; init; }
    public int ListEntries { get; init; }
    public DateTimeOffset? ListUpdated { get; init; }
    public string? Error { get; init; }
    public long Blocked { get; init; }
}

public sealed record UpdateStatus(string Current, string? New);
public enum UpdateStage { Downloading, Checking, Installing, Failed }
/// <summary>An update on its way. At "Installing" the windows close themselves, and the service opens them again afterwards.</summary>
public sealed record UpdateProgress(UpdateStage Stage, string Version, int Percent, string? Error = null);

// ---- Modes for situations ------------------------------------------------------------------------------------------------

public sealed record SituationSettings
{
    public IReadOnlyList<Situation> Modes { get; init; } = Situation.Standard;
    /// <summary>Modes start by themselves. Off until the user wants it.</summary>
    public bool Automatic { get; init; }
    /// <summary>Chosen by the user. Stays until it is taken back.</summary>
    public Guid? Manual { get; init; }
    public string? Validate() => Modes.Count > 30 ? "At most 30 modes are supported." : Modes.Select(m => m.Id).Distinct().Count() != Modes.Count ? "The request is missing its data." : Modes.Select(m => m.Validate()).FirstOrDefault(e => e is not null);
}

public sealed record SituationNow(Guid Id, string Name, SituationKind Kind, SituationReason Reason, bool Quiet, string? Error);
public sealed record SituationStatus
{
    public required SituationSettings Settings { get; init; }
    public SituationNow? Now { get; init; }
    /// <summary>Networks that this PC is connected to, by the names that Windows shows.</summary>
    public IReadOnlyList<NetworkName> Networks { get; init; } = [];
}
public sealed record NetworkName(string Name, NetworkKind Kind);
/// <summary>Null: back to automatic, or to nothing when automatic is off.</summary>
public sealed record SituationRequest(Guid? Id);

// ---- Copy of the settings ------------------------------------------------------------------------------------------------

/// <summary>The content of a settings file. Apply false only checks it and says what is in it.</summary>
public sealed record ImportRequest(string Text, bool Apply);
public sealed record ImportPart(string Name, int Count);
public sealed record ImportReport(string Version, DateTimeOffset At, IReadOnlyList<ImportPart> Parts, IReadOnlyList<string> Failed);
