using System.Net.NetworkInformation;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Engine.Security;

namespace Nexus.Service;

/// <summary>
/// Puts a mode for a situation in force and takes it back. Whatever the user changes while a mode is on stays: a value is
/// only taken back when it is still the one that the mode set.
/// </summary>
public sealed class SituationModule(NexusCore core, AskModule ask, SecurityModule security, TrafficModule traffic, FirewallEngine firewall, IRepository repo, TimeProvider time, ILogger<SituationModule> log) : IServiceModule
{
    const string SettingsKind = "situations", TraceKind = "situation-trace";

    /// <summary>What was there before the mode, and what the mode set. Stored, so that a restart does not lose the way back.</summary>
    public sealed record Trace
    {
        public Guid? Active { get; init; }
        public FirewallPolicy? PolicyBefore { get; init; }
        public FirewallPolicy? PolicySet { get; init; }
        public IReadOnlyList<string>? ListsBefore { get; init; }
        public IReadOnlyList<string>? ListsSet { get; init; }
        public IReadOnlyList<Guid> RulesOn { get; init; } = [];
    }

    readonly SemaphoreSlim _turn = new(1, 1);
    volatile SituationSettings _settings = new();
    Trace _trace = new();
    volatile SituationNow? _now;
    volatile IReadOnlyList<(string Name, NetworkKind Kind)> _networks = [];
    volatile bool _look = true;
    bool _incoming, _known;
    DateTimeOffset _nextLook, _retry;

    public void Register(IpcMethods m)
    {
        m.Read("situations", Status);
        m.Act<SituationSettings>("situations.save", async (s, ct) => { await SaveAsync(s with { Manual = _settings.Manual }, ct); return Status(); });
        m.Act<SituationRequest>("situations.set", async (r, ct) =>
        {
            if (r.Id is { } id && _settings.Modes.All(x => x.Id != id)) throw new NexusException("This mode no longer exists.");
            await SaveAsync(_settings with { Manual = r.Id }, ct);
            if (_now is { Error: { } e }) throw new NexusException(e);
            return Status();
        });
    }

    public Task StartAsync(CancellationToken ct)
    {
        if (repo.LoadAll<SituationSettings>(SettingsKind).FirstOrDefault() is { } s && s.Validate() is null) _settings = s;
        _trace = repo.LoadAll<Trace>(TraceKind).FirstOrDefault() ?? new();
        core.Situation = () => _now;
        core.Restoring += () => { _settings = _settings with { Automatic = false, Manual = null }; repo.Upsert(SettingsKind, "current", _settings); _ = Task.Run(() => EvaluateAsync(CancellationToken.None)); };
        NetworkChange.NetworkAddressChanged += (_, _) => _look = true;
        return Task.CompletedTask;
    }

    async Task SaveAsync(SituationSettings s, CancellationToken ct)
    {
        if (s.Validate() is { } err) throw new NexusException(err);
        if (s.Manual is { } m && s.Modes.All(x => x.Id != m)) s = s with { Manual = null };
        _settings = s;
        repo.Upsert(SettingsKind, "current", s);
        _retry = default;
        ReadNetworks();
        await EvaluateAsync(ct, always: true);
        core.PushSnapshot();
    }

    void ReadNetworks() { _networks = WindowsReader.Networks(); _known = true; }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_look || now >= _nextLook)
        {
            _look = false;
            _nextLook = now.AddSeconds(_settings.Automatic ? 15 : 120);
            _ = Task.Run(ReadNetworks, ct);
        }
        if (_known && now >= _retry) _ = Task.Run(async () => { try { await EvaluateAsync(ct); } catch (OperationCanceledException) { } }, ct);
        return Task.CompletedTask;
    }

    async Task EvaluateAsync(CancellationToken ct, bool always = false)
    {
        if (always) await _turn.WaitAsync(ct); else if (!await _turn.WaitAsync(0, ct)) return;
        try
        {
            var s = _settings;
            var (mode, reason) = SituationArbiter.Choose(s.Modes, s.Automatic, s.Manual, core.RunningGame?.Invoke() is not null, time.GetLocalNow().DateTime, _networks);
            if (!always && mode?.Id == _trace.Active && mode?.Id == _now?.Id && _now?.Error is null) { if (_now is { } n && n.Reason != reason) _now = n with { Reason = reason }; return; }
            var error = await SwitchAsync(mode, ct);
            _now = mode is null ? null : new(mode.Id, mode.Name, mode.Kind, reason, mode.Quiet, error);
            _retry = error is null ? default : time.GetUtcNow().AddSeconds(30);
        }
        finally { _turn.Release(); }
    }

    /// <summary>Each part on its own: a part that fails does not keep the others from working, and is told.</summary>
    async Task<string?> SwitchAsync(Situation? m, CancellationToken ct)
    {
        var old = _trace;
        var next = new Trace { Active = m?.Id };
        string? error = null;
        async Task Try(Func<Task> part) { try { await part(); } catch (NexusException e) { error ??= e.Message; log.LogWarning("A part of the mode is not in force: {Reason}", e.Message); } }

        var policy = core.Settings.FirewallPolicy;
        var policyBase = old.PolicySet == policy && old.PolicyBefore is { } pb ? pb : policy;
        if (m?.Policy is { } p) next = next with { PolicyBefore = policyBase, PolicySet = p };
        await Try(async () => { if ((m?.Policy ?? policyBase) is var want && want != policy) await ask.SetPolicyAsync(want, ct); });

        var lists = security.Lists;
        var listBase = old is { ListsSet: { } set, ListsBefore: { } lb } && set.ToHashSet().SetEquals(lists) ? lb : lists;
        if (m?.Privacy is { } level) next = next with { ListsBefore = listBase, ListsSet = PrivacyLevels.Lists(level) };
        await Try(() => { var want = next.ListsSet ?? listBase; if (!want.ToHashSet().SetEquals(lists)) security.SetLists(want); return Task.CompletedTask; });

        await Try(() => { bool on = m?.BlockIncoming == true; if (on != _incoming) { firewall.SetIncomingBlock(on); _incoming = on; } return Task.CompletedTask; });

        await Try(() =>
        {
            var wanted = m?.SpeedRules ?? [];
            traffic.SetEnabled([.. old.RulesOn.Except(wanted)], false);
            var on = traffic.SetEnabled(wanted, true);
            next = next with { RulesOn = [.. old.RulesOn.Intersect(wanted).Union(on)] };
            return Task.CompletedTask;
        });

        _trace = next;
        repo.Upsert(TraceKind, "current", next);
        if (m?.Id != old.Active) { repo.AddAudit("Mode", m?.Name ?? "none"); log.LogInformation("Mode for the situation: {Mode}", m?.Kind.ToString() ?? "none"); }
        return error;
    }

    SituationStatus Status() => new() { Settings = _settings, Now = _now, Networks = [.. _networks.Select(n => new NetworkName(n.Name, n.Kind))] };
}
