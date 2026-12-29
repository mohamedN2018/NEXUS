using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;

namespace Nexus.Service;

/// <summary>
/// Owns every bandwidth policy. The user's policies are stored; quotas, gaming and automation hand in theirs with
/// <see cref="SetSource"/> and the arbiter decides which apply.
/// </summary>
public sealed class TrafficModule(NexusCore core, TunnelManager tunnel, FirewallEngine firewall, MonitoringEngine monitor, IRepository repo, TimeProvider time, ILogger<TrafficModule> log) : IServiceModule
{
    const string Kind = "traffic";
    readonly object _gate = new();
    readonly ConcurrentDictionary<PolicySource, IReadOnlyList<TrafficPolicy>> _sources = new();
    IReadOnlyDictionary<Guid, PolicyUsage> _usage = new Dictionary<Guid, PolicyUsage>();
    Dictionary<Guid, long> _delayed = [];
    HashSet<Guid> _limiting = [];
    string _ipv6 = "";
    string? _error;
    double _peakDown, _peakUp;
    DateTimeOffset _peakSaved;

    sealed record Peak(double Down, double Up);

    public IReadOnlyList<TrafficPolicy> Policies => [.. _sources.OrderBy(s => s.Key).SelectMany(s => s.Value)];
    public bool Enforcing => core.Settings.TrafficControl && tunnel.EngineRunning;

    /// <summary>Speed of the line as entered, or else the fastest speed seen on it, once that says something about the line.</summary>
    public (double? Down, double? Up) Line => ((double?)core.Settings.LinkDownBps ?? (_peakDown > 5e6 ? (double?)_peakDown : null), (double?)core.Settings.LinkUpBps ?? (_peakUp > 1e6 ? (double?)_peakUp : null));

    public void Register(IpcMethods m)
    {
        m.Read("traffic", Status);
        m.Act<EnableRequest>("traffic.enable", async (r, ct) => { await EnableAsync(r.Enabled, ct); return null; });
        m.Do<TrafficPolicy>("traffic.save", Save);
        m.Do<IdRequest>("traffic.delete", r => Delete(r.Id));
        m.Do<BoostRequest>("traffic.boost", Boost);
        m.Act<LinkSpeedRequest>("traffic.link", async (r, ct) => { await core.UpdateSettingsAsync(s => s with { LinkDownBps = r.DownBps, LinkUpBps = r.UpBps }, ct); Apply(); return null; });
        m.Act<VpnOnlyRequest>("vpnonly.set", async (r, ct) => { await SetVpnOnlyAsync(r, ct); return null; });
    }

    public Task StartAsync(CancellationToken ct)
    {
        _sources[PolicySource.User] = [.. repo.LoadAll<TrafficPolicy>(Kind)];
        if (repo.LoadAll<Peak>("traffic-peak").FirstOrDefault() is { } p) (_peakDown, _peakUp) = (p.Down, p.Up);
        Apply();
        return Task.CompletedTask;
    }

    async Task EnableAsync(bool on, CancellationToken ct)
    {
        if (on == core.Settings.TrafficControl) return;
        if (core.RunningGame?.Invoke() is not null) throw new NexusException(NexusCore.GameRuns);
        await core.UpdateSettingsAsync(s => s with { TrafficControl = on }, ct);
        repo.AddAudit("Traffic Management", on ? "Turned on" : "Turned off");
        Apply();
    }

