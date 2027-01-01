using System.Globalization;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Engine.Monitoring;

namespace Nexus.Service;

/// <summary>Stores what every program transfers and enforces the local data allowances.</summary>
public sealed class UsageModule(NexusCore core, MonitoringEngine monitor, FirewallEngine firewall, TrafficModule traffic, IRepository repo, INotifier notifier, TimeProvider time, ILogger<UsageModule> log) : IServiceModule
{
    const string Kind = "quota", StateKind = "quota-state";
    readonly object _gate = new();
    List<QuotaPolicy> _quotas = [];
    Dictionary<Guid, QuotaState> _states = [];
    /// <summary>Totals since the start of each period in use, so that a month is read from disk only once.</summary>
    readonly Dictionary<DateTimeOffset, Dictionary<string, (long Down, long Up)>> _totals = [];
    IReadOnlyList<QuotaStatus> _status = [];
    DateTimeOffset _next;
    string _blocked = "";
    string? _warned;

    public IReadOnlyList<QuotaStatus> Status => _status;

    public void Register(IpcMethods m)
    {
        m.ReadArg<UsageReportRequest>("usage.report", Report);
        m.Read("quotas", () => _status);
        m.Do<QuotaPolicy>("quota.save", Save);
        m.Do<IdRequest>("quota.delete", r => Delete(r.Id));
        m.Do<QuotaExceptionRequest>("quota.exception", Except);
        m.ReadArg<UsageDaysRequest>("usage.days", Days);
        m.Do<UsageImportRequest>("usage.import", Import);
        m.Act("usage.forget", _ => { Forget(); return Task.FromResult<object?>(null); });
    }

