using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Connectivity;
using Nexus.Engine.Dns;
using Nexus.Engine.Firewall;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;
using Nexus.Infrastructure;

namespace Nexus.Service;

/// <summary>Coordinates the engines: turns stored settings into system state and collects their data.</summary>
public sealed class NexusCore(
    IRepository repo, ProfileStore profiles, MonitoringEngine monitor, LanScanner lan, DnsService dns, FirewallEngine firewall, TunnelManager tunnel,
    SiteMonitor sites, ConnectionFixer fixer, NetworkRestorer restorer, INetworkJournal journal, INotifier notifier, DomainMap domains, AppPaths paths,
    ServiceIdentity identity, TimeProvider time, ILogger<NexusCore> log) : IRecoveryActions
{
    readonly SemaphoreSlim _mode = new(1);
    readonly List<DnsQueryRecord> _dnsLog = [];
    readonly List<BlockedConnection> _blockedLog = [];
    NexusSettings _settings = new();
    List<FirewallRule> _rules = [];
    List<RoutingRule> _routing = [];
    List<SiteOverride> _overrides = [];
    List<LanDevice> _devices = [];
    DateTimeOffset _lateTold;
    readonly object _deviceGate = new();
    PrivacyMode _effective = PrivacyMode.Standard;
    bool _pendingMode, _firewallOk;
    string? _pendingReason;
    string? _publicIp;
    bool? _internet;
    long _savedDown, _savedUp;
    volatile int _watchers;

    public NexusSettings Settings => _settings;
    public IReadOnlyList<FirewallRule> Rules => _rules;
    public IReadOnlyList<RoutingRule> RoutingRules => _routing;
    public IReadOnlyList<SiteOverride> Overrides => _overrides;
    public IReadOnlyList<LanDevice> Devices => _devices;
    public IReadOnlyList<TunnelProfile> Profiles => profiles.All;
    public MonitoringEngine Monitor => monitor;
    public DnsService DnsEngine => dns;
    public SiteMonitor Sites => sites;
    public IRepository Repository => repo;
    public event Action<DashboardSnapshot>? SnapshotReady;
    /// <summary>Feature modules. Set once before the start, because they need this coordinator themselves.</summary>
    public IReadOnlyList<IServiceModule> Modules { get; set; } = [];
    /// <summary>Why the wanted mode is not active yet, for example because there is no network.</summary>
    public string? PendingReason => _pendingMode ? _pendingReason : null;
    public bool FirewallAvailable => _firewallOk;
    /// <summary>Name of the game that runs now. Starting or stopping a tunnel would cut its connection.</summary>
    public Func<string?>? RunningGame { get; set; }
    public Func<NetworkCondition>? Condition { get; set; }
    public bool? InternetUp => _internet;
    /// <summary>Lines are said to be busy from 70% of their speed. Null when the speed is not known.</summary>
    public bool? LineBusy => _settings is { LinkDownBps: null, LinkUpBps: null } ? null : monitor.DownloadBps > _settings.LinkDownBps * 0.7 || monitor.UploadBps > _settings.LinkUpBps * 0.7;

    public void AddWatcher() => Interlocked.Increment(ref _watchers);
    public void RemoveWatcher() => Interlocked.Decrement(ref _watchers);

    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes when settings and engines are loaded; commands wait for it.</summary>
    public Task Ready => _ready.Task;

    public async Task StartAsync(CancellationToken ct)
    {
        notifier.Published += repo.AddNotification;
        // Anything still in the journal means that the last run did not end cleanly.
        var (undone, failed) = restorer.RestoreAll();
        if (undone + failed > 0)
        {
            log.LogWarning("Recovered from an unclean stop: {Undone} restored, {Failed} failed", undone, failed);
            notifier.Publish(NotificationKind.NetworkRestored, "Network settings restored", "NEXUS stopped unexpectedly last time. Your original settings were restored.");
        }
        foreach (var id in (string[])["control-device", "control-admin"]) repo.DeleteSecret(id); // The gateway of old test versions is gone, so its keys go too. Its profile stays as an ordinary one.
        repo.Delete("control", "current");
        _settings = repo.LoadSettings();
        _rules = [.. repo.LoadAll<FirewallRule>("rule")];
        _routing = [.. repo.LoadAll<RoutingRule>("routing")];
        _overrides = [.. repo.LoadAll<SiteOverride>("override")];
        _devices = [.. repo.LoadAll<LanDevice>("device").Select(d => d with { IsOnline = false })];

        dns.QueryServed += q => { if (_settings.LogDnsQueries) lock (_dnsLog) if (_dnsLog.Count < 20_000) _dnsLog.Add(q); };
        firewall.Late += _ =>
        {
            var now = time.GetUtcNow();
            if (now - _lateTold < TimeSpan.FromMinutes(30)) return;
            _lateTold = now;
            notifier.Publish(NotificationKind.Error, "A firewall change is not in force yet", "Windows accepted it but does not act on it yet. Another security program can cause this.");
        };
        firewall.Blocked += b => { lock (_blockedLog) if (_blockedLog.Count < 20_000) _blockedLog.Add(b); };
        dns.PlainDnsFlows = () => monitor.PlainDnsFlows(Environment.ProcessId);
        tunnel.Hooks = new TunnelHooks { FindProcess = FindProcess, FindDomain = domains.Find, ResolveDns = async (q, c) => (await dns.HandleAsync(q, c)).Answer };
        tunnel.Changed += OnTunnelChanged;
        sites.WentDown += c => { if (_settings.AutoFixSites) _ = Task.Run(() => AutoFixAsync(c.Host, ct), ct); };
        sites.RouteName = h => _overrides.FirstOrDefault(o => o.Host == h)?.RouteName ?? tunnel.Status.ProfileName ?? "Direct";

        monitor.AccessLookup = AccessOf;
        ApplyLightSettings();
        monitor.Start(repo.LoadAll<KnownApp>("app"));
        _firewallOk = firewall.Start();
        if (_firewallOk) ApplyFilters(_rules, _settings);
        ApplyDomainRules();
        ConfigureDns(_settings);
        ApplyOverrides();
        sites.Load();
        NetworkChange.NetworkAddressChanged += (_, _) => _internet = null;
        monitor.Tick();
        // One feature with damaged data must not take the firewall and the tunnel down with it.
        foreach (var m in Modules)
            try { await m.StartAsync(ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Module {Module} did not start", m.GetType().Name); }
        NotifyModules();
        _ready.TrySetResult();

        _pendingMode = _settings.Mode != PrivacyMode.Standard || _settings.TrafficControl || _routing.Count > 0 || _overrides.Any(o => o.ProfileId is not null);
        if (_pendingMode) await TryPendingModeAsync(ct);
    }

    string? FindProcess(TransportProtocol p, IPEndPoint local)
    {
        var addr = FlowKey.FromAddress(local.Address);
        var rows = p == TransportProtocol.Tcp ? IpHelper.TcpSockets() : IpHelper.UdpSockets();
        // UDP sockets are usually bound to the wildcard address.
        var row = rows.FirstOrDefault(r => r.Key.LocalPort == local.Port && (r.Key.Local == addr || (p == TransportProtocol.Udp && FlowKey.ToAddress(r.Key.Local) is var a && (a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)))));
        return row.Key.Pid == 0 ? null : ProcessResolver.Now(row.Key.Pid).Path; // Windows reuses process numbers, so a remembered name could be that of another program.
    }

    void ApplyLightSettings()
    {
        monitor.NotifyNewApps = _settings.NotifyNewApps;
        sites.Notify = _settings.NotifySites;
        sites.SlowMs = _settings.SlowSiteMs;
    }

    string _ruleFiles = "";
    /// <summary>Windows can only filter a program whose file is there, so filters are renewed when a drive or program comes back.</summary>
    string RuleFiles() => string.Concat(_rules.Select(r => r.ApplicationPath).Concat(_settings.AllowedApps).OfType<string>().Select(p => File.Exists(p) ? '1' : '0'));
    void ApplyFilters(IReadOnlyList<FirewallRule> rules, NexusSettings s) { firewall.Apply(rules, s.FirewallPolicy, [.. s.AllowedApps.Union(_forNow, StringComparer.OrdinalIgnoreCase)]); _ruleFiles = RuleFiles(); }

    /// <summary>Programs that may connect until they end. Kept in memory only.</summary>
    volatile IReadOnlyList<string> _forNow = [];
    public void AllowForNow(IReadOnlyList<string> apps) { _forNow = apps; if (_firewallOk) ApplyFilters(_rules, _settings); }

    public Task SetPolicyAsync(FirewallPolicy policy, IReadOnlyList<string> allow, CancellationToken ct) => ChangeAllowedAsync(s => s with { FirewallPolicy = policy, AllowedApps = [.. s.AllowedApps.Union(allow, StringComparer.OrdinalIgnoreCase)] }, "Firewall policy", policy.ToString(), ct);
    public Task SetAllowedAsync(string path, bool allowed, CancellationToken ct) => ChangeAllowedAsync(s => s with { AllowedApps = [.. s.AllowedApps.Where(a => !a.Equals(path, StringComparison.OrdinalIgnoreCase)), .. allowed ? (string[])[path] : []] }, "Allowed programs", $"{(allowed ? "Added" : "Removed")}: {path}", ct);
    /// <summary>The list of allowed programs changes without touching DNS or a tunnel.</summary>
    Task ChangeAllowedAsync(Func<NexusSettings, NexusSettings> change, string what, string detail, CancellationToken ct) => ChangeAsync(() =>
    {
        var next = change(_settings);
        if (next.Validate() is { } err) throw new NexusException(err);
        if (!_firewallOk) throw new NexusException(firewall.Status.Error ?? "The firewall is not available.");
        ApplyFilters(_rules, next);
        SaveSettings(next);
        repo.AddAudit(what, detail);
        return Task.CompletedTask;
    }, ct);
    /// <summary>What a program needs a yes for.</summary>
    public Func<IReadOnlyList<ConnectionQuestion>>? Questions { get; set; }
    public Func<InternetLock?>? Lock { get; set; }
    public Func<SituationNow?>? Situation { get; set; }
    public Func<PrivacyLevel>? Privacy { get; set; }
    public Func<bool>? DangerousBlocked { get; set; }
    public Func<string?>? NewVersion { get; set; }
    public Func<UpdateProgress?>? Update { get; set; }
    public Func<(long Down, long Up)?>? Today { get; set; }
    /// <summary>A tunnel or a speed limit is on, so connections would be cut when this service ends.</summary>
    public bool CarriesTraffic => tunnel.IsActive;
    /// <summary>The user wants everything back that NEXUS changed.</summary>
    public event Action? Restoring;
    public void PushSnapshot() { if (_watchers > 0) SnapshotReady?.Invoke(Snapshot()); }

    void ApplyDomainRules() => dns.SetBlockedDomains(_rules.Where(r => r.Domain is not null && r.Action == RuleAction.Block && r.IsEffective(time.GetUtcNow())).Select(r => r.Domain!).ToList());
    void ApplyOverrides() => dns.SetOverrides(_overrides.Where(o => o.ResolverId is not null).ToDictionary(o => o.Host, o => o.ResolverId!));

    // ---- Main loop -------------------------------------------------------------------------------------------------

    public async Task RunAsync(CancellationToken ct)
    {
        var started = time.GetUtcNow();
        DateTimeOffset flush = started, slow = started, health = started, trim = started, overrides = started.AddMinutes(30);
        while (!ct.IsCancellationRequested)
        {
            int interval = _watchers > 0 || RunningGame?.Invoke() is not null ? _settings.MonitorIntervalMs : Math.Max(5000, _settings.MonitorIntervalMs);
            try
            {
                await Task.Delay(interval, ct);
                var now = time.GetUtcNow();
                monitor.Tick();
                // The first minutes list what is already installed; alerts start afterwards.
                if (monitor.Learning && (now - started > TimeSpan.FromMinutes(3) || repo.LoadAll<KnownApp>("app").Count > 20)) monitor.Learning = false;
                foreach (var m in Modules)
                    try { await m.TickAsync(now, ct); }
                    catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Module {Module} failed", m.GetType().Name); }
                if (now >= flush) { Flush(now); flush = now.AddSeconds(10); }
                if (now >= slow)
                {
                    slow = now.AddSeconds(15);
                    _internet = IsInternetConnected();
                    ApplyDomainRules();
                    if (_firewallOk && RuleFiles() != _ruleFiles) ApplyFilters(_rules, _settings);
                    if (_pendingMode) await TryPendingModeAsync(ct);
                    if (_internet == true) Background(sites.RunDueAsync(ct), "website checks");
                }
                if (now >= health && _effective != PrivacyMode.Standard) { health = now.AddMinutes(5); Background(dns.CheckHealthAsync(ct), "DNS health"); }
                if (now >= trim) { repo.Trim(_settings.HistoryDays); trim = now.AddHours(6); }
                if (now >= overrides) { overrides = now.AddMinutes(30); if (_settings.AutoRestoreRoutes) Background(RestoreRoutesAsync(ct), "route restore"); }
                if (_watchers > 0) SnapshotReady?.Invoke(Snapshot());
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e) { log.LogError(e, "Monitoring cycle failed"); await Task.Delay(1000, CancellationToken.None); }
        }
    }

    void Background(Task t, string what) => t.ContinueWith(x => log.LogError(x.Exception, "Background task failed: {What}", what), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    void Flush(DateTimeOffset now)
    {
        var (closed, windowsDns, apps) = monitor.Drain();
        if (_settings.KeepConnectionHistory) repo.AddConnections(closed);
        List<DnsQueryRecord> q; List<BlockedConnection> b;
        lock (_dnsLog) { q = [.. _dnsLog]; _dnsLog.Clear(); }
        lock (_blockedLog) { b = [.. _blockedLog]; _blockedLog.Clear(); }
        if (_settings.LogDnsQueries) repo.AddDnsQueries([.. q, .. windowsDns]);
        repo.AddBlocked(b);
        foreach (var a in apps) repo.Upsert("app", a.Key, a);
        long down = monitor.TotalDownloaded, up = monitor.TotalUploaded;
        if (down > _savedDown || up > _savedUp) repo.AddUsage(new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset), down - _savedDown, up - _savedUp);
        (_savedDown, _savedUp) = (down, up);
    }

    /// <summary>Reads Windows' own connectivity verdict, so that NEXUS does not have to contact any server for it.</summary>
    static bool? IsInternetConnected()
    {
        try
        {
            dynamic nlm = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!)!;
            return (bool)nlm.IsConnectedToInternet;
        }
        catch (Exception) { return null; }
    }

    uint? _mainAdapter;
    DateTimeOffset _mainNext;
    /// <summary>The adapter that Windows uses for the internet, looked up every 15 seconds.</summary>
    IReadOnlyList<AdapterSpeed> Adapters()
    {
        var all = monitor.Adapters;
        var now = time.GetUtcNow();
        if (now >= _mainNext) { _mainNext = now.AddSeconds(15); _mainAdapter = TunnelManager.InternetAdapter([.. all.Select(a => a.Index)]); }
        return [.. all.Select(a => new AdapterSpeed(a.Name, a.DownBps, a.UpBps, a.Index == _mainAdapter))];
    }

    public DashboardSnapshot Snapshot()
    {
        var today = Today?.Invoke();
        var (connections, applications) = monitor.Active();
        var known = sites.Sites.Where(s => s.Last is { Status: not SiteStatus.Unknown }).ToList();
        int up = known.Count(s => s.Last!.Status != SiteStatus.Down);
        var d = dns.Status;
        return new DashboardSnapshot
        {
            At = time.GetUtcNow(), InternetUp = _internet ??= IsInternetConnected(), PublicIp = _publicIp, Tunnel = tunnel.Status, Mode = _effective, Dns = d, Firewall = firewall.Status,
            DownloadBps = monitor.DownloadBps, UploadBps = monitor.UploadBps, TotalDownloaded = monitor.TotalDownloaded, TotalUploaded = monitor.TotalUploaded,
            ActiveConnections = connections, ActiveApplications = applications, RetransmitPercent = monitor.RetransmitPercent, SitesUp = up, SitesTotal = known.Count,
            HealthScore = HealthScore.ForNetwork(_internet, d.AverageLatencyMs, monitor.RetransmitPercent, known.Count == 0 ? null : up * 100.0 / known.Count),
            Capabilities = new Capabilities(monitor.HasEtw, _firewallOk, _firewallOk, identity.Elevated, monitor.EtwError), Features = Features(), Condition = Condition?.Invoke() ?? NetworkCondition.Unknown,
            Questions = Questions?.Invoke() ?? [], Lock = Lock?.Invoke(), Situation = Situation?.Invoke(), Privacy = Privacy?.Invoke() ?? PrivacyLevel.Off, DangerousBlocked = DangerousBlocked?.Invoke() == true, Policy = _settings.FirewallPolicy, NewVersion = NewVersion?.Invoke(), Update = Update?.Invoke(),
            Adapters = Adapters(), TodayDown = today?.Down, TodayUp = today?.Up, TopProgram = monitor.Busiest() is { } b ? new TopProgram(b.Name, b.Down, b.Up) : null,
        };
    }

    List<FeatureStatus> Features()
    {
        const string noFilter = "The filtering platform is not available.";
        var t = tunnel.Status;
        bool external = _settings.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy;
        List<FeatureStatus> all =
        [
            monitor.HasEtw ? new("monitor", FeatureState.Active) : new("monitor", FeatureState.Error, monitor.EtwError),
            external && t.State != TunnelState.Up ? new("privacy", FeatureState.Error, PendingReason ?? t.Error)
                : _settings.Mode == PrivacyMode.Standard ? new("privacy", FeatureState.Off) : new("privacy", FeatureState.Active),
            !_firewallOk ? new("apps", FeatureState.Error, noFilter) : firewall.Status.LateRecently ? new("apps", FeatureState.Attention, "Windows applies firewall changes late.") : new("apps", FeatureState.Active),
            new("devices", FeatureState.Ready), new("tools", FeatureState.Ready), new("history", _settings.KeepConnectionHistory ? FeatureState.Active : FeatureState.Off),
        ];
        foreach (var m in Modules) all.AddRange(m.Features());
        return all;
    }

    // ---- Privacy modes ---------------------------------------------------------------------------------------------

    TunnelPlan? DesiredPlan(NexusSettings s)
    {
        bool external = s.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy;
        if (external && (s.ActiveProfileId is null || profiles.Find(s.ActiveProfileId.Value) is null))
            throw new NexusException("This mode needs a real tunnel. Add a WireGuard or proxy profile under Local VPN and select it first.");
        var rules = _routing.Concat(_overrides.Where(o => o.ProfileId is not null).Select(o => new RoutingRule { Match = RouteMatch.Domain, Pattern = o.Host, Target = RouteTarget.Profile, ProfileId = o.ProfileId })).ToList();
        if (!external && rules.Count == 0 && !s.TrafficControl) return null;
        return new TunnelPlan { Shape = s.TrafficControl, AnswerDns = external || rules.Count > 0, ProfileId = external ? s.ActiveProfileId : null, Rules = rules, KillSwitch = external && (s.KillSwitch || s.Mode == PrivacyMode.MaximumPrivacy), AllowLan = s.KillSwitchAllowLan };
    }

    /// <summary>Moves the system to the state described by the settings, or back to the previous state when any step fails.</summary>
    async Task ApplyModeAsync(NexusSettings next, CancellationToken ct, bool resume = false)
    {
        await _mode.WaitAsync(ct);
        try
        {
            var plan = DesiredPlan(next);
            if (plan is not null && !next.DriverConsent) throw new NexusException("Tunnels need a signed network driver. Approve driver installation under Local VPN first.");
            if ((plan is not null || next.Mode != PrivacyMode.Standard) && !identity.Elevated) throw new NexusException("This needs the installed NEXUS service. It is running without administrator rights.");
            // Protection that was already wanted before, for example after a restart, does not wait for the game.
            if (!resume && CutsGame(next)) throw new NexusException(GameRuns);
            if (!_pendingMode && next.Mode == _effective && (plan is null ? !tunnel.IsActive : plan.SameAs(tunnel.Plan)))
            {
                // Nothing to build up. A DNS provider that does not answer right now is no reason to take a working tunnel down.
                var last = _dnsApplied;
                ConfigureDns(next);
                if (dns.Status.SystemUsesProxy && !SameDns(last, next) && !await AnswersAsync(ct))
                {
                    // Either the new providers do not work, or the whole line is down. Only the old ones can tell.
                    ConfigureDns(last);
                    if (await AnswersAsync(ct)) throw new NexusException(DnsRefused);
                    ConfigureDns(next);
                }
                return;
            }
            try
            {
                if (plan is null) { if (tunnel.IsActive) await tunnel.StopAsync(); }
                else if (!plan.SameAs(tunnel.Plan)) await tunnel.StartAsync(plan, ct);

                ConfigureDns(next);
                // Domain routing relies on NEXUS seeing DNS answers, so smart routing uses the proxy as well.
                if (next.Mode == PrivacyMode.Standard && plan is not { AnswerDns: true }) StopDns();
                else { dns.Start(); await dns.EnableSystemAsync(ct); }
                firewall.SetDnsLeakGuard(next.Mode == PrivacyMode.MaximumPrivacy ? identity.ExePath : null);
                _effective = next.Mode;
            }
            catch
            {
                await ResetNetworkAsync();
                _pendingMode = _settings.Mode != PrivacyMode.Standard || DesiredPlanSafe(); // What the user wants is tried again on the next cycle.
                throw;
            }
        }
        finally { _mode.Release(); }
    }

    const string DnsRefused = "The new DNS providers do not answer, so the old ones stay in use.";
    NexusSettings _dnsApplied = new();
    void ConfigureDns(NexusSettings s) { dns.Configure(s); dns.ResetConnections(); _dnsApplied = s; }
    async Task<bool> AnswersAsync(CancellationToken ct) => (await dns.ResolveAsync("example.com", ct)).Count > 0;
    static bool SameDns(NexusSettings a, NexusSettings b) => a.ResolverOrder.SequenceEqual(b.ResolverOrder) && a.CustomResolvers.SequenceEqual(b.CustomResolvers) && a.AllowPlainDnsFallback == b.AllowPlainDnsFallback;

    /// <summary>True when a game runs, and this state could only be reached by cutting its connection.</summary>
    bool CutsGame(NexusSettings s) => RunningGame?.Invoke() is not null && (DesiredPlan(s) is { } p ? !p.SameAs(tunnel.Plan) : tunnel.IsActive);

    /// <summary>One change at a time, each based on the result of the one before.</summary>
    readonly SemaphoreSlim _change = new(1, 1);
    async Task<T> ChangeAsync<T>(Func<Task<T>> body, CancellationToken ct)
    {
        await _change.WaitAsync(ct);
        try { return await body(); }
        finally { _change.Release(); }
    }
    Task ChangeAsync(Func<Task> body, CancellationToken ct) => ChangeAsync(async () => { await body(); return true; }, ct);

    public const string GameRuns = "A game is running, and this change would cut its connection. Close the game first. If this is not a game, say so under Gaming Accelerator.";

    void StopDns()
    {
        restorer.RestoreAll();
        dns.SystemRestored();
        dns.Stop();
    }

    /// <summary>Returns Windows to its own network configuration. Used on failure, on stop and by "Restore network".</summary>
    async Task ResetNetworkAsync()
    {
        try { if (tunnel.IsActive) await tunnel.StopAsync(); } catch (Exception e) { log.LogError(e, "Tunnel stop failed"); }
        try { firewall.SetDnsLeakGuard(null); } catch (NexusException e) { log.LogError(e, "DNS guard removal failed"); }
        StopDns();
        _effective = PrivacyMode.Standard;
    }

    async Task TryPendingModeAsync(CancellationToken ct)
    {
        if (!await _change.WaitAsync(0, ct)) return; // A change is under way and decides itself. Otherwise the next cycle tries again.
        try { await ApplyModeAsync(_settings, ct, resume: true); _pendingMode = false; _pendingReason = null; log.LogInformation("Privacy mode {Mode} is active", _settings.Mode); }
        catch (NexusException e) { _pendingReason = e.Message; log.LogWarning("Privacy mode {Mode} not active yet: {Reason}", _settings.Mode, e.Message); }
        finally { _change.Release(); }
    }

    public Task SetModeAsync(PrivacyMode mode, CancellationToken ct) => ChangeAsync(async () =>
    {
        var next = _settings with { Mode = mode };
        await ApplyModeAsync(next, ct); // After a failure the old mode comes back on the next cycle.
        _pendingMode = false;
        SaveSettings(_settings with { Mode = mode });
        repo.AddAudit("Privacy mode", mode.ToString());
    }, ct);

    bool DesiredPlanSafe() { try { return DesiredPlan(_settings) is not null; } catch (NexusException) { return false; } }

    public Task RestoreNetworkAsync() => ChangeAsync(async () =>
    {
        await _mode.WaitAsync();
        try { await ResetNetworkAsync(); firewall.ReleaseKillSwitch(); }
        finally { _mode.Release(); }
        _pendingMode = false;
        var next = _settings with { Mode = PrivacyMode.Standard, TrafficControl = false, VpnOnlyApps = [], FirewallPolicy = FirewallPolicy.AllowByDefault };
        if (_firewallOk) ApplyFilters(_rules, next);
        SaveSettings(next);
        Restoring?.Invoke();
        NotifyModules();
        foreach (var o in _overrides.ToList()) repo.Delete("override", o.Host);
        foreach (var r in _routing.ToList()) repo.Delete("routing", r.Id.ToString());
        (_overrides, _routing) = ([], []);
        ApplyOverrides();
        repo.AddAudit("Restore network", "Original network configuration restored");
    }, CancellationToken.None);

    void SaveSettings(NexusSettings s) { _settings = s; repo.SaveSettings(s); ApplyLightSettings(); }

    public Task UpdateSettingsAsync(Func<NexusSettings, NexusSettings> change, CancellationToken ct) => ChangeAsync(async () =>
    {
        var s = change(_settings);
        if (s.Validate() is { } err) throw new NexusException(err);
        // The mode has its own command, because it can fail and must be verified.
        s = s with { Mode = _settings.Mode };
        var old = _settings;
        bool affects = _effective != PrivacyMode.Standard || tunnel.IsActive || s.TrafficControl, waiting = _pendingMode;
        // Refused before anything is saved, or a switch would show a protection that is not there.
        if (affects && !waiting && CutsGame(s)) throw new NexusException(GameRuns);
        if (_firewallOk) ApplyFilters(_rules, s);
        else if (s.FirewallPolicy != old.FirewallPolicy) throw new NexusException(firewall.Status.Error ?? "The firewall is not available.");
        SaveSettings(s);
        repo.AddAudit("Settings", "Settings changed");
        if (affects)
        {
            try { await ApplyModeAsync(s, ct); }
            catch (NexusException e) when (e.Message == DnsRefused) { SaveSettings(s with { ResolverOrder = old.ResolverOrder, CustomResolvers = old.CustomResolvers, AllowPlainDnsFallback = old.AllowPlainDnsFallback }); throw; }
            catch (NexusException e) when (waiting && s.TrafficControl == old.TrafficControl) { _pendingReason = e.Message; } // Already waiting, for example for a network.
            catch (Exception) when (s.TrafficControl && !old.TrafficControl)
            {
                // The switch goes back, so that it never shows "on" while nothing is enforced.
                SaveSettings(s with { TrafficControl = false });
                if (_pendingMode) _pendingMode = s.Mode != PrivacyMode.Standard || _routing.Count > 0;
                throw;
            }
        }
        else ConfigureDns(s);
        NotifyModules();
        if (!s.ShowPublicIp) _publicIp = null; else if (!old.ShowPublicIp) _ = RefreshPublicIpAsync();
    }, ct);

    void NotifyModules() { foreach (var m in Modules) try { m.OnTunnelChanged(); } catch (Exception e) { log.LogError(e, "Module {Module} failed", m.GetType().Name); } }

    void OnTunnelChanged()
    {
        monitor.SetCarriers(tunnel.EngineRunning ? Environment.ProcessId : null, tunnel.CarrierEndpoints);
        NotifyModules();
        dns.ResetConnections();
        if (_settings.ShowPublicIp || tunnel.Status.Nature is TunnelNature.ExternalProxy or TunnelNature.ExternalWireGuard) _ = RefreshPublicIpAsync();
        else _publicIp = null;
    }

    public async Task<string?> RefreshPublicIpAsync()
    {
        try
        {
            await Task.Delay(500);
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };
            var text = await http.GetStringAsync("https://1.1.1.1/cdn-cgi/trace");
            var ip = text.Split('\n').FirstOrDefault(l => l.StartsWith("ip=", StringComparison.Ordinal))?[3..].Trim();
            return _publicIp = IPAddress.TryParse(ip, out _) ? ip : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return _publicIp = null; }
    }

    public async Task<LeakReport> TestLeaksAsync(CancellationToken ct)
    {
        var d = await dns.TestLeaksAsync(ct);
        var (leak, findings) = tunnel.CheckRoutes();
        if (d.DnsLeak == true && _effective != PrivacyMode.Standard) notifier.Publish(NotificationKind.DnsLeak, "DNS leak found", d.Findings[0]);
        return d with { RouteLeak = leak, Findings = [.. d.Findings, .. findings] };
    }

    // ---- Tunnel ----------------------------------------------------------------------------------------------------

    public TunnelProfile ImportWireGuard(ImportWireGuardRequest r) { var p = profiles.ImportWireGuard(r.Name, r.Config); repo.AddAudit("Profile", $"Imported {p.Name}"); return p; }
    public TunnelProfile SaveProxy(SaveProxyRequest r) { var p = profiles.SaveProxy(r); repo.AddAudit("Profile", $"Saved {p.Name}"); return p; }

    public Task DeleteProfileAsync(Guid id, CancellationToken ct) => ChangeAsync(() =>
    {
        Remove(id);
        return Task.CompletedTask;
    }, ct);

    void Remove(Guid id)
    {
        if (tunnel.Uses(id)) throw new NexusException("This profile is in use. Disconnect it first.");
        profiles.Delete(id);
        if (_settings.ActiveProfileId == id) SaveSettings(_settings with { ActiveProfileId = null });
        repo.AddAudit("Profile", "Deleted a profile");
    }

    public async Task<double> TestProfileAsync(Guid id, CancellationToken ct)
    {
        if (profiles.Find(id)?.Kind == ProfileKind.WireGuard && !_settings.DriverConsent) throw new NexusException("Testing WireGuard needs the signed driver. Approve driver installation first.");
        try { double ms = await tunnel.TestProfileAsync(id, ct); profiles.SetHealth(id, true, ms, time.GetUtcNow()); return ms; }
        catch (Exception e) when (e is not OperationCanceledException) { profiles.SetHealth(id, false, null, time.GetUtcNow()); throw e is NexusException ? e : new NexusException(e.Message, e); }
    }

    public Task SaveRoutingRuleAsync(RoutingRule r, CancellationToken ct) => ChangeAsync(async () =>
    {
        if (r.Validate() is { } err) throw new NexusException(err);
        if (r.ProfileId is { } id && profiles.Find(id) is null) throw new NexusException("The selected profile no longer exists.");
        var before = _routing;
        _routing = [.. before.Where(x => x.Id != r.Id && !(x.Match == r.Match && x.Pattern.Equals(r.Pattern, StringComparison.OrdinalIgnoreCase))), r];
        try { await ApplyModeAsync(_settings, ct); }
        catch { _routing = before; if (_pendingMode) _pendingMode = _settings.Mode != PrivacyMode.Standard || _settings.TrafficControl || before.Count > 0; throw; }
        foreach (var x in before.Except(_routing)) repo.Delete("routing", x.Id.ToString());
        repo.Upsert("routing", r.Id.ToString(), r);
        repo.AddAudit("Routing rule", $"{r.Pattern} → {r.Target}");
    }, ct);

    public Task DeleteRoutingRuleAsync(Guid id, CancellationToken ct) => ChangeAsync(async () =>
    {
        var before = _routing;
        _routing = [.. before.Where(r => r.Id != id)];
        if (CutsGame(_settings)) { _routing = before; throw new NexusException(GameRuns); }
        repo.Delete("routing", id.ToString());
        await ApplyModeAsync(_settings, ct);
    }, ct);

    // ---- Firewall --------------------------------------------------------------------------------------------------

    static Guid AccessRuleId(string path) => new(MD5.HashData(Encoding.UTF8.GetBytes("access:" + path.ToLowerInvariant())));

    (AppAccess, DateTimeOffset?) AccessOf(string path)
    {
        var id = AccessRuleId(path);
        var r = _rules.FirstOrDefault(x => x.Id == id);
        bool open = _settings.FirewallPolicy == FirewallPolicy.AllowByDefault || AppPath.InFolder(Environment.SystemDirectory, path) || _forNow.Concat(_settings.AllowedApps).Contains(path, StringComparer.OrdinalIgnoreCase) || path.Equals(identity.ExePath, StringComparison.OrdinalIgnoreCase)
            || _rules.Any(x => x.Action == RuleAction.Allow && path.Equals(x.ApplicationPath, StringComparison.OrdinalIgnoreCase) && x.IsEffective(time.GetUtcNow()));
        return r is null || !r.IsEffective(time.GetUtcNow()) ? (open ? AppAccess.Allowed : AppAccess.Blocked, null) : r.ExpiresAt is { } e ? (AppAccess.Paused, e) : (AppAccess.Blocked, null);
    }

    static Guid AllowRuleId(string path) => new(MD5.HashData(Encoding.UTF8.GetBytes("allow:" + path.ToLowerInvariant())));
    public void AllowForAnHour(string path) => SaveRule(new FirewallRule { Id = AllowRuleId(path), Name = $"Allowed for an hour: {Path.GetFileNameWithoutExtension(path)}", Action = RuleAction.Allow, ApplicationPath = path, ExpiresAt = time.GetUtcNow().AddHours(1), CreatedAt = time.GetUtcNow() });

    public async Task SetAccessAsync(SetAccessRequest r, CancellationToken ct)
    {
        SetAccess(r);
        // Where only chosen programs may connect, "allowed" means that it is one of them.
        if (r.Access == AppAccess.Allowed && _settings.FirewallPolicy != FirewallPolicy.AllowByDefault) await SetAllowedAsync(r.ApplicationPath, true, ct);
    }

    void SetAccess(SetAccessRequest r)
    {
        var path = r.ApplicationPath;
        if (!AppPath.IsLocal(path) || !File.Exists(path)) throw new NexusException("The application file was not found.");
        if (path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) throw new NexusException("NEXUS cannot block itself.");
        if (r.Access == AppAccess.Allowed) { DeleteRule(AccessRuleId(path)); return; }
        SaveRule(new FirewallRule
        {
            Id = AccessRuleId(path), Name = $"{(r.Access == AppAccess.Paused ? "Paused" : "Blocked")}: {Path.GetFileNameWithoutExtension(path)}", ApplicationPath = path, Direction = RuleDirection.Both,
            ExpiresAt = r.Access == AppAccess.Paused ? time.GetUtcNow().AddMinutes(Math.Clamp(r.PauseMinutes ?? 15, 1, 10080)) : null, CreatedAt = time.GetUtcNow(),
        });
    }

    public void SaveRule(FirewallRule r)
    {
        if (r.Validate() is { } err) throw new NexusException(err);
        if (_rules.Count >= 1000) throw new NexusException("At most 1000 rules are supported.");
        BackupWindowsFirewall();
        ApplyRules([.. _rules.Where(x => x.Id != r.Id), r]);
        repo.Upsert("rule", r.Id.ToString(), r);
        repo.AddAudit("Firewall rule", $"{r.Action}: {r.Name}{(r.ExpiresAt is { } e ? $" until {e.LocalDateTime:g}" : "")}");
    }

    public void DeleteRule(Guid id)
    {
        if (_rules.FirstOrDefault(r => r.Id == id) is not { } r) return;
        ApplyRules([.. _rules.Where(x => x.Id != id)]);
        repo.Delete("rule", id.ToString());
        repo.AddAudit("Firewall rule", $"Removed: {r.Name}");
    }

    void ApplyRules(List<FirewallRule> next)
    {
        if (!_firewallOk && next.Any(r => r.Domain is null)) throw new NexusException(firewall.Status.Error ?? "The firewall is not available.");
        if (_firewallOk) ApplyFilters(next, _settings);
        _rules = next;
        ApplyDomainRules();
        dns.FlushCache();
    }

    /// <summary>NEXUS never edits Windows Firewall rules, but one export is kept as a safety net before its first rule.</summary>
    void BackupWindowsFirewall()
    {
        var file = Path.Combine(paths.Backups, "windows-firewall-before-nexus.wfw");
        if (File.Exists(file) || !identity.Elevated) return;
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), $"advfirewall export \"{file}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
        p!.StandardOutput.ReadToEnd();
        p.WaitForExit(15_000);
    }

    // ---- Websites --------------------------------------------------------------------------------------------------

    public Task<FixReport> FixAsync(FixRequest r, CancellationToken ct)
    {
        if (!DomainPattern.TryNormalizeHost(r.Host, out var host)) throw new NexusException("Enter a valid website address, for example example.com.");
        repo.AddAudit("Fix Connection", host);
        return fixer.FixAsync(host, r.AllowDnsChange, r.AllowRouteChange, _settings.SlowSiteMs, this, ct);
    }

    async Task AutoFixAsync(string host, CancellationToken ct)
    {
        try
        {
            // Automatic repair stays inside what the user already turned on.
            var r = await FixAsync(new FixRequest(host, PrivateDnsActive, _settings.DriverConsent && profiles.All.Count > 0), ct);
            if (r.Changed) notifier.Publish(NotificationKind.WebsiteRecovered, $"{host} was fixed automatically", r.Summary, host);
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning("Automatic fix of {Host} failed: {Reason}", host, e.Message); }
    }

    /// <summary>Puts sites back on the normal route once that works again.</summary>
    async Task RestoreRoutesAsync(CancellationToken ct)
    {
        if (RunningGame?.Invoke() is not null) return;
        foreach (var o in _overrides.Where(o => o.ProfileId is not null && time.GetUtcNow() - o.CreatedAt > TimeSpan.FromMinutes(30)).ToList())
        {
            var r = await Prober!.ProbeViaAsync(o.Host, IEgress.Direct, ct);
            if (SiteDiagnosis.Classify(r.Evidence).Cause != FailureCause.None) continue;
            await RevertAsync(o.Host, ct);
            notifier.Publish(NotificationKind.WebsiteRecovered, $"{o.Host} works directly again", "The temporary route was removed.", o.Host);
        }
    }
    public ISiteProber? Prober { get; set; }

    public bool PrivateDnsActive => dns.Status.SystemUsesProxy && dns.Endpoint is not null;
    public Task EnablePrivateDnsAsync(CancellationToken ct) => SetModeAsync(PrivacyMode.PrivateDns, ct);
    public void FlushDns() => dns.FlushCache();

    void PutOverride(SiteOverride o) { _overrides = [.. _overrides.Where(x => x.Host != o.Host), o]; repo.Upsert("override", o.Host, o); ApplyOverrides(); }

    public Task UseResolverAsync(string host, string resolverId, string reason, CancellationToken ct)
    {
        PutOverride(new SiteOverride { Host = host, ResolverId = resolverId, RouteName = $"DNS: {resolverId}", CreatedAt = time.GetUtcNow(), Reason = reason });
        repo.AddAudit("Website DNS", $"{host} → {resolverId}");
        return Task.CompletedTask;
    }

    public Task RouteAsync(string host, TunnelProfile profile, string reason, CancellationToken ct) => ChangeAsync(async () =>
    {
        var before = _overrides;
        PutOverride(new SiteOverride { Host = host, ProfileId = profile.Id, RouteName = profile.Name, CreatedAt = time.GetUtcNow(), Reason = reason });
        try { await ApplyModeAsync(_settings, ct); }
        catch { _overrides = before; repo.Delete("override", host); ApplyOverrides(); if (_pendingMode) _pendingMode = _settings.Mode != PrivacyMode.Standard || _settings.TrafficControl; throw; }
        repo.AddAudit("Website route", $"{host} → {profile.Name}");
    }, ct);

    public Task RevertAsync(string host, CancellationToken ct) => ChangeAsync(async () =>
    {
        if (_overrides.FirstOrDefault(o => o.Host == host) is not { } o) return;
        var before = _overrides;
        _overrides = [.. before.Where(x => x.Host != host)];
        if (o.ProfileId is not null && CutsGame(_settings)) { _overrides = before; throw new NexusException(GameRuns); }
        repo.Delete("override", host);
        ApplyOverrides();
        if (o.ProfileId is not null) await ApplyModeAsync(_settings, ct);
        repo.AddAudit("Website route", $"{host} → original connection");
    }, ct);

    // ---- LAN -------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<LanDevice>> ScanAsync(string? subnet, CancellationToken ct)
    {
        var found = await lan.ScanAsync(subnet, ct);
        Cidr.TryParse(subnet ?? LanScanner.Subnets().FirstOrDefault()?.Cidr ?? "", out var range);
        lock (_deviceGate)
        {
            var byKey = _devices.ToDictionary(d => d.Key, d => range.Contains(IPAddress.Parse(d.IpAddress)) ? d with { IsOnline = false } : d); // The other network was not asked.
            foreach (var f in found)
            {
                var key = f.MacAddress ?? f.IpAddress;
                var t = monitor.TrafficWith(IPAddress.Parse(f.IpAddress));
                byKey[key] = f with { FirstSeen = byKey.TryGetValue(key, out var old) ? old.FirstSeen : f.FirstSeen, HostName = f.HostName ?? old?.HostName, OwnName = old?.OwnName, Kind = old?.Kind ?? default, Watched = old?.Watched == true, BytesSentFromThisPc = t?.Sent, BytesReceivedByThisPc = t?.Received };
            }
            _devices = [.. byKey.Values.OrderByDescending(d => d.IsOnline).ThenBy(d => FlowKey.FromAddress(IPAddress.Parse(d.IpAddress)))];
            foreach (var (k, d) in byKey) repo.Upsert("device", k, d);
            return _devices;
        }
    }

    /// <summary>What the user says about a device.</summary>
    public void EditDevice(EditDeviceRequest r)
    {
        var name = r.Name?.Trim();
        if (name?.Length > 60) throw new NexusException("The name is too long.");
        if (!Enum.IsDefined(r.Kind)) throw new NexusException("The request is missing its data.");
        Change(r.Key, d => d with { OwnName = string.IsNullOrEmpty(name) ? null : name, Kind = r.Kind, Watched = r.Watched && !d.IsThisPc });
    }

    /// <summary>A watched device answered, or has not for a while. Its address can be another one than before.</summary>
    public void DeviceIs(string key, bool online, string? address, DateTimeOffset now) => Change(key, d => d with { IsOnline = online, IpAddress = address ?? d.IpAddress, LastSeen = online ? now : d.LastSeen });

    void Change(string key, Func<LanDevice, LanDevice> change)
    {
        lock (_deviceGate)
        {
            int i = _devices.FindIndex(d => d.Key == key);
            if (i < 0) throw new NexusException("This device is not in the list any more.");
            _devices = [.. _devices]; // Readers hold the old list.
            _devices[i] = change(_devices[i]);
            repo.Upsert("device", key, _devices[i]);
        }
    }

    /// <summary>Devices that this PC talked to. Returns the ones that were never seen before.</summary>
    public IReadOnlyList<LanDevice> See(IReadOnlyList<LanDevice> seen)
    {
        var fresh = new List<LanDevice>();
        lock (_deviceGate)
        {
            var byKey = _devices.ToDictionary(d => d.MacAddress ?? d.IpAddress);
            foreach (var d in seen)
            {
                if (byKey.TryGetValue(d.MacAddress!, out var old)) { byKey[d.MacAddress!] = old with { IpAddress = d.IpAddress, IsOnline = true, IsGateway = d.IsGateway, LastSeen = d.LastSeen }; continue; }
                byKey[d.MacAddress!] = d;
                fresh.Add(d);
                repo.Upsert("device", d.MacAddress!, d);
            }
            _devices = [.. byKey.Values.OrderByDescending(d => d.IsOnline).ThenBy(d => FlowKey.FromAddress(IPAddress.Parse(d.IpAddress)))];
        }
        return fresh;
    }

    /// <summary>Who talked to whom: the closed connections from the history and the ones that are open now.</summary>
    public IReadOnlyList<Talk> Talks(TalkRequest r)
    {
        if (r.Path is not null && !AppPath.IsLocal(r.Path)) throw new NexusException("Application path must be a full path.");
        var since = time.GetUtcNow().AddHours(-Math.Clamp(r.Hours, 1, 24 * 31));
        var old = repo.QueryTalks(null, r.Path, since);
        var open = monitor.Connections().Where(c => c.RemotePort > 0 && (r.Path is null || r.Path.Equals(c.ExecutablePath, StringComparison.OrdinalIgnoreCase))).Select(c => new Talk(c.ProcessName, c.ExecutablePath, c.RemoteAddress, c.Domain, c.RemotePort, 1, c.BytesSent ?? 0, c.BytesReceived ?? 0, c.LastSeen));
        return [.. old.Concat(open).GroupBy(t => (t.Path?.ToLowerInvariant() ?? t.Application, t.Address, t.Port)).Select(g => g.First() with { Domain = g.Select(x => x.Domain).FirstOrDefault(d => d is not null), Connections = g.Sum(x => x.Connections), Sent = g.Sum(x => x.Sent), Received = g.Sum(x => x.Received), Last = g.Max(x => x.Last) }).OrderByDescending(t => t.Last)];
    }

    // ---- Shutdown --------------------------------------------------------------------------------------------------

    public async Task StopAsync()
    {
        await _mode.WaitAsync();
        try { await ResetNetworkAsync(); }
        finally { _mode.Release(); }
        foreach (var m in Modules) try { m.Stop(); } catch (Exception e) { log.LogError(e, "Module {Module} did not stop cleanly", m.GetType().Name); }
        try { Flush(time.GetUtcNow()); } catch (Exception e) { log.LogError(e, "Final flush failed"); }
        monitor.Dispose();
        firewall.Dispose();
        log.LogInformation("Stopped; pending journal entries: {Count}", journal.Pending().Count);
    }
}

public sealed record ServiceIdentity(string ExePath, bool Elevated);
