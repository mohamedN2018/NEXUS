using System.Net;
using System.Net.Sockets;
using Nexus.Domain;

namespace Nexus.Application;

/// <summary>
/// Chooses the network path for connections opened by the service itself, so that traffic it forwards never
/// re-enters its own tunnel and its DNS queries follow the selected privacy mode.
/// </summary>
public interface IEgress
{
    /// <summary>Profile id meaning "the physical network, outside any tunnel".</summary>
    static readonly Guid Direct = Guid.Empty;

    /// <summary>Pins a socket to one path. A null profile keeps the default path of the current mode.</summary>
    void Bind(Socket socket, Guid? profileId = null);

    /// <summary>Opens a TCP connection along the default path, through the active proxy when there is one.</summary>
    Task<Stream> OpenAsync(IPAddress address, int port, CancellationToken ct);
}

/// <summary>Opens TCP streams through a configured proxy or tunnel profile.</summary>
public interface IRouteConnector
{
    Task<Stream> ConnectAsync(Guid profileId, string host, int port, CancellationToken ct);
}

public interface ISecretProtector
{
    byte[] Protect(string plain);
    string Unprotect(byte[] cipher);
}

/// <summary>
/// Write-ahead record of system changes. An entry is flushed to disk before the change is made and removed only
/// after it is undone, so any crash can be rolled back by the next start, by "--restore", or by the uninstaller.
/// </summary>
public interface INetworkJournal
{
    void Begin(JournalEntry entry);
    void Complete(string key);
    IReadOnlyList<JournalEntry> Pending();
}

public sealed record JournalEntry(string Key, string Kind, Dictionary<string, string> Data, DateTimeOffset At);

/// <summary>Knows how to undo one kind of <see cref="JournalEntry"/>.</summary>
public interface IRollbackHandler
{
    string Kind { get; }
    void Undo(JournalEntry entry);
}

public interface INotifier
{
    void Publish(NotificationKind kind, string title, string detail, string? subject = null);
    event Action<Notification>? Published;
}

public sealed class Notifier(TimeProvider time) : INotifier
{
    public event Action<Notification>? Published;
    public void Publish(NotificationKind kind, string title, string detail, string? subject = null) =>
        Published?.Invoke(new Notification(time.GetUtcNow(), kind, title, detail, subject));
}

/// <summary>IP to domain associations learned from DNS answers seen on this PC. Bounded and approximate by nature.</summary>
public sealed class DomainMap(int capacity = 8192)
{
    readonly object _gate = new();
    readonly Dictionary<IPAddress, LinkedListNode<(IPAddress Ip, string Domain)>> _map = [];
    readonly LinkedList<(IPAddress Ip, string Domain)> _order = [];

    public void Learn(string domain, IEnumerable<IPAddress> addresses)
    {
        domain = domain.TrimEnd('.').ToLowerInvariant();
        lock (_gate)
            foreach (var raw in addresses)
            {
                var ip = raw.IsIPv4MappedToIPv6 ? raw.MapToIPv4() : raw;
                if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) continue;
                if (_map.Remove(ip, out var old)) _order.Remove(old);
                _map[ip] = _order.AddLast((ip, domain));
                if (_map.Count > capacity) { _map.Remove(_order.First!.Value.Ip); _order.RemoveFirst(); }
            }
    }

    public string? Find(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        lock (_gate) return _map.TryGetValue(ip, out var n) ? n.Value.Domain : null;
    }
}

