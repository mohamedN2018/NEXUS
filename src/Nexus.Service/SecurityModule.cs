using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Dns;
using Nexus.Engine.Gaming;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Security;
using Nexus.Engine.Vpn;
using Nexus.Infrastructure;

namespace Nexus.Service;

/// <summary>Reads the state of this PC, watches for unusual programs, and keeps the blocklists. It changes nothing by itself.</summary>
public sealed class SecurityModule(NexusCore core, MonitoringEngine monitor, DnsService dns, TunnelManager tunnel, IEgress egress, IRepository repo, INotifier notifier, AppPaths paths, TimeProvider time, ILogger<SecurityModule> log) : IServiceModule
{
    const string AlertKindName = "security-alert", ListKind = "blocklist", StampKind = "blocklist-stamp";
    const int MaxAlerts = 500;
    static readonly TimeSpan ScanEvery = TimeSpan.FromMinutes(5), UpdateEvery = TimeSpan.FromHours(24);

    sealed record Stamp(string Id, DateTimeOffset At);
    sealed class ListState { public Blocklist? List; public DateTimeOffset? Updated; public DateTimeOffset NextTry; public string? Error; public bool Busy; }

    readonly object _gate = new();
    readonly ProcessResolver _processes = new();
    readonly Dictionary<string, SecurityAlert> _alerts = new(StringComparer.Ordinal);
    /// <summary>Files that were already judged, with their change time.</summary>
    readonly Dictionary<string, DateTime> _judged = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Dictionary<string, DateTimeOffset>> _targets = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ListState> _lists = Blocklist.Sources.ToDictionary(s => s.Id, _ => new ListState());
    readonly string _windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    volatile BlocklistSettings _settings = new();
    volatile IReadOnlyList<(string Name, bool Threats, Blocklist List)> _active = [];
    volatile SystemState? _windowsState;
    IReadOnlyList<Listener> _listeners = [];
    DateTimeOffset? _scanned;
    DateTimeOffset _nextScan, _nextLook;
    long _listBlocks;
    int _working, _scanning, _measuring;
    MtuResult? _mtu;
    public MtuResult? LastMtu => _mtu;
    public bool ListsActive => _active.Count > 0;

    string FileOf(string id) => Path.Combine(paths.Root, "lists", id + ".txt");

    public void Register(IpcMethods m)
    {
        m.Read("security", Status);
        m.Read("security.scan", () =>
        {
            bool recent;
            lock (_gate) recent = time.GetUtcNow() - _scanned < TimeSpan.FromSeconds(10);
            if (!recent) Scan(); // Every account may ask, so asking often must cost nothing.
            return Status();
        });
        m.Do<AlertRequest>("security.alert", r =>
        {
            lock (_gate)
            {
                if (!_alerts.TryGetValue(r.Id, out var a)) return;
                _alerts[r.Id] = a = a with { Known = r.Known };
                repo.Upsert(AlertKindName, a.Id, a);
            }
            repo.AddAudit("Security", $"{(r.Known ? "Known" : "Not known")}: {r.Id}");
        });
        m.Do<BlocklistSettings>("security.lists", Save);
        m.Do<LevelRequest>("security.level", r => { if (r.Level == PrivacyLevel.Own || !Enum.IsDefined(r.Level)) throw new NexusException("The request is missing its data."); SetLists(PrivacyLevels.Lists(r.Level)); });
        m.Do<PauseRequest>("security.lists.pause", r => Pause(r.Minutes));
        m.Act("security.lists.update", async ct => { await UpdateAsync(true, ct); return Status(); });
        m.Act("security.mtu", async ct => _mtu = await MeasureMtuAsync(ct));
    }

    public Task StartAsync(CancellationToken ct)
    {
        foreach (var a in repo.LoadAll<SecurityAlert>(AlertKindName)) _alerts[a.Id] = a;
        if (repo.LoadAll<BlocklistSettings>(ListKind).FirstOrDefault() is { } s) _settings = s;
        foreach (var x in repo.LoadAll<Stamp>(StampKind)) if (_lists.TryGetValue(x.Id, out var l)) l.Updated = x.At;
        core.Privacy = () => Level;
        dns.Blocklist = ListFor;
        dns.ListBlocked += OnListBlocked;
        LoadLists();
        return Task.CompletedTask;
    }

