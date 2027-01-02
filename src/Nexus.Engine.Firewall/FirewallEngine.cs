using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Firewall;

public sealed class FirewallEngine(string serviceExe, TimeProvider time, ILogger<FirewallEngine> log) : IFirewallEngine, IDisposable
{
    readonly object _gate = new();
    readonly Dictionary<FilterGroup, Dictionary<ulong, FilterSpec>> _active = Enum.GetValues<FilterGroup>().ToDictionary(g => g, _ => new Dictionary<ulong, FilterSpec>());
    readonly Dictionary<(string?, string, int), DateTimeOffset> _recent = [];
    Wfp? _wfp;
    IReadOnlyList<FirewallRule> _rules = [];
    FirewallPolicy _policy;
    IReadOnlyList<string> _allowed = [];
    Timer? _timer;
    long _blocked;
    string? _error;

    public event Action<BlockedConnection>? Blocked;
    /// <summary>A change was accepted, but Windows does not act on it yet.</summary>
    public event Action<TimeSpan>? Late;

    /// <summary>Longer than this is felt: a program that was just blocked still goes online.</summary>
    public static readonly TimeSpan Slow = TimeSpan.FromSeconds(2);
    static readonly TimeSpan Hopeless = TimeSpan.FromMinutes(5);
    readonly Delay _delay = new();
    int _round;

    public FirewallStatus Status
    {
        get
        {
            lock (_gate) return new FirewallStatus(_wfp is not null, _rules.Count(r => r.IsEffective(time.GetUtcNow())), _active.Values.Sum(a => a.Count), _blocked, _active[FilterGroup.KillSwitch].Count > 0, _error) { WaitingMs = _delay.Waiting(time.GetUtcNow())?.TotalMilliseconds, LastDelayMs = _delay.Last?.TotalMilliseconds, LateRecently = _delay.LateRecently(time.GetUtcNow()) };
        }
    }

    /// <summary>Windows can be too busy for a moment, for example right after its own start. The protection must not stay off because of that.</summary>
    public bool Start()
    {
        for (int i = 1; ; i++) { if (TryStart(out bool busy) || !busy || i == 5) return _wfp is not null; Thread.Sleep(2000); }
    }

    bool TryStart(out bool busy)
    {
        busy = false;
        lock (_gate)
        {
            try
            {
                _wfp = new Wfp();
                _wfp.Subscribe(OnDrop);
                _timer = new Timer(_ => Refresh(), null, Timeout.Infinite, Timeout.Infinite);
                _error = null;
                return true;
            }
            catch (Win32Exception e)
            {
                _wfp?.Dispose();
                _wfp = null;
                busy = e.NativeErrorCode == Wfp.Busy;
                _error = e.NativeErrorCode == 5 ? "The firewall needs the NEXUS service to run with administrator rights." : e.Message;
                log.LogWarning("WFP unavailable: {Reason}", e.Message);
                return false;
            }
        }
    }

    void Swap(FilterGroup group, List<FilterSpec> specs)
    {
        lock (_gate)
        {
            if (_wfp is null)
            {
                if (specs.Count == 0) return;
                throw new NexusException(_error ?? "The firewall engine is not running.");
            }
            try { _active[group] = Patient(() => _wfp.Replace(group, _active[group].Keys, specs)); Follow(_wfp.Mark); }
            catch (Win32Exception e) when (e.NativeErrorCode == Wfp.Busy) { log.LogError(e, "Filter update timed out for {Group}", group); throw new NexusException("Windows is busy and did not accept the firewall change in time. Nothing was changed. Try again in a minute.", e); }
            catch (Win32Exception e) { log.LogError(e, "Filter update failed for {Group}", group); throw new NexusException($"Windows rejected the firewall change: {e.Message}", e); }
        }
    }