public sealed record NexusSettings
{
    public PrivacyMode Mode { get; init; } = PrivacyMode.Standard;
    /// <summary>Ordered resolver ids; the first healthy one is used.</summary>
    public IReadOnlyList<string> ResolverOrder { get; init; } = ["cloudflare-doh", "quad9-doh", "google-doh", "cloudflare-dot", "quad9-dot"];
    public IReadOnlyList<CustomResolver> CustomResolvers { get; init; } = [];
    /// <summary>Allows the unencrypted system resolver as a last resort. Never used in Maximum Privacy mode.</summary>
    public bool AllowPlainDnsFallback { get; init; } = true;
    public bool LogDnsQueries { get; init; } = true;
    public bool KeepConnectionHistory { get; init; } = true;
    public int HistoryDays { get; init; } = 14;
    public int MonitorIntervalMs { get; init; } = 1000;
    public bool NotifyNewApps { get; init; } = true;
    public bool NotifySites { get; init; } = true;
    public bool NotifyNewDevices { get; init; }
    /// <summary>Asks GitHub once a day. Off until the user wants it.</summary>
    public bool CheckUpdates { get; init; }
    /// <summary>Installs what was found, at a quiet moment. Without it the user is only told.</summary>
    public bool InstallUpdates { get; init; }
    /// <summary>Off by default because it asks an external server (1.1.1.1) for the public address.</summary>
    public bool ShowPublicIp { get; init; }
    public int SlowSiteMs { get; init; } = 2500;
    public bool AutoFixSites { get; init; }
    public bool AutoRestoreRoutes { get; init; } = true;
    public FirewallPolicy FirewallPolicy { get; init; } = FirewallPolicy.AllowByDefault;
    public IReadOnlyList<string> AllowedApps { get; init; } = [];
    public Guid? ActiveProfileId { get; init; }
    public bool KillSwitch { get; init; }
    public bool KillSwitchAllowLan { get; init; } = true;
    public bool DriverConsent { get; init; }
    public bool RequireElevationForChanges { get; init; }
    /// <summary>Master switch of Traffic Management: runs the packet engine, so that speed limits can be enforced.</summary>
    public bool TrafficControl { get; init; }
    /// <summary>Usable speed of the internet line. Priorities need it; null means unknown.</summary>
    public long? LinkDownBps { get; init; }
    public long? LinkUpBps { get; init; }
    /// <summary>These programs may only connect through an external tunnel.</summary>
    public IReadOnlyList<string> VpnOnlyApps { get; init; } = [];

    public string? Validate()
    {
        if (HistoryDays is < 1 or > 365) return "History must be 1-365 days.";
        if (MonitorIntervalMs is < 500 or > 10000) return "Monitoring interval must be 500-10000 ms.";
        if (SlowSiteMs is < 200 or > 30000) return "Slow-site threshold must be 200-30000 ms.";
        if (ResolverOrder.Count is 0 or > 32) return "Choose at least one DNS provider.";
        if (LinkDownBps is < 1_000_000 or > TrafficPolicy.MaxBps || LinkUpBps is < 250_000 or > TrafficPolicy.MaxBps) return "Enter the real speed of your internet line.";
        foreach (var r in CustomResolvers) if (r.Validate() is { } err) return err;
        if (AllowedApps.Count > 2000) return "At most 2000 programs can be allowed.";
        if (AllowedApps.Concat(VpnOnlyApps).Any(a => !AppPath.IsLocal(a))) return "Application path must be a full path.";
        return null;
    }
}

public enum ResolverKind { DnsOverHttps, DnsOverTls, Plain }

public sealed record CustomResolver(string Id, string Name, ResolverKind Kind, string Host, string BootstrapIp, string Path = "/dns-query")
{
    public string? Validate() =>
        !IPAddress.TryParse(BootstrapIp, out _) ? "Custom DNS needs a valid server IP address."
        : Kind != ResolverKind.Plain && Uri.CheckHostName(Host) != UriHostNameType.Dns ? "Custom DNS needs a valid host name."
        : string.IsNullOrWhiteSpace(Id) || Id.Length > 64 || Name.Length is 0 or > 64 || !Path.StartsWith('/') ? "Custom DNS entry is not valid." : null;
}

public sealed record ResolverStatus(string Id, string Name, ResolverKind Kind, string Endpoint, bool Enabled, bool? Healthy, double? LatencyMs, long Successes, long Failures, string? LastError, bool Current);

public sealed record DnsStatus
{
    public bool ProxyRunning { get; init; }
    /// <summary>True when Windows itself is pointed at the local proxy.</summary>
    public bool SystemUsesProxy { get; init; }
    public string? CurrentResolver { get; init; }
    public bool? Encrypted { get; init; }
    public IReadOnlyList<string> SystemServers { get; init; } = [];
    public long Queries { get; init; }
    public long CacheHits { get; init; }
    public long Blocked { get; init; }
    public double? AverageLatencyMs { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<ResolverStatus> Resolvers { get; init; } = [];
}

public sealed record DnsAnswerInfo(string Resolver, bool Encrypted, DnsOutcome Outcome, IReadOnlyList<string> Addresses, double Ms, string? Error);

public sealed record LeakReport
{
    public required DateTimeOffset At { get; init; }
    /// <summary>Null when the test could not run, which is not the same as "no leak".</summary>
    public bool? DnsLeak { get; init; }
    public bool? RouteLeak { get; init; }
    public required IReadOnlyList<string> Findings { get; init; }
}

public interface IDnsService
{
    DnsStatus Status { get; }
    Task<IReadOnlyList<DnsAnswerInfo>> CompareAsync(string host, CancellationToken ct);
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct);
    Task CheckHealthAsync(CancellationToken ct);
    Task<LeakReport> TestLeaksAsync(CancellationToken ct);
    void FlushCache();
    void SetOverrides(IReadOnlyDictionary<string, string> domainToResolver);
    void SetBlockedDomains(IReadOnlyList<string> patterns);
    bool IsBlocked(string host);
    event Action<DnsQueryRecord>? QueryServed;
}