    // ---- Blocklists ------------------------------------------------------------------------------------------------

    string? ListFor(string host)
    {
        var active = _active;
        if (active.Count == 0 || _paused > time.GetUtcNow()) return null;
        foreach (var a in _settings.Allowed) if (DomainPattern.Matches(a, host)) return null;
        foreach (var (name, _, list) in active) if (list.Contains(host)) return name;
        return null;
    }

    DateTimeOffset _pausedUntil;
    DateTimeOffset _paused { get { lock (_gate) return _pausedUntil; } set { lock (_gate) _pausedUntil = value; } }
    /// <summary>For a site that does not work. Kept in memory only, so a restart always blocks again.</summary>
    void Pause(double minutes)
    {
        if (minutes is < 0 or > 60) throw new NexusException("The lists can pause for at most one hour.");
        _paused = minutes == 0 ? default : time.GetUtcNow().AddMinutes(minutes);
        dns.FlushCache(); // Both ways: answers of the other state must not stay.
        repo.AddAudit("Blocklists", minutes == 0 ? "on again" : $"paused for {minutes:0.#} minutes");
    }

    public IReadOnlyList<string> Lists => _settings.Lists;
    public PrivacyLevel Level => PrivacyLevels.Of(_settings.Lists);
    public void SetLists(IReadOnlyList<string> lists) => Save(_settings with { Lists = lists });

    void OnListBlocked(string host, string list)
    {
        Interlocked.Increment(ref _listBlocks);
        // One alert for the listed domain, however many names below it are asked for.
        if (_active.FirstOrDefault(a => a.Name == list && a.Threats).List?.Entry(host) is { } entry) Raise(AlertKind.DangerousSite, entry.ToLowerInvariant(), "", TimeSpan.FromDays(1));
    }

    void LoadLists()
    {
        foreach (var s in Blocklist.Sources)
        {
            var l = _lists[s.Id];
            if (!_settings.Lists.Contains(s.Id)) { l.List = null; continue; }
            if (l.List is not null || !File.Exists(FileOf(s.Id))) continue;
            try { l.List = Blocklist.Load(FileOf(s.Id)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning("Blocklist {Id} could not be read: {Reason}", s.Id, e.Message); }
        }
        _active = [.. Blocklist.Sources.Where(s => _lists[s.Id].List is not null).Select(s => (s.Name, s.Threats, _lists[s.Id].List!))];
    }

    void Save(BlocklistSettings s)
    {
        s = s with { Lists = [.. s.Lists.Distinct().Where(_lists.ContainsKey)], Allowed = [.. s.Allowed.Select(a => a.Trim().ToLowerInvariant()).Distinct()] };
        if (s.Validate() is { } err) throw new NexusException(err);
        _settings = s;
        repo.Upsert(ListKind, "current", s);
        repo.AddAudit("Blocklists", s.Lists.Count == 0 ? "off" : string.Join(", ", s.Lists));
        LoadLists();
        dns.FlushCache();
        foreach (var l in _lists.Values) l.NextTry = default;
        StartUpdate();
    }

    void StartUpdate() => _ = Task.Run(async () => { try { await UpdateAsync(false, CancellationToken.None); } catch (Exception e) { log.LogWarning("Blocklist update failed: {Reason}", e.Message); } });

    /// <summary>Uses NEXUS' own resolver and the route of the current mode, so the download does not go beside a tunnel.</summary>
    internal HttpClient Http() => new(new SocketsHttpHandler
    {
        UseProxy = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectCallback = async (c, ct) =>
        {
            var all = await dns.ResolveAsync(c.DnsEndPoint.Host, ct).ConfigureAwait(false);
            Exception? last = null;
            foreach (var ip in all.OrderBy(a => a.AddressFamily == AddressFamily.InterNetworkV6).Take(3))
                try { return await egress.OpenAsync(ip, c.DnsEndPoint.Port, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is SocketException or IOException or NexusException) { last = e; }
            throw last ?? new SocketException((int)SocketError.HostNotFound);
        },
    }) { Timeout = TimeSpan.FromMinutes(2) };

    async Task UpdateAsync(bool now, CancellationToken ct)
    {
        foreach (var s in Blocklist.Sources)
        {
            var l = _lists[s.Id];
            var t = time.GetUtcNow();
            if (!_settings.Lists.Contains(s.Id) || !now && (t < l.NextTry || l.List is not null && t - l.Updated < UpdateEvery)) continue;
            lock (_gate) { if (l.Busy) continue; l.Busy = true; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FileOf(s.Id))!);
                using var http = Http();
                var list = await Blocklist.DownloadAsync(http, s, FileOf(s.Id), ct).ConfigureAwait(false);
                (l.List, l.Updated, l.Error) = (list, time.GetUtcNow(), null);
                repo.Upsert(StampKind, s.Id, new Stamp(s.Id, l.Updated.Value));
                LoadLists();
                log.LogInformation("Blocklist {Id} updated: {Count} domains", s.Id, list.Count);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or NexusException or OperationCanceledException or UnauthorizedAccessException)
            {
                l.Error = e is NexusException ? e.Message : "The list could not be downloaded. NEXUS tries again later.";
                l.NextTry = time.GetUtcNow().AddMinutes(30);
                log.LogWarning("Blocklist {Id} not updated: {Reason}", s.Id, e.GetBaseException().Message);
            }
            finally { l.Busy = false; }
        }
    }