    /// <summary>
    /// Windows takes a change at once, but it can act on it seconds later when other security software keeps it busy. Each change
    /// also blocks one unused address inside this PC, and this waits until that block works. Nothing leaves this PC.
    /// </summary>
    void Follow(System.Net.IPAddress? mark)
    {
        if (mark is null) return;
        int round = ++_round; // Called inside the lock.
        _delay.Changed(time.GetUtcNow());
        _ = Task.Run(async () =>
        {
            bool told = false;
            for (int i = 0; ; i++)
            {
                bool works = await StoppedAsync(mark).ConfigureAwait(false), proven;
                TimeSpan waited;
                lock (_gate)
                {
                    if (round != _round || _wfp is null) return; // A newer change is followed instead, and it covers this one.
                    var now = time.GetUtcNow();
                    waited = _delay.Waiting(now) ?? TimeSpan.Zero;
                    if (works) _delay.Works(now);
                    proven = _delay.Proven;
                }
                if (proven && waited >= Slow && !told) { told = true; log.LogWarning("Windows has not applied a filter change after {Seconds:0.0} s", waited.TotalSeconds); Late?.Invoke(waited); }
                if (works) { if (told) log.LogWarning("The filter change works after {Seconds:0.0} s", waited.TotalSeconds); return; }
                if (!proven && waited > Hopeless) { log.LogWarning("This PC does not show when a filter change works"); return; }
                await Task.Delay(i < 10 ? 50 : 500).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// A TCP connection to an address inside this PC that nobody listens to. A filter answers at once with "access denied".
    /// UDP is of no use here: Windows drops a blocked packet without telling the sender.
    /// </summary>
    static async Task<bool> StoppedAsync(System.Net.IPAddress mark)
    {
        using var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        using var patience = new CancellationTokenSource(200); // Without a filter Windows tries for two seconds.
        try { await s.ConnectAsync(new System.Net.IPEndPoint(mark, 9), patience.Token).ConfigureAwait(false); return false; }
        catch (System.Net.Sockets.SocketException e) { return e.SocketErrorCode == System.Net.Sockets.SocketError.AccessDenied; }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>
    /// Windows lets one program at a time change its filters, and gives up after 15 seconds of waiting. Nothing was changed
    /// then, so the same change can simply be asked for again.
    /// </summary>
    public static T Patient<T>(Func<T> change)
    {
        try { return change(); }
        catch (Win32Exception e) when (e.NativeErrorCode == Wfp.Busy) { return change(); }
    }

    public void Apply(IReadOnlyList<FirewallRule> rules, FirewallPolicy policy, IReadOnlyList<string> allowedApps)
    {
        var now = time.GetUtcNow();
        Swap(FilterGroup.Rules, FilterCompiler.Rules(rules, policy, allowedApps, serviceExe, now));
        lock (_gate)
        {
            (_rules, _policy, _allowed) = (rules, policy, allowedApps);
            if (NextChange(rules, now) is { } at) _timer?.Change(TimeSpan.FromMilliseconds(Math.Clamp((at - now).TotalMilliseconds + 50, 50, 3_600_000)), Timeout.InfiniteTimeSpan);
            else _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    void Refresh()
    {
        try { Apply(_rules, _policy, _allowed); }
        catch (NexusException e)
        {
            // A temporary rule must not stay in force because Windows was busy at its end.
            log.LogError(e, "Scheduled firewall refresh failed, trying again in 10 seconds");
            lock (_gate) _timer?.Change(TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>When the set of effective rules can next change. Schedules have minute precision.</summary>
    public static DateTimeOffset? NextChange(IReadOnlyList<FirewallRule> rules, DateTimeOffset now)
    {
        DateTimeOffset? next = null;
        void Consider(DateTimeOffset t) { if (t > now && (next is null || t < next)) next = t; }
        foreach (var r in rules.Where(r => r.Enabled))
        {
            if (r.ExpiresAt is { } e) Consider(e);
            if (r.Schedule is { } s)
            {
                var local = now.LocalDateTime;
                foreach (var t in new[] { s.From, s.To, TimeOnly.MinValue })
                    for (int d = 0; d < 2; d++) Consider(new DateTimeOffset(local.Date.AddDays(d).Add(t.ToTimeSpan())));
            }
        }
        return next;
    }

    public void EngageKillSwitch(KillSwitchPlan plan) => Swap(FilterGroup.KillSwitch, FilterCompiler.KillSwitch(plan));
    public void ReleaseKillSwitch() => Swap(FilterGroup.KillSwitch, []);
    public void SetDnsLeakGuard(string? allowedApp) => Swap(FilterGroup.DnsGuard, allowedApp is null ? [] : FilterCompiler.DnsGuard(allowedApp));
    public void SetIpv6Block(bool enabled) => Swap(FilterGroup.Ipv6Block, enabled ? FilterCompiler.Ipv6Block() : []);

    public void SetIpv6BlockFor(IReadOnlyList<string>? apps) => Swap(FilterGroup.AppIpv6Block, FilterCompiler.Ipv6BlockFor(apps));
    public void SetQuotaBlock(IReadOnlyList<string>? apps) => Swap(FilterGroup.Quota, FilterCompiler.QuotaBlock(apps));
    public void SetLock(bool on) => Swap(FilterGroup.Lock, on ? FilterCompiler.Lock() : []);
    public bool Locked { get { lock (_gate) return _active[FilterGroup.Lock].Count > 0; } }
    public void SetIncomingBlock(bool on) => Swap(FilterGroup.Incoming, on ? FilterCompiler.Incoming() : []);
    public void SetAddresses(IReadOnlyList<AddressBlock> blocks, IReadOnlyList<string> allowed) => Swap(FilterGroup.Addresses, FilterCompiler.Addresses(blocks, allowed));
    public void SetVpnOnly(IReadOnlyList<VpnOnlyRule> rules) => Swap(FilterGroup.VpnOnly, FilterCompiler.VpnOnly(rules));

    void OnDrop(DropEvent e)
    {
        BlockedConnection? report = null;
        lock (_gate)
        {
            FilterSpec? spec = null;
            foreach (var g in _active.Values) if (g.TryGetValue(e.FilterId, out spec)) break;
            if (spec is null) return; // Dropped by Windows Firewall or another product, not by NEXUS.
            _blocked++;
            var now = time.GetUtcNow();
            var key = (e.AppPath, e.Remote.ToString(), e.RemotePort);
            // Applications retry quickly; one log line per target every 10 s is enough.
            if (_recent.TryGetValue(key, out var last) && now - last < TimeSpan.FromSeconds(10)) return;
            if (_recent.Count > 2000) _recent.Clear();
            _recent[key] = now;
            report = new BlockedConnection(now, e.AppPath, key.Item2, e.RemotePort, e.Protocol switch { 6 => "TCP", 17 => "UDP", 1 or 58 => "ICMP", var p => $"IP {p}" }, spec.Name);
        }
        Blocked?.Invoke(report);
    }

    public void Dispose() { _timer?.Dispose(); lock (_gate) { _wfp?.Dispose(); _wfp = null; } }
}