public sealed record FirewallStatus(bool Active, int ActiveRules, int ActiveFilters, long BlockedConnections, bool KillSwitchEngaged, string? Error)
{
    /// <summary>Time since the oldest change that Windows accepted but does not act on yet. Null when everything is in force.</summary>
    public double? WaitingMs { get; init; }
    public double? LastDelayMs { get; init; }
    public bool LateRecently { get; init; }
}

public sealed record KillSwitchPlan(IReadOnlyList<ulong> AllowedInterfaceLuids, IReadOnlyList<string> AllowedApps, IReadOnlyList<IPEndPoint> AllowedEndpoints, bool AllowLan);

public interface IFirewallEngine
{
    FirewallStatus Status { get; }
    void Apply(IReadOnlyList<FirewallRule> rules, FirewallPolicy policy, IReadOnlyList<string> allowedApps);
    void EngageKillSwitch(KillSwitchPlan plan);
    void ReleaseKillSwitch();
    /// <summary>Blocks plain DNS (port 53) from every process except the given one.</summary>
    void SetDnsLeakGuard(string? allowedApp);
    /// <summary>Stops IPv6 from bypassing an IPv4-only tunnel.</summary>
    void SetIpv6Block(bool enabled);
    /// <summary>Stops internet IPv6 for the listed programs, or for all when null, whose traffic would otherwise pass beside the IPv4-only packet engine.</summary>
    void SetIpv6BlockFor(IReadOnlyList<string>? apps);
    /// <summary>Blocks internet traffic of the listed programs, or of every program when the list is null. An empty list ends it.</summary>
    void SetQuotaBlock(IReadOnlyList<string>? apps);
    /// <summary>Limits programs to the given tunnel interfaces. Without an interface they are offline.</summary>
    void SetVpnOnly(IReadOnlyList<VpnOnlyRule> rules);
    event Action<BlockedConnection>? Blocked;
}

public sealed record VpnOnlyRule(string ApplicationPath, IReadOnlyList<ulong> InterfaceLuids);
public sealed record BlockedConnection(DateTimeOffset At, string? Application, string RemoteAddress, int RemotePort, string Protocol, string Reason);

public interface IRepository
{
    NexusSettings LoadSettings();
    void SaveSettings(NexusSettings s);
    IReadOnlyList<T> LoadAll<T>(string kind);
    void Upsert<T>(string kind, string id, T value);
    void Delete(string kind, string id);
    void SaveSecret(string id, byte[] cipher);
    byte[]? LoadSecret(string id);
    void DeleteSecret(string id);

    void AddConnections(IReadOnlyList<ConnectionInfo> closed);
    IReadOnlyList<ConnectionInfo> QueryConnections(HistoryQuery q);
    /// <summary>Closed connections added up by program and destination.</summary>
    IReadOnlyList<Talk> QueryTalks(string? app, string? path, DateTimeOffset since);
    void AddDnsQueries(IReadOnlyList<DnsQueryRecord> items);
    IReadOnlyList<DnsQueryRecord> QueryDns(HistoryQuery q);
    void AddBlocked(IReadOnlyList<BlockedConnection> items);
    IReadOnlyList<BlockedConnection> QueryBlocked(HistoryQuery q);
    void AddSiteCheck(SiteCheck c);
    IReadOnlyList<SiteCheck> QuerySiteChecks(string host, int limit);
    void AddNotification(Notification n);
    IReadOnlyList<Notification> QueryNotifications(int limit);
    void AddAudit(string action, string detail);
    IReadOnlyList<AuditEntry> QueryAudit(int limit);
    void AddUsage(DateTimeOffset hour, long down, long up);
    IReadOnlyList<UsageBucket> QueryUsage(DateTimeOffset since);
    /// <summary>Internet traffic of each program in one hour. LAN traffic is not included.</summary>
    void AddAppUsage(DateTimeOffset hour, IReadOnlyList<AppUsage> items);
    IReadOnlyList<AppUsage> QueryAppUsage(DateTimeOffset since, DateTimeOffset until);
    IReadOnlyList<UsageBucket> QueryAppUsageByHour(DateTimeOffset since, DateTimeOffset until, string? app);
    DateTimeOffset? FirstAppUsage();
    /// <summary>Time series of any module, such as game sessions or automatic actions.</summary>
    void AddRecord<T>(string kind, DateTimeOffset at, T value);
    IReadOnlyList<T> QueryRecords<T>(string kind, DateTimeOffset since, int limit);
    void Trim(int days);
}

