namespace Nexus.Domain;

public enum TransportProtocol : byte { Tcp = 6, Udp = 17 }
public enum AppAccess { Allowed, Blocked, Paused }
public enum PrivacyMode { Standard, PrivateDns, Tunnel, MaximumPrivacy }

/// <summary>One observed network flow. Byte counters are null when ETW is unavailable, never zero-filled.</summary>
public sealed record ConnectionInfo
{
    public required TransportProtocol Protocol { get; init; }
    public required string LocalAddress { get; init; }
    public required int LocalPort { get; init; }
    public required string RemoteAddress { get; init; }
    public required int RemotePort { get; init; }
    public required string State { get; init; }
    public required int ProcessId { get; init; }
    public required string ProcessName { get; init; }
    public string? ExecutablePath { get; init; }
    /// <summary>Domain this process resolved to the remote address. Best effort; null when not observed.</summary>
    public string? Domain { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    public long? BytesSent { get; init; }
    public long? BytesReceived { get; init; }
    /// <summary>Speed in the last second. Only for connections that are open now.</summary>
    public double? DownloadBps { get; init; }
    public double? UploadBps { get; init; }
}

public sealed record AppTraffic
{
    /// <summary>Executable path, or the process name when Windows does not expose a path.</summary>
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? ExecutablePath { get; init; }
    public int ActiveConnections { get; init; }
    public long? BytesSent { get; init; }
    public long? BytesReceived { get; init; }
    public double? UploadBps { get; init; }
    public double? DownloadBps { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    public AppAccess Access { get; init; }
    public DateTimeOffset? PausedUntil { get; init; }
}

public sealed record ThroughputSample(DateTimeOffset At, double DownloadBps, double UploadBps);

public sealed record DnsQueryRecord
{
    public required DateTimeOffset At { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public string? ProcessName { get; init; }
    public required string Status { get; init; }
    public string? Answers { get; init; }
    /// <summary>"windows" when seen through the Windows DNS client, "nexus" when served by the local proxy.</summary>
    public required string Source { get; init; }
    public string? Resolver { get; init; }
    public double? LatencyMs { get; init; }
    public bool FromCache { get; init; }
}

public sealed record LanDevice
{
    public required string IpAddress { get; init; }
    public string? MacAddress { get; init; }
    public string? HostName { get; init; }
    public string? Manufacturer { get; init; }
    public bool IsOnline { get; init; }
    public bool IsGateway { get; init; }
    public bool IsThisPc { get; init; }
    public bool RandomizedMac { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    /// <summary>Traffic between this PC and the device only. Other LAN traffic is not observable from here.</summary>
    public long? BytesSentFromThisPc { get; init; }
    public long? BytesReceivedByThisPc { get; init; }
}

/// <summary>Gateway is only in the history of versions before 2.0.</summary>
public enum NotificationKind { NewApplication, WebsiteDown, WebsiteRecovered, TunnelDown, TunnelUp, DnsFallback, DnsLeak, NetworkRestored, Error, QuotaWarning, QuotaReached, SecurityAlert, Automation, Gateway }

public sealed record Notification(DateTimeOffset At, NotificationKind Kind, string Title, string Detail, string? Subject = null);