    void Save(TrafficPolicy p)
    {
        p = p with { Source = PolicySource.User, Reason = null, Except = [], Hosts = [.. (p.Hosts ?? []).Select(h => h.Trim().ToLowerInvariant()).Distinct()], Addresses = [.. (p.Addresses ?? []).Select(a => a.Trim()).Distinct()], Ports = string.IsNullOrWhiteSpace(p.Ports) ? null : p.Ports.Trim() };
        if (p.Target == TrafficTarget.Background) throw new NexusException("Choose this PC, a program or a folder.");
        if (p.Validate() is { } err) throw new NexusException(err);
        if (p.Path is { } path && path.StartsWith(AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new NexusException("NEXUS cannot limit itself.");
        lock (_gate)
        {
            var now = _sources[PolicySource.User];
            if (now.Count >= 500) throw new NexusException("At most 500 speed rules are supported.");
            // One rule for the same traffic: two limits on the same program would be confusing.
            var replaced = now.Where(x => x.Id != p.Id && x.SameTraffic(p)).ToList();
            _sources[PolicySource.User] = [.. now.Where(x => x.Id != p.Id).Except(replaced), p];
            foreach (var r in replaced) repo.Delete(Kind, r.Id.ToString());
            repo.Upsert(Kind, p.Id.ToString(), p);
        }
        repo.AddAudit("Speed rule", p.Name);
        Apply();
    }

    /// <summary>Turns stored rules on or off for a mode. Returns the ones that changed.</summary>
    internal IReadOnlyList<Guid> SetEnabled(IReadOnlyList<Guid> ids, bool on)
    {
        List<TrafficPolicy> changed;
        lock (_gate)
        {
            changed = [.. _sources[PolicySource.User].Where(p => ids.Contains(p.Id) && p.Enabled != on).Select(p => p with { Enabled = on })];
            if (changed.Count == 0) return [];
            _sources[PolicySource.User] = [.. _sources[PolicySource.User].Select(p => changed.FirstOrDefault(c => c.Id == p.Id) ?? p)];
            foreach (var p in changed) repo.Upsert(Kind, p.Id.ToString(), p);
        }
        Apply();
        return [.. changed.Select(p => p.Id)];
    }

    void Delete(Guid id)
    {
        lock (_gate)
        {
            if (_sources[PolicySource.User].FirstOrDefault(x => x.Id == id) is not { } p) return;
            _sources[PolicySource.User] = [.. _sources[PolicySource.User].Where(x => x.Id != id)];
            repo.Delete(Kind, id.ToString());
            repo.AddAudit("Speed rule", $"Removed: {p.Name}");
        }
        Apply();
    }

    void Boost(BoostRequest r)
    {
        lock (_gate)
        {
            if (_sources[PolicySource.User].FirstOrDefault(x => x.Id == r.Id) is not { } p) throw new NexusException("This rule no longer exists.");
            var next = p with { BoostUntil = r.Minutes <= 0 ? null : time.GetUtcNow().AddMinutes(Math.Min(r.Minutes, 1440)) };
            _sources[PolicySource.User] = [.. _sources[PolicySource.User].Select(x => x.Id == r.Id ? next : x)];
            repo.Upsert(Kind, next.Id.ToString(), next);
            repo.AddAudit("Speed rule", next.BoostUntil is { } u ? $"Boost: {p.Name} until {u.LocalDateTime:g}" : $"Boost ended: {p.Name}");
        }
        Apply();
    }

    async Task SetVpnOnlyAsync(VpnOnlyRequest r, CancellationToken ct)
    {
        if (!AppPath.IsLocal(r.ApplicationPath) || (r.Enabled && !File.Exists(r.ApplicationPath))) throw new NexusException("The application file was not found.");
        await core.UpdateSettingsAsync(s =>
        {
            var apps = s.VpnOnlyApps.Where(a => !a.Equals(r.ApplicationPath, StringComparison.OrdinalIgnoreCase));
            return s with { VpnOnlyApps = r.Enabled ? [.. apps, r.ApplicationPath] : [.. apps] };
        }, ct);
        repo.AddAudit("VPN-only program", $"{Path.GetFileName(r.ApplicationPath)}: {(r.Enabled ? "on" : "off")}");
    }

    /// <summary>Replaces everything one automatic source wants. An empty list withdraws it.</summary>
    public void SetSource(PolicySource source, IReadOnlyList<TrafficPolicy> policies)
    {
        if (source == PolicySource.User) throw new ArgumentException("User policies are saved, not set.", nameof(source));
        if (_sources.TryGetValue(source, out var old) && old.SequenceEqual(policies)) return;
        _sources[source] = [.. policies.Select(p => p with { Source = source })];
        Apply();
    }

    /// <summary>Called from several threads. Each one reads and applies in one step, or an older state could win.</summary>
    readonly Lock _applying = new();
    public void Apply()
    {
        lock (_applying)
        {
            var s = core.Settings;
            // Without the master switch the engine may still run for routing rules, and then it must not slow anything down.
            if (s.TrafficControl) tunnel.Shaper.Update(Policies, s.LinkDownBps, s.LinkUpBps);
            else tunnel.Shaper.Update([], null, null);
            ApplyIpv6();
        }
    }

    /// <summary>The engine carries IPv4 only, so a limited program must not have IPv6 as a way around the limit.</summary>
    void ApplyIpv6() { lock (_applying) ApplyIpv6Locked(); }
    void ApplyIpv6Locked()
    {
        var now = time.GetUtcNow();
        IReadOnlyList<string>? apps = [];
        if (Enforcing)
        {
            var limits = Policies.Where(p => p.IsEffective(now) && !p.Boosted(now) && p.Limits && p.Addresses.Count == 0).ToList(); // A rule for IPv4 addresses has no way around it.
            if (limits.Any(p => p.Target is TrafficTarget.Device or TrafficTarget.Background)) apps = null;
            else apps = [.. limits.SelectMany(p => p.Target == TrafficTarget.Application ? [p.Path!] : Programs(p.Path!)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        }
        var key = apps is null ? "*" : Present(apps);
        if (key == _ipv6) return;
        try { firewall.SetIpv6BlockFor(apps); _ipv6 = key; _error = null; }
        catch (NexusException e) { _error = e.Message; log.LogWarning("IPv6 filter for speed limits failed: {Reason}", e.Message); }
    }

    /// <summary>Program files in a folder, both seen on the network and found on disk.</summary>
    public IEnumerable<string> Programs(string folder)
    {
        var seen = monitor.Applications().Select(a => a.ExecutablePath).OfType<string>().Where(a => AppPath.InFolder(folder, a));
        IEnumerable<string> files = [];
        try { files = Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Take(200).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return seen.Concat(files);
    }

    /// <summary>The programs, and whether their files are there. Windows cannot filter a missing file, so filters are renewed when it comes back.</summary>
    public static string Present(IEnumerable<string> apps) => string.Join('|', apps.Select(a => File.Exists(a) ? a : "?" + a));

    string _vpnOnlyFiles = "";
    DateTimeOffset _nextFiles;
    public void ApplyVpnOnly()
    {
        _vpnOnlyFiles = Present(core.Settings.VpnOnlyApps);
        try { firewall.SetVpnOnly([.. core.Settings.VpnOnlyApps.Select(a => new VpnOnlyRule(a, tunnel.TunnelInterfacesFor(a)))]); }
        catch (NexusException e) { _error = e.Message; log.LogWarning("VPN-only filter failed: {Reason}", e.Message); }
    }

    public void OnTunnelChanged() { ApplyVpnOnly(); ApplyIpv6(); }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        _peakDown = Math.Max(_peakDown, monitor.DownloadBps);
        _peakUp = Math.Max(_peakUp, monitor.UploadBps);
        if (now - _peakSaved > TimeSpan.FromMinutes(5)) { _peakSaved = now; repo.Upsert("traffic-peak", "current", new Peak(_peakDown, _peakUp)); }
        if (now >= _nextFiles) { _nextFiles = now.AddSeconds(5); if (Present(core.Settings.VpnOnlyApps) != _vpnOnlyFiles) ApplyVpnOnly(); }
        if (!Enforcing) { _usage = new Dictionary<Guid, PolicyUsage>(); _limiting = []; return Task.CompletedTask; }
        var usage = tunnel.Shaper.Usage().ToDictionary(u => u.Id);
        _limiting = [.. usage.Values.Where(u => _delayed.TryGetValue(u.Id, out var d) && u.DelayedBytes > d).Select(u => u.Id)];
        _delayed = usage.ToDictionary(u => u.Key, u => u.Value.DelayedBytes);
        _usage = usage;
        ApplyIpv6(); // Schedules start and end, and new programs appear in a folder.
        return Task.CompletedTask;
    }

    public IEnumerable<FeatureStatus> Features()
    {
        var s = core.Settings;
        yield return !s.TrafficControl ? new("traffic", FeatureState.Off)
            : !tunnel.EngineRunning || _error is not null ? new("traffic", FeatureState.Error, core.PendingReason ?? _error)
            : Policies.Count == 0 ? new("traffic", FeatureState.NeedsSetup) : new("traffic", FeatureState.Active);
    }

    public TrafficStatus Status()
    {
        var s = core.Settings;
        var now = time.GetUtcNow();
        return new TrafficStatus
        {
            Enabled = s.TrafficControl, EngineRunning = tunnel.EngineRunning, Error = s.TrafficControl && !tunnel.EngineRunning ? core.PendingReason ?? _error : _error, LinkDownBps = s.LinkDownBps, LinkUpBps = s.LinkUpBps,
            PeakDownBps = _peakDown > 0 ? (long)_peakDown : null, PeakUpBps = _peakUp > 0 ? (long)_peakUp : null, VpnOnlyApps = s.VpnOnlyApps, OfflineApps = [.. s.VpnOnlyApps.Where(a => tunnel.TunnelInterfacesFor(a).Count == 0)],
            Policies = [.. Policies.Select(p => new TrafficPolicyStatus(p, Enforcing && p.IsEffective(now), _usage.GetValueOrDefault(p.Id)?.DownBps ?? 0, _usage.GetValueOrDefault(p.Id)?.UpBps ?? 0, _limiting.Contains(p.Id), p.Boosted(now)))],
        };
    }
}