public sealed record UsageBucket(DateTimeOffset Hour, long Down, long Up);
/// <summary>App is the program file, or a name when Windows does not tell the file.</summary>
public sealed record AppUsage(string App, long Down, long Up);
public sealed record AuditEntry(DateTimeOffset At, string Action, string Detail);
public sealed record HistoryQuery(string? Search = null, DateTimeOffset? Since = null, int Limit = 500);
public sealed record KnownApp(string Key, string Name, DateTimeOffset FirstSeen);

public sealed record DashboardSnapshot
{
    public required DateTimeOffset At { get; init; }
    public bool? InternetUp { get; init; }
    public string? PublicIp { get; init; }
    public required TunnelStatus Tunnel { get; init; }
    public PrivacyMode Mode { get; init; }
    public required DnsStatus Dns { get; init; }
    public required FirewallStatus Firewall { get; init; }
    public double DownloadBps { get; init; }
    public double UploadBps { get; init; }
    public long TotalDownloaded { get; init; }
    public long TotalUploaded { get; init; }
    public int ActiveConnections { get; init; }
    public int ActiveApplications { get; init; }
    public double? RetransmitPercent { get; init; }
    public int SitesUp { get; init; }
    public int SitesTotal { get; init; }
    public int? HealthScore { get; init; }
    public required Capabilities Capabilities { get; init; }
    public IReadOnlyList<FeatureStatus> Features { get; init; } = [];
    public NetworkCondition Condition { get; init; }
    /// <summary>Programs that wait for a yes or no.</summary>
    public IReadOnlyList<ConnectionQuestion> Questions { get; init; } = [];
    public InternetLock? Lock { get; init; }
    public SituationNow? Situation { get; init; }
    public PrivacyLevel Privacy { get; init; }
    /// <summary>The list of dangerous addresses is in force.</summary>
    public bool DangerousBlocked { get; init; }
    public FirewallPolicy Policy { get; init; }
    /// <summary>A newer NEXUS that can be downloaded. Null: none, or not asked.</summary>
    public string? NewVersion { get; init; }
    public UpdateProgress? Update { get; init; }
    /// <summary>Speed of each network adapter that is in use. Empty from a service that does not know it yet.</summary>
    public IReadOnlyList<AdapterSpeed> Adapters { get; init; } = [];
    /// <summary>Internet traffic of this PC since midnight. Null: not counted.</summary>
    public long? TodayDown { get; init; }
    public long? TodayUp { get; init; }
    /// <summary>The program with the most traffic at the moment.</summary>
    public TopProgram? TopProgram { get; init; }
}

/// <summary>Main: Windows uses this adapter for the internet.</summary>
public sealed record AdapterSpeed(string Name, double DownBps, double UpBps, bool Main = false);
public sealed record TopProgram(string Name, double DownBps, double UpBps);

/// <summary>Ready: works when used. Active: doing something now. NeedsSetup: waits for the user. Attention: works, but the user should look.</summary>
public enum FeatureState { Ready, Active, Off, NeedsSetup, Attention, Error }
/// <summary>Real state of one section of the interface, decided by the service.</summary>
public sealed record FeatureStatus(string Id, FeatureState State, string? Reason = null);

/// <summary>What the service can really do right now. The UI shows missing capabilities instead of empty numbers.</summary>
public sealed record Capabilities(bool PerAppTraffic, bool Firewall, bool Tunnel, bool SystemDns, string? Reason);

/// <summary>Error whose message is safe and useful to show to the user.</summary>
public sealed class NexusException(string message, Exception? inner = null) : Exception(message, inner);
