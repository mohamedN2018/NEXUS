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