    public Task StartAsync(CancellationToken ct)
    {
        core.Today = () => monitor.HasEtw ? Today() : null;
        _imported = repo.LoadAll<ImportedHistory>(ImportKind).FirstOrDefault()?.Days ?? [];
        _quotas = [.. repo.LoadAll<QuotaPolicy>(Kind).Where(q => q.Validate() is null)];
        _states = repo.LoadAll<QuotaState>(StateKind).ToDictionary(s => s.Id);
        Evaluate(time.GetUtcNow());
        return Task.CompletedTask;
    }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now < _next) return Task.CompletedTask;
        _next = now.AddSeconds(_quotas.Count > 0 ? 5 : 10);
        Store(now);
        Evaluate(now);
        return Task.CompletedTask;
    }

    public void Stop() => Store(time.GetUtcNow());

    public IEnumerable<FeatureStatus> Features()
    {
        yield return !monitor.HasEtw ? new("usage", FeatureState.Error, monitor.EtwError)
            : _status.Any(s => s.NotEnforced) ? new("usage", FeatureState.Error, "A data allowance could not be applied.")
            : _status.FirstOrDefault(s => s.Policy.Enabled && s.Reached) is { } over ? new("usage", FeatureState.Attention, "Data allowance used up") : new("usage", FeatureState.Active);
    }

    void Store(DateTimeOffset now)
    {
        var items = monitor.DrainUsage();
        if (items.Count == 0) return;
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset);
        lock (_gate)
        {
            repo.AddAppUsage(hour, items);
            if (_today is { } t0 && t0.Day == Midnight(now)) _today = (t0.Day, t0.Down + items.Sum(i => i.Down), t0.Up + items.Sum(i => i.Up));
            foreach (var t in _totals.Values)
                foreach (var i in items) t[i.App] = t.TryGetValue(i.App, out var v) ? (v.Down + i.Down, v.Up + i.Up) : (i.Down, i.Up);
        }
    }

    (long Down, long Up) Used(QuotaPolicy q, DateTimeOffset start)
    {
        if (!_totals.TryGetValue(start, out var t))
        {
            _totals[start] = t = new(StringComparer.OrdinalIgnoreCase);
            foreach (var a in repo.QueryAppUsage(start, DateTimeOffset.MaxValue.AddDays(-1))) t[a.App] = t.TryGetValue(a.App, out var v) ? (v.Down + a.Down, v.Up + a.Up) : (a.Down, a.Up);
        }
        long down = 0, up = 0;
        foreach (var (app, v) in t) if (q.Matches(app)) { down += v.Down; up += v.Up; }
        return (down, up);
    }

    void Evaluate(DateTimeOffset now)
    {
        lock (_gate)
        {
            var list = new List<QuotaStatus>();
            var starts = new HashSet<DateTimeOffset>();
            foreach (var q in _quotas)
            {
                var start = QuotaCalendar.Window(q.Period, q.ResetDay, now, TimeZoneInfo.Local).Start;
                starts.Add(start);
                var (down, up) = Used(q, start);
                var (status, state, step) = QuotaEvaluator.Evaluate(q, q.Count(down, up), _states.GetValueOrDefault(q.Id), now, TimeZoneInfo.Local);
                if (!q.Enabled) { list.Add(status with { ActiveAction = null }); continue; }
                list.Add(status);
                if (_states.GetValueOrDefault(q.Id) != state) { _states[q.Id] = state; repo.Upsert(StateKind, q.Id.ToString(), state); }
                if (step is { } s) Warn(status, s);
            }
            foreach (var old in _totals.Keys.Where(k => !starts.Contains(k)).ToList()) _totals.Remove(old);
            bool blocks = Enforce(list);
            // Never show a program as blocked or slowed down when it is not.
            _status = [.. list.Select(s => s.ActiveAction switch
            {
                QuotaAction.Block when !blocks => s with { ActiveAction = null, NotEnforced = true },
                QuotaAction.Slow when !traffic.Enforcing => s with { ActiveAction = null, NotEnforced = true },
                _ => s,
            })];
        }
    }

    void Warn(QuotaStatus s, int step)
    {
        string text = $"{s.Policy.Name}: {Size(s.Used)} of {Size(s.Policy.LimitBytes)}";
        notifier.Publish(step >= 100 ? NotificationKind.QuotaReached : NotificationKind.QuotaWarning, step >= 100 ? "Data allowance used up" : $"{step}% of the data allowance used", text, s.Policy.Id.ToString());
        repo.AddAudit("Data allowance", $"{step}% · {text}");
    }

    static string Size(long b) => b >= 1L << 30 ? (b / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB" : (b / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB";

    /// <summary>Returns false when the block could not be set.</summary>
    bool Enforce(List<QuotaStatus> list)
    {
        traffic.SetSource(PolicySource.Quota, [.. list.Where(s => s.ActiveAction == QuotaAction.Slow).Select(s => new TrafficPolicy
        {
            Id = s.Policy.Id, Name = s.Policy.Name, Target = s.Policy.Target, Path = s.Policy.Path, Source = PolicySource.Quota, Reason = "Data allowance used up", CreatedAt = s.PeriodStart,
            DownBps = s.Policy.Direction == QuotaDirection.Upload ? null : s.Policy.SlowBps, UpBps = s.Policy.Direction == QuotaDirection.Download ? null : s.Policy.SlowBps,
        })]);
        var block = list.Where(s => s.ActiveAction == QuotaAction.Block).Select(s => s.Policy).ToList();
        IReadOnlyList<string>? apps = block.Any(q => q.Target == TrafficTarget.Device) ? null
            : [.. block.SelectMany(q => q.Target == TrafficTarget.Application ? [q.Path!] : traffic.Programs(q.Path!)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        var key = apps is null ? "*" : TrafficModule.Present(apps);
        if (key == _blocked) return true;
        try { firewall.SetQuotaBlock(apps); _blocked = key; return true; }
        catch (NexusException e) { if (_warned != e.Message) log.LogWarning("Data allowance could not be enforced: {Reason}", _warned = e.Message); return false; }
    }

    void Save(QuotaPolicy q)
    {
        if (q.Validate() is { } err) throw new NexusException(err);
        if (q.Action == QuotaAction.Slow && !traffic.Enforcing) throw new NexusException("Slowing down needs Traffic Management. Turn it on first, or choose another action.");
        lock (_gate)
        {
            if (_quotas.Count >= 100) throw new NexusException("At most 100 data allowances are supported.");
            _quotas = [.. _quotas.Where(x => x.Id != q.Id), q];
            repo.Upsert(Kind, q.Id.ToString(), q);
        }
        repo.AddAudit("Data allowance", $"{q.Name}: {Size(q.LimitBytes)}, {q.Action}");
        Evaluate(time.GetUtcNow());
    }

    void Delete(Guid id)
    {
        lock (_gate)
        {
            if (_quotas.FirstOrDefault(x => x.Id == id) is not { } q) return;
            _quotas = [.. _quotas.Where(x => x.Id != id)];
            _states.Remove(id);
            repo.Delete(Kind, id.ToString());
            repo.Delete(StateKind, id.ToString());
            repo.AddAudit("Data allowance", $"Removed: {q.Name}");
        }
        Evaluate(time.GetUtcNow());
    }

    void Except(QuotaExceptionRequest r)
    {
        lock (_gate)
        {
            if (_quotas.FirstOrDefault(x => x.Id == r.Id) is not { } q) throw new NexusException("This rule no longer exists.");
            var next = q with { ExceptionUntil = r.Minutes <= 0 ? null : time.GetUtcNow().AddMinutes(Math.Min(r.Minutes, 7 * 1440)) };
            _quotas = [.. _quotas.Where(x => x.Id != r.Id), next];
            repo.Upsert(Kind, next.Id.ToString(), next);
            repo.AddAudit("Data allowance", next.ExceptionUntil is { } u ? $"Exception: {q.Name} until {u.LocalDateTime:g}" : $"Exception ended: {q.Name}");
        }
        Evaluate(time.GetUtcNow());
    }

    (DateTimeOffset Day, long Down, long Up)? _today;
    static DateTimeOffset Midnight(DateTimeOffset now) => QuotaCalendar.Window(QuotaPeriod.Day, 1, now, TimeZoneInfo.Local).Start;
    /// <summary>Read from disk once a day, then counted on.</summary>
    (long Down, long Up) Today()
    {
        lock (_gate)
        {
            var day = Midnight(time.GetUtcNow());
            if (_today?.Day != day) { var all = repo.QueryAppUsage(day, DateTimeOffset.MaxValue.AddDays(-1)); _today = (day, all.Sum(a => a.Down), all.Sum(a => a.Up)); }
            return (_today!.Value.Down, _today.Value.Up);
        }
    }

    // ---- Days, with the history of another program -------------------------------------------------------------------

    public sealed record ImportedHistory(IReadOnlyList<UsageDay> Days);
    const string ImportKind = "imported-usage";
    IReadOnlyList<UsageDay> _imported = [];

    public UsageDaysReport Days(UsageDaysRequest r)
    {
        if (r.To < r.From || r.To.DayNumber - r.From.DayNumber > 400 || r.From.Year < 1990 || r.To.Year > 2200) throw new NexusException("The period is not valid.");
        Store(time.GetUtcNow());
        static DateTimeOffset At(DateOnly d) { var t = d.ToDateTime(TimeOnly.MinValue); return new(t, TimeZoneInfo.Local.GetUtcOffset(t)); }
        static DateOnly Local(DateTimeOffset t) => DateOnly.FromDateTime(t.LocalDateTime);
        var own = repo.QueryAppUsageByHour(At(r.From), At(r.To.AddDays(1)), null).GroupBy(p => Local(p.Hour)).Select(g => new UsageDay(g.Key, g.Sum(x => x.Down), g.Sum(x => x.Up)));
        DateOnly? first = repo.FirstAppUsage() is { } f ? Local(f) : null;
        var old = _imported;
        return new UsageDaysReport
        {
            Days = UsageCalendar.Merge(own, old.Where(d => d.Day >= r.From && d.Day <= r.To), first), Imported = old.Count,
            FirstDay = old.Count > 0 && (first is null || old[0].Day < first) ? old[0].Day : first,
        };
    }

    void Import(UsageImportRequest r)
    {
        if (UsageCalendar.Validate(r.Days, DateOnly.FromDateTime(time.GetLocalNow().DateTime)) is { } err) throw new NexusException(err);
        lock (_gate)
        {
            var all = _imported.ToDictionary(d => d.Day);
            foreach (var d in r.Days) all[d.Day] = d with { Imported = true };
            if (all.Count > UsageCalendar.MaxImported) throw new NexusException("The file holds too many days.");
            var next = new ImportedHistory([.. all.Values.OrderBy(d => d.Day)]);
            repo.Upsert(ImportKind, "days", next);
            _imported = next.Days;
        }
        repo.AddAudit("Usage history", $"Imported: {r.Days.Count} days");
    }

    void Forget()
    {
        lock (_gate) { repo.Delete(ImportKind, "days"); _imported = []; }
        repo.AddAudit("Usage history", "Imported days removed");
    }

    public UsageReport Report(UsageReportRequest r)
    {
        if (r.Offset is < -400 or > 0 || r.ResetDay is < 0 or > 28) throw new NexusException("The period is not valid.");
        Store(time.GetUtcNow());
        var zone = TimeZoneInfo.Local;
        var (from, to) = QuotaCalendar.Window(r.Period, r.ResetDay, time.GetUtcNow(), zone);
        for (int i = 0; i > r.Offset; i--) (from, to) = QuotaCalendar.Window(r.Period, r.ResetDay, from.AddHours(-1), zone);
        var apps = repo.QueryAppUsage(from, to);
        var points = repo.QueryAppUsageByHour(from, to, r.App);
        if (r.Period != QuotaPeriod.Day)
            points = [.. points.GroupBy(p => TimeZoneInfo.ConvertTime(p.Hour, zone).Date).Select(g => new UsageBucket(new DateTimeOffset(g.Key.AddHours(12), zone.GetUtcOffset(g.Key.AddHours(12))), g.Sum(x => x.Down), g.Sum(x => x.Up)))];
        return new UsageReport { From = from, To = to, Down = apps.Sum(a => a.Down), Up = apps.Sum(a => a.Up), Apps = [.. apps.Take(200)], Points = points, DataSince = repo.FirstAppUsage() };
    }
}
