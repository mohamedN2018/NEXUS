using System.Net;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Dns;
using Nexus.Engine.Gaming;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;

namespace Nexus.Service;

/// <summary>
/// Network intelligence: measures, explains, recommends, and at the automatic level applies one safe, temporary action.
/// It has no network code of its own. Everything goes through the modules that the user could operate by hand.
/// </summary>
public sealed class IntelligenceModule(NexusCore core, TrafficModule traffic, UsageModule usage, GamingModule gaming, SecurityModule security, MonitoringEngine monitor, DnsService dns, TunnelManager tunnel, IRepository repo, INotifier notifier, TimeProvider time, ILogger<IntelligenceModule> log) : IServiceModule
{
    const string SettingsKind = "intelligence", ActionKind = "automation-action", SilentKind = "advice-silent", PeriodKind = "network-period";
    const int MaxPaths = 24, MaxActions = 200;
    static readonly TimeSpan Every = TimeSpan.FromSeconds(5), Period = TimeSpan.FromMinutes(5), MeasureAfter = TimeSpan.FromSeconds(60), SilentAfterFailure = TimeSpan.FromHours(24), SilentAfterNo = TimeSpan.FromDays(7);
    static readonly IPAddress TestPoint = IPAddress.Parse("1.1.1.1");
    static readonly Guid HoldPolicy = new("4e414e49-0000-4000-8000-000000000001");

    sealed record Silent(string Id, DateTimeOffset Until);

    readonly object _gate = new();
    readonly List<NetworkSample> _samples = [], _period = [];
    readonly Dictionary<(IPEndPoint, IPEndPoint), TcpPath> _paths = [];
    readonly Queue<double> _pings = new();
    readonly Dictionary<string, DateTimeOffset> _silent = [];
    readonly Dictionary<string, int> _dnsFaster = [];
    List<AutomationAction> _actions = [];
    volatile IntelligenceSettings _settings = new();
    IReadOnlyList<Advice> _advice = [];
    NetworkCondition _condition;
    DateTimeOffset _nextLook, _periodEnd, _nextDnsLook;
    int _working, _congested;
    IPAddress? _router;
    /// <summary>A plain download gives Windows nothing to measure. Without a ping, an automatic action could not prove its effect.</summary>
    bool Pinging => _settings.Ping || _settings.Level == AutomationLevel.Automatic;

    public void Register(IpcMethods m)
    {
        m.Read("intelligence", Status);
        m.ReadArg<NetworkHistoryRequest>("intelligence.history", r => repo.QueryRecords<NetworkPeriod>(PeriodKind, time.GetUtcNow().AddHours(-Math.Clamp(r.Hours, 1, 24 * 14)), 5000));
        m.Do<IntelligenceSettings>("intelligence.settings", s =>
        {
            if (!Enum.IsDefined(s.Level)) throw new NexusException("The request is missing its data.");
            _settings = s;
            repo.Upsert(SettingsKind, "current", s);
            repo.AddAudit("Network Intelligence", s.Level.ToString());
            if (s.Level != AutomationLevel.Automatic) foreach (var a in Open().Where(a => a.Automatic)) Undo(a, ActionState.Ended, "You turned automatic actions off.");
        });
        m.Act<AdviceRequest>("intelligence.apply", async (r, ct) =>
        {
            Advice a;
            lock (_gate) a = _advice.FirstOrDefault(x => x.Id == r.Id && x.Appliable) ?? throw new NexusException("This recommendation is no longer current.");
            await ApplyAsync(a, false, ct);
            return Status();
        });
        m.Do<AdviceRequest>("intelligence.dismiss", r => { Silence(r.Id, SilentAfterNo); Think(time.GetUtcNow()); });
        m.Do<IdRequest>("intelligence.undo", r => Undo(Open().FirstOrDefault(a => a.Id == r.Id) ?? throw new NexusException("This action is over already."), ActionState.Undone, "You took it back."));
    }