    // ---- Scan ------------------------------------------------------------------------------------------------------

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_paused is var p && p != default && p <= now) { _paused = default; dns.FlushCache(); }
        if (now >= _nextScan)
        {
            _nextScan = now + ScanEvery;
            _ = Task.Run(() => { try { Scan(); } catch (Exception e) { log.LogWarning("Security scan failed: {Reason}", e.Message); } }, ct);
            if (_settings.Lists.Count > 0) StartUpdate();
        }
        if (now < _nextLook) return Task.CompletedTask;
        _nextLook = now.AddSeconds(5);
        LookForScans(now);
        _feature = Feature();
        if (Interlocked.Exchange(ref _working, 1) == 0)
        {
            var files = monitor.Applications().Select(a => a.ExecutablePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _ = Task.Run(() => { try { Judge(files); } catch (Exception e) { log.LogWarning("Program check failed: {Reason}", e.Message); } finally { Volatile.Write(ref _working, 0); } }, ct);
        }
        return Task.CompletedTask;
    }

    void Scan()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var state = WindowsReader.Read();
            var listeners = Listeners();
            lock (_gate) { (_windowsState, _listeners, _scanned) = (state, listeners, time.GetUtcNow()); }
            Scanned?.Invoke(state, listeners);
        }
        finally { Volatile.Write(ref _scanning, 0); }
    }

    /// <summary>After every look at Windows, on a background thread.</summary>
    public event Action<SystemState, IReadOnlyList<Listener>>? Scanned;

    List<Listener> Listeners()
    {
        var rows = IpHelper.TcpSockets().Where(r => r.State == "Listening").ToList();
        _processes.Retain([.. rows.Select(r => r.Key.Pid)]);
        return [.. rows.Select(r => (Ip: FlowKey.ToAddress(r.Key.Local), r.Key)).Where(r => !IPAddress.IsLoopback(r.Ip)).Select(r => (r.Ip, r.Key.LocalPort, Process: _processes.Resolve(r.Key.Pid)))
            .GroupBy(r => (r.LocalPort, r.Process.Name)).Select(g => new Listener(g.Key.LocalPort, g.Key.Name, g.First().Process.Path, g.Any(x => x.Ip.AddressFamily == AddressFamily.InterNetworkV6))).OrderBy(l => l.Port)];
    }

    SystemState State()
    {
        SystemState s; IReadOnlyList<Listener> listeners;
        lock (_gate) (s, listeners) = (_windowsState ?? new SystemState(), _listeners);
        var d = dns.Status;
        var t = tunnel.Status;
        var cfg = core.Settings;
        bool wanted = cfg.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy;
        return s with
        {
            Listeners = listeners, NexusFirewall = core.FirewallAvailable, DnsThroughNexus = d.SystemUsesProxy && d.ProxyRunning, DnsEncrypted = d.Encrypted, DnsProvider = d.CurrentResolver, SystemDns = d.SystemServers, DnsLeak = dns.LeakSeen,
            VpnWanted = wanted, VpnUp = wanted && t is { State: TunnelState.Up, Nature: TunnelNature.ExternalWireGuard or TunnelNature.ExternalProxy }, VpnName = t.ProfileName, KillSwitch = tunnel.Plan?.KillSwitch == true,
            DirectRules = core.RoutingRules.Count(r => r.Target == RouteTarget.Direct), ThreatList = _active.Any(a => a.Threats),
        };
    }

    // ---- Programs --------------------------------------------------------------------------------------------------

    internal void Judge(IEnumerable<string> files)
    {
        foreach (var path in files)
        {
            if (!AppPath.IsLocal(path)) continue;
            DateTime changed;
            try { changed = File.GetLastWriteTimeUtc(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            lock (_gate) if (_judged.TryGetValue(path, out var before) && before == changed) continue;
            var signature = ProgramRules.NeedsSignature(path, _windows) ? SignatureCheck.Read(path) : Signature.Unknown;
            if (ProgramRules.Check(path, signature, _windows) is { } kind) Raise(kind, path, "", TimeSpan.FromDays(1));
            lock (_gate) { if (_judged.Count > 5000) _judged.Clear(); _judged[path] = changed; }
        }
    }

    /// <summary>Counts how many machines one program contacts on administration ports within a minute.</summary>
    void LookForScans(DateTimeOffset now) => LookForScans(now, monitor.Connections().Where(c => c.Protocol == TransportProtocol.Tcp && c.ProcessId != Environment.ProcessId && c.ExecutablePath is not null).Select(c => (c.ExecutablePath!, c.RemoteAddress, c.RemotePort)));
    internal void LookForScans(DateTimeOffset now, IEnumerable<(string Path, string Address, int Port)> connections)
    {
        foreach (var (path, address, port) in connections)
        {
            if (!ProgramRules.IsScanPort(port)) continue;
            if (!_targets.TryGetValue(path, out var seen)) _targets[path] = seen = [];
            seen[address] = now;
        }
        foreach (var (path, seen) in _targets.ToList())
        {
            foreach (var old in seen.Where(x => now - x.Value > TimeSpan.FromMinutes(1)).Select(x => x.Key).ToList()) seen.Remove(old);
            if (seen.Count == 0) _targets.Remove(path);
            else if (seen.Count >= ProgramRules.ManyTargets) Raise(AlertKind.ManyTargets, path, seen.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromHours(1));
        }
    }

    /// <summary>Stores an alert once. The same thing is only reported again after the pause, and never when the user knows it.</summary>
    internal void Raise(AlertKind kind, string subject, string detail, TimeSpan pause)
    {
        var id = $"{kind}:{subject.ToLowerInvariant()}";
        var now = time.GetUtcNow();
        SecurityAlert a;
        lock (_gate)
        {
            if (_alerts.TryGetValue(id, out var old) && (old.Known || now - old.At < pause)) return;
            _alerts[id] = a = new SecurityAlert { Id = id, Kind = kind, At = now, Subject = subject, Detail = detail };
            repo.Upsert(AlertKindName, id, a);
            // What the user marked as known stays, or it would be reported again.
            // Hints go before warnings, so that many hints cannot push a warning out.
            foreach (var x in _alerts.Values.Where(x => !x.Known).OrderByDescending(x => x.Level == CheckLevel.Warning).ThenByDescending(x => x.At).Skip(MaxAlerts).ToList()) { _alerts.Remove(x.Id); repo.Delete(AlertKindName, x.Id); }
        }
        log.LogWarning("Security alert {Kind}: {Subject}", kind, subject);
        if (kind == AlertKind.DangerousSite && !SiteNoticeAllowed(now)) return;
        if (kind == AlertKind.DangerousSite) notifier.Publish(NotificationKind.SecurityAlert, "A dangerous site was blocked", subject, subject);
        else if (a.Level == CheckLevel.Warning) notifier.Publish(NotificationKind.SecurityAlert, kind switch
        {
            AlertKind.RouterChanged => "The router of your network changed", AlertKind.DnsChanged => "The DNS setting of Windows was changed",
            AlertKind.NewPort => "A program opened this PC to a public network", AlertKind.ChangedProgram => "An allowed program was replaced", _ => "Unusual program",
        }, ProgramAlert(kind) ? Path.GetFileName(subject) : subject, subject);
    }

    static bool ProgramAlert(AlertKind k) => SecurityAlert.HasFile(k);

    readonly Queue<DateTimeOffset> _siteNotices = new();
    /// <summary>At most ten messages about sites within an hour. The list on the page still has them all.</summary>
    bool SiteNoticeAllowed(DateTimeOffset now)
    {
        lock (_gate)
        {
            while (_siteNotices.TryPeek(out var t) && now - t > TimeSpan.FromHours(1)) _siteNotices.Dequeue();
            if (_siteNotices.Count >= 10) return false;
            _siteNotices.Enqueue(now);
            return true;
        }
    }

    // ---- MTU -------------------------------------------------------------------------------------------------------

    async Task<MtuResult> MeasureMtuAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _measuring, 1) == 1) throw new NexusException("This test is already running.");
        try
        {
            var target = IPAddress.Parse("1.1.1.1");
            bool vpn = core.Settings.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy;
            var (possible, source) = vpn && core.Settings.ActiveProfileId is { } id ? tunnel.ProbeSource(id) : tunnel.ProbeSource(IEgress.Direct);
            if (!possible) throw new NexusException("This path cannot carry pings, so it cannot be tested.");
            var (path, silent) = await Icmp.PathMtuAsync(target, source, ct);
            return new MtuResult(time.GetUtcNow(), target.ToString(), vpn ? tunnel.Status.ProfileName ?? "VPN" : "Direct", path, AdapterMtu(source), silent);
        }
        finally { Volatile.Write(ref _measuring, 0); }
    }

    static int? AdapterMtu(IPAddress? source)
    {
        try
        {
            if (source is null) { using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); s.Connect(IPAddress.Parse("1.1.1.1"), 53); source = ((IPEndPoint)s.LocalEndPoint!).Address; }
            return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(source)))?.GetIPProperties().GetIPv4Properties()?.Mtu;
        }
        catch (Exception e) when (e is SocketException or NetworkInformationException) { return null; }
    }

    // ---- Status ----------------------------------------------------------------------------------------------------

    /// <summary>Alerts of the last days that the user has not looked at.</summary>
    public int OpenAlerts { get { lock (_gate) return _alerts.Values.Count(a => a is { Known: false, Level: CheckLevel.Warning } && time.GetUtcNow() - a.At < TimeSpan.FromDays(7)); } }

    volatile FeatureStatus _feature = new("security", FeatureState.Ready);
    public IEnumerable<FeatureStatus> Features() => [_feature];
    FeatureStatus Feature() => _scanned is null ? new("security", FeatureState.Ready)
        : OpenAlerts > 0 ? new("security", FeatureState.Attention, "There are alerts that you have not looked at.")
        : SecurityAssessment.Run(State()).Any(c => c.Level == CheckLevel.Warning) ? new("security", FeatureState.Attention, "At least one check found a problem.") : new("security", FeatureState.Active);

    public SecurityStatus Status()
    {
        var state = State();
        DateTimeOffset? at; List<SecurityAlert> alerts;
        lock (_gate) (at, alerts) = (_scanned, [.. _alerts.Values.OrderByDescending(a => a.At)]);
        return new SecurityStatus
        {
            ScannedAt = at, Checks = at is null ? [] : SecurityAssessment.Run(state), Privacy = at is null ? [] : PrivacyReport.Build(state), Listeners = state.Listeners, Alerts = alerts, Blocklist = _settings, DnsThroughNexus = state.DnsThroughNexus,
            Lists = [.. Blocklist.Sources.Select(s => (s, l: _lists[s.Id])).Select(x => new BlocklistStatus(x.s.Id, x.s.Name, x.s.Homepage, _settings.Lists.Contains(x.s.Id), x.l.List?.Count ?? 0, x.l.Updated, x.l.Error, x.l.Busy))],
            ListBlocks = Interlocked.Read(ref _listBlocks), Mtu = _mtu, Level = Level, PausedUntil = _paused is var p && p > time.GetUtcNow() ? p : null,
        };
    }
}