    public Task StartAsync(CancellationToken ct)
    {
        core.Condition = () => _condition;
        var now = time.GetUtcNow();
        if (repo.LoadAll<IntelligenceSettings>(SettingsKind).FirstOrDefault() is { } s) _settings = s;
        foreach (var x in repo.LoadAll<Silent>(SilentKind)) if (x.Until > now) _silent[x.Id] = x.Until; else repo.Delete(SilentKind, x.Id);
        _actions = [.. repo.LoadAll<AutomationAction>(ActionKind).OrderByDescending(a => a.At)];
        // Temporary limits live only in memory, so they ended with the last run.
        foreach (var a in _actions.Where(a => a.Open && a.Rule.StartsWith(Advisor.Hold, StringComparison.Ordinal)).ToList()) Store(a with { State = ActionState.Ended, Result = a.Result ?? "NEXUS was restarted, so the result is not known." });
        _congested = repo.QueryRecords<NetworkPeriod>(PeriodKind, now.AddHours(-24), 300).Count(p => p.Condition == NetworkCondition.Congested);
        _periodEnd = now + Period;
        return Task.CompletedTask;
    }

    // ---- Measurement -----------------------------------------------------------------------------------------------

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now < _nextLook || Interlocked.Exchange(ref _working, 1) == 1) return Task.CompletedTask;
        _nextLook = now + Every;
        _ = Task.Run(async () =>
        {
            try { Add(await MeasureAsync(now)); Follow(now); Think(now); await ActAsync(ct); }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogWarning("Network intelligence failed: {Reason}", e.Message); }
            finally { Volatile.Write(ref _working, 0); }
        }, ct);
        return Task.CompletedTask;
    }

    async Task<NetworkSample> MeasureAsync(DateTimeOffset now)
    {
        var direct = tunnel.ProbeSource(IEgress.Direct);
        var router = tunnel.Router is { } r ? Icmp.PingAsync(r, direct.Source, 800) : Task.FromResult<double?>(null);
        if (!Pinging || !Equals(_router, tunnel.Router)) { _pings.Clear(); _router = tunnel.Router; } // Another network has another normal delay.
        var ping = Pinging ? Icmp.PingAsync(TestPoint, direct.Source, 1500) : Task.FromResult<double?>(null);
        var (delay, rtt) = Paths();
        if (await ping.ConfigureAwait(false) is { } p)
        {
            _pings.Enqueue(p);
            while (_pings.Count > 720) _pings.Dequeue();
            if (_pings.Count >= 6) (delay, rtt) = (p - _pings.Min(), p);
        }
        return new NetworkSample(now, delay, rtt, await router.ConfigureAwait(false), dns.Status is { SystemUsesProxy: true, AverageLatencyMs: { } ms } ? ms : null, monitor.DownloadBps, monitor.UploadBps);
    }

    /// <summary>
    /// Windows measures the round trip of every TCP connection and knows its fastest one. The difference is time spent in
    /// queues. Nothing is sent for this.
    /// </summary>
    (double? Delay, double? Rtt) Paths()
    {
        int own = Environment.ProcessId;
        // Behind the packet engine, connections of programs end inside this PC. The real ones belong to this service.
        var rows = IpHelper.TcpSockets().Where(s => s.State == "Established" && MonitoringEngine.IsInternet(s.Key.Remote) && (!tunnel.EngineRunning || s.Key.Pid == own))
            .Select(s => (Local: new IPEndPoint(FlowKey.ToAddress(s.Key.Local), s.Key.LocalPort), Remote: new IPEndPoint(FlowKey.ToAddress(s.Key.Remote), s.Key.RemotePort))).ToList();
        var alive = rows.Select(r => (r.Local, r.Remote)).ToHashSet();
        foreach (var k in _paths.Keys.Where(k => !alive.Contains(k)).ToList()) _paths.Remove(k);
        foreach (var r in rows) { if (_paths.Count >= MaxPaths) break; _paths.TryAdd((r.Local, r.Remote), default); }
        List<double?> delays = [], times = [];
        foreach (var (k, before) in _paths.ToList())
        {
            if (TcpRtt.Read(k.Item1, k.Item2) is not { } path) { _paths.Remove(k); continue; }
            _paths[k] = path;
            if (before.CountRtt == 0 || path.RttSince(before) is not { } rtt || path.MinRttMs is 0 or > 5000) { if (path.CountRtt == before.CountRtt && path.CountRtt > 0) _paths.Remove(k); continue; } // A silent one makes room for another.
            delays.Add(Math.Max(0, rtt - path.MinRttMs)); times.Add(rtt);
        }
        return (NetworkJudge.Median(delays), NetworkJudge.Median(times));
    }

    void Add(NetworkSample s)
    {
        var line = traffic.Line;
        lock (_gate)
        {
            _samples.Add(s);
            if (_samples.Count > 60) _samples.RemoveAt(0);
            _condition = NetworkJudge.Judge(_samples, core.InternetUp, line.Down, line.Up);
            _period.Add(s);
            if (s.At < _periodEnd) return;
            _periodEnd = s.At + Period;
            var worst = Enumerable.Range(0, Math.Max(0, _period.Count - NetworkJudge.Needed + 1)).Count(i => NetworkJudge.Judge(_period.GetRange(i, NetworkJudge.Needed), true, line.Down, line.Up) == NetworkCondition.Congested);
            var p = new NetworkPeriod(s.At, NetworkJudge.Median(_period.Select(x => x.DelayMs)), NetworkJudge.Median(_period.Select(x => x.RttMs)), NetworkJudge.Median(_period.Select(x => x.RouterMs)), NetworkJudge.Median(_period.Select(x => x.DnsMs)),
                _period.Average(x => x.DownBps), _period.Average(x => x.UpBps), worst >= 6 ? NetworkCondition.Congested : _condition == NetworkCondition.Congested ? NetworkCondition.Busy : _condition);
            _period.Clear();
            repo.AddRecord(PeriodKind, s.At, p);
        }
        _congested = repo.QueryRecords<NetworkPeriod>(PeriodKind, s.At.AddHours(-24), 300).Count(p => p.Condition == NetworkCondition.Congested);
    }

    NetworkSample Median(TimeSpan window)
    {
        lock (_gate)
        {
            var since = (_samples.Count == 0 ? time.GetUtcNow() : _samples[^1].At) - window;
            var l = _samples.Where(s => s.At > since).ToList();
            return l.Count == 0 ? default : new(l[^1].At, NetworkJudge.Median(l.Select(s => s.DelayMs)), NetworkJudge.Median(l.Select(s => s.RttMs)), NetworkJudge.Median(l.Select(s => s.RouterMs)), l[^1].DnsMs, l.Average(s => s.DownBps), l.Average(s => s.UpBps));
        }
    }

    // ---- Rules -----------------------------------------------------------------------------------------------------

    bool HasUserRule(string path) => traffic.Policies.Any(p => p is { Source: PolicySource.User, Target: TrafficTarget.Application or TrafficTarget.Folder } && p.Matches(path));

    void Think(DateTimeOffset now)
    {
        if (_settings.Level == AutomationLevel.Manual) { lock (_gate) _advice = []; return; }
        var cfg = core.Settings;
        var line = traffic.Line;
        var recent = Median(TimeSpan.FromSeconds(30));
        var top = monitor.Applications().FirstOrDefault(a => a.ExecutablePath is not null && !a.ExecutablePath.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase));
        var t = tunnel.Status;
        bool wanted = cfg.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy;
        var d = dns.Status;
        if (now >= _nextDnsLook) { _nextDnsLook = now + Period; CountDns(d); }
        HashSet<string> silent;
        lock (_gate) silent = [.. _silent.Where(s => s.Value > now).Select(s => s.Key), .. _actions.Where(a => a.Open).Select(a => a.Rule)];
        var next = Advisor.Run(new AdvisorInput
        {
            Now = now, Condition = _condition, DelayMs = recent.DelayMs, RouterMs = recent.RouterMs, LineDownBps = line.Down, LineUpBps = line.Up, DownBps = recent.DownBps, UpBps = recent.UpBps, LineKnown = cfg.LinkDownBps is not null && cfg.LinkUpBps is not null,
            Busiest = top is null ? null : new AppLoad(top.ExecutablePath!, top.Name, top.DownloadBps ?? 0, top.UploadBps ?? 0, HasUserRule(top.ExecutablePath!)),
            TrafficOn = cfg.TrafficControl, Enforcing = traffic.Enforcing, GameRunning = gaming.Current is not null, CongestedPeriods = _congested,
            DnsOn = d.SystemUsesProxy, Dns = Providers(d), Quotas = usage.Status, VpnWanted = wanted, VpnUp = t.State == TunnelState.Up, KillSwitch = tunnel.Plan?.KillSwitch ?? (cfg.KillSwitch || cfg.Mode == PrivacyMode.MaximumPrivacy),
            LargePacketsLost = security.LastMtu?.Silent == true, BestRoute = gaming.LastLab is { } lab && now - lab.At < TimeSpan.FromDays(7) ? lab.Best : null, Silenced = silent,
        });
        lock (_gate) _advice = next;
    }

    IReadOnlyList<DnsProviderState> Providers(DnsStatus d) => [.. core.Settings.ResolverOrder.Select(id => d.Resolvers.FirstOrDefault(r => r.Id == id)).OfType<ResolverStatus>().Where(r => r.Kind != ResolverKind.Plain)
        // The first provider always counts. Another one must have been faster in three checks in a row, five minutes apart.
        .Select((r, i) => new DnsProviderState(r.Id, r.Name, i == 0 || Faster(r.Id) >= 3 ? r.LatencyMs : null, r.Healthy))];

    int Faster(string id) { lock (_gate) return _dnsFaster.GetValueOrDefault(id); }

    void CountDns(DnsStatus d)
    {
        var first = d.Resolvers.FirstOrDefault(r => r.Id == core.Settings.ResolverOrder[0])?.LatencyMs;
        lock (_gate) foreach (var r in d.Resolvers) _dnsFaster[r.Id] = r.LatencyMs < first * 0.6 ? _dnsFaster.GetValueOrDefault(r.Id) + 1 : 0;
    }

    // ---- Actions ---------------------------------------------------------------------------------------------------

    List<AutomationAction> Open() { lock (_gate) return [.. _actions.Where(a => a.Open)]; }

    void Store(AutomationAction a)
    {
        lock (_gate)
        {
            _actions = [a, .. _actions.Where(x => x.Id != a.Id)];
            _actions.Sort((x, y) => y.At.CompareTo(x.At));
            foreach (var old in _actions.Skip(MaxActions).Where(x => !x.Open).ToList()) { _actions.Remove(old); repo.Delete(ActionKind, old.Id.ToString()); }
            repo.Upsert(ActionKind, a.Id.ToString(), a);
        }
    }

    void Silence(string rule, TimeSpan span)
    {
        var until = time.GetUtcNow() + span;
        lock (_gate) _silent[rule] = until;
        repo.Upsert(SilentKind, rule, new Silent(rule, until));
    }

    async Task ActAsync(CancellationToken ct)
    {
        if (_settings.Level != AutomationLevel.Automatic) return;
        Advice? a;
        lock (_gate) a = _actions.Any(x => x is { Open: true, Automatic: true }) ? null : _advice.FirstOrDefault(x => x is { Appliable: true, Automatic: true }); // One at a time, or no result could be attributed.
        if (a is null) return;
        await ApplyAsync(a, true, ct);
        notifier.Publish(NotificationKind.Automation, a.Title, a.Reason, a.Subject);
    }

    async Task ApplyAsync(Advice a, bool automatic, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var action = new AutomationAction { Rule = a.Id, At = now, Automatic = automatic, Title = a.Title, Reason = a.Reason, Expected = a.Expected, Subject = a.Subject, DownBps = a.DownBps, UpBps = a.UpBps };
        if (a.Id.StartsWith(Advisor.Hold, StringComparison.Ordinal))
        {
            foreach (var old in Open().Where(x => x.Rule.StartsWith(Advisor.Hold, StringComparison.Ordinal))) Undo(old, ActionState.Ended, "Another program is held back now.");
            action = action with { BeforeMs = Median(TimeSpan.FromSeconds(30)).DelayMs, EndsAt = now + Advisor.HoldFor };
            traffic.SetSource(PolicySource.Intelligence, [new TrafficPolicy { Id = HoldPolicy, Name = a.Title, Target = TrafficTarget.Application, Path = a.Subject, DownBps = a.DownBps, UpBps = a.UpBps, ExpiresAt = action.EndsAt, Source = PolicySource.Intelligence, Reason = a.Reason, CreatedAt = now }]);
        }
        else if (a.Id.StartsWith(Advisor.DnsFirst, StringComparison.Ordinal))
        {
            var order = core.Settings.ResolverOrder;
            var next = order.Where(x => x != a.Subject).Prepend(a.Subject!).ToList();
            action = action with { BeforeMs = dns.Status.Resolvers.FirstOrDefault(r => r.Id == order[0])?.LatencyMs, OrderBefore = order, OrderAfter = next };
            await core.UpdateSettingsAsync(s => s with { ResolverOrder = next }, ct);
        }
        else throw new NexusException("This recommendation is no longer current.");
        Store(action);
        repo.AddAudit("Network Intelligence", $"{(automatic ? "Automatic" : "Accepted")}: {a.Title}");
        Think(now);
    }

    void Undo(AutomationAction a, ActionState state, string result)
    {
        if (a.Rule.StartsWith(Advisor.Hold, StringComparison.Ordinal)) traffic.SetSource(PolicySource.Intelligence, []);
        else if (a.OrderBefore is { } before)
        {
            // The user may have changed the order meanwhile. That decision is newer and stays.
            if (a.OrderAfter is { } mine && core.Settings.ResolverOrder.SequenceEqual(mine)) core.UpdateSettingsAsync(s => s with { ResolverOrder = before }, CancellationToken.None).GetAwaiter().GetResult();
            else result = "You changed the DNS providers yourself, so nothing was changed back.";
        }
        Store(a with { State = state, Result = result });
        repo.AddAudit("Network Intelligence", $"{state}: {a.Title}");
        if (state is ActionState.NoGain or ActionState.Undone) Silence(a.Rule, SilentAfterFailure);
    }

    /// <summary>Measures what an action brought, and ends it when it did not help, is over, or the user decided otherwise.</summary>
    void Follow(DateTimeOffset now)
    {
        foreach (var a in Open())
        {
            bool hold = a.Rule.StartsWith(Advisor.Hold, StringComparison.Ordinal);
            if (hold)
            {
                if (gaming.Current is not null) { Undo(a, ActionState.Ended, "A game started, and its profile takes over."); continue; }
                if (HasUserRule(a.Subject!)) { Undo(a, ActionState.Ended, "You made your own rule for this program."); continue; }
                if (!traffic.Enforcing) { Undo(a, ActionState.Ended, "Traffic Management was turned off."); continue; }
                if (now >= a.EndsAt) { Undo(a, ActionState.Ended, a.Result ?? "The time is over."); continue; }
            }
            else if (!core.Settings.ResolverOrder.SequenceEqual(a.OrderAfter ?? [])) { Store(a with { State = ActionState.Ended, Result = "You changed the DNS providers yourself, so nothing was changed back." }); continue; }
            if (a.State != ActionState.Measuring || now - a.At < (hold ? MeasureAfter : TimeSpan.FromMinutes(10))) continue;
            double? after;
            if (hold)
            {
                var app = monitor.Applications().FirstOrDefault(x => a.Subject!.Equals(x.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                bool still = app?.DownloadBps > a.DownBps * 0.4 || app?.UploadBps > a.UpBps * 0.4;
                // Without the download the line is free anyway. That would be no merit of the limit.
                if (!still) { Store(a with { State = ActionState.Active, Result = "The program needed less in the meantime, so the effect cannot be told." }); continue; }
                after = Median(TimeSpan.FromSeconds(40)).DelayMs;
            }
            else after = dns.Status.Resolvers.FirstOrDefault(r => r.Id == a.OrderAfter![0])?.LatencyMs;
            var measured = a with { AfterMs = after };
            switch (ActionJudge.Helped(a.BeforeMs, after))
            {
                case true: Store(measured with { State = ActionState.Active, Result = "It helped." }); break;
                case false: Undo(measured, ActionState.NoGain, "It brought no clear gain, so NEXUS took it back."); break;
                default: Store(measured with { State = ActionState.Active, Result = "The effect could not be measured." }); break;
            }
        }
    }

    public void Stop() { foreach (var a in Open().Where(a => a.Rule.StartsWith(Advisor.Hold, StringComparison.Ordinal))) Store(a with { State = ActionState.Ended, Result = a.Result ?? "NEXUS was restarted, so the result is not known." }); }

    // ---- Status ----------------------------------------------------------------------------------------------------

    public IEnumerable<FeatureStatus> Features()
    {
        bool acting;
        lock (_gate) acting = _actions.Any(a => a.Open);
        yield return _settings.Level == AutomationLevel.Manual ? new("intelligence", FeatureState.Off) : acting ? new("intelligence", FeatureState.Active) : new("intelligence", FeatureState.Ready);
    }

    string Explain(NetworkCondition c) => c switch
    {
        NetworkCondition.Good => "The line has room, and nothing waits.",
        NetworkCondition.Busy => "The line is in heavy use, but nothing has to wait noticeably.",
        NetworkCondition.Congested => "This PC fills the line. Everything else has to wait.",
        NetworkCondition.LocalProblem => "The way to your router is slow. Usually this is weak Wi-Fi.",
        NetworkCondition.OutsideProblem => "Connections wait longer than normal, but not because of this PC.",
        NetworkCondition.Offline => "Windows reports no internet connection.",
        _ => Pinging ? "The delay could not be measured just now." : "The connections that exist now do not show the delay. The ping below measures it at any time.",
    };

    List<AppliedPolicy> Applied()
    {
        var now = time.GetUtcNow();
        var list = new List<AppliedPolicy>();
        if (traffic.Enforcing)
            foreach (var p in traffic.Policies.Where(p => p.IsEffective(now)))
                list.Add(new(p.Source switch { PolicySource.User => "Your speed rule", PolicySource.Quota => "Data allowance", PolicySource.Gaming => "Gaming Accelerator", _ => "Network Intelligence" }, p.Name, p.Reason, p.DownBps, p.UpBps, p.Source switch { PolicySource.Quota => PageId.Usage, PolicySource.Gaming => PageId.Gaming, _ => PageId.Traffic }));
        foreach (var q in usage.Status.Where(q => q.ActiveAction == QuotaAction.Block)) list.Add(new("Data allowance", q.Policy.Name, "Internet blocked until the period ends", null, null, PageId.Usage));
        if (tunnel.Plan?.KillSwitch == true) list.Add(new("Kill switch", tunnel.Status.ProfileName ?? "", "Nothing leaves outside the tunnel", null, null, PageId.Vpn));
        if (core.Settings.VpnOnlyApps.Count > 0) list.Add(new("VPN-only programs", string.Join(", ", core.Settings.VpnOnlyApps.Select(Path.GetFileNameWithoutExtension)), "Blocked without a tunnel", null, null, PageId.VpnOnly));
        if (security.ListsActive && dns.Status.SystemUsesProxy) list.Add(new("Blocklists", "", "Listed sites are not answered", null, null, PageId.Blocklists));
        return list;
    }

    public IntelligenceStatus Status()
    {
        var now = Median(TimeSpan.FromSeconds(30));
        var line = traffic.Line;
        lock (_gate)
            return new IntelligenceStatus
            {
                Settings = _settings, Condition = _condition, Explanation = Explain(_condition), Now = now, LineKnown = core.Settings is { LinkDownBps: not null, LinkUpBps: not null }, LineDownBps = line.Down, LineUpBps = line.Up,
                Advice = _advice, Policies = Applied(), Actions = [.. _actions.Take(100)],
            };
    }
}
