using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

public sealed record AppUsageRow(string? Path, string Name, long Down, long Up, double Percent) { public long Total => Down + Up; }
public sealed record NamedDay(int Number, string Name) { public override string ToString() => Name; }

/// <summary>Speeds and amounts typed by the user. Both 1.5 and 1,5 are accepted.</summary>
static class Input
{
    public static double? Number(string text, string error)
    {
        text = text.Trim().Replace(',', '.').Replace('٫', '.');
        if (text.Length == 0) return null;
        // Arabic keyboards type Arabic digits.
        text = string.Concat(text.Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c));
        return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 1e9 ? v : throw new NexusException(Loc.T(error));
    }
    public static long? Mbit(string text) => Number(text, "Enter a speed in Mbit/s, for example 5 or 0.5.") is { } v ? (long)(v * 1e6) : null;
    public static string Text(double? v) => v is { } x ? x.ToString("0.###", CultureInfo.InvariantCulture) : "";
}

public sealed partial class UsageVm : PageVm
{
    public ObservableCollection<Row<AppUsageRow>> Apps { get; } = [];
    public ObservableCollection<Row<QuotaStatus>> Quotas { get; } = [];
    public QuotaPeriod[] Periods { get; } = Enum.GetValues<QuotaPeriod>();
    public QuotaDirection[] Directions { get; } = Enum.GetValues<QuotaDirection>();
    public QuotaAction[] Actions { get; } = Enum.GetValues<QuotaAction>();
    public TrafficTarget[] Targets { get; } = [TrafficTarget.Device, TrafficTarget.Application, TrafficTarget.Folder];
    public NamedDay[] WeekDays { get; } = [.. Enumerable.Range(0, 7).Select(i => new NamedDay((i + 6) % 7, CultureInfo.GetCultureInfo(Loc.IsArabic ? "ar-EG" : "en-US").DateTimeFormat.GetDayName((DayOfWeek)((i + 6) % 7))))];
    public int[] MonthDays { get; } = [.. Enumerable.Range(1, 28)];

    [ObservableProperty] QuotaPeriod _period = QuotaPeriod.Month;
    [ObservableProperty] int _offset;
    [ObservableProperty] UsageReport? _report;
    [ObservableProperty] IReadOnlyList<BarItem>? _chart;
    [ObservableProperty] string _range = "", _chartTitle = "", _since = "";
    /// <summary>What the running period will have used at its end, at the present rate. Null when nothing can be said yet.</summary>
    [ObservableProperty] long? _forecast;
    [ObservableProperty] Row<AppUsageRow>? _selectedApp;
    [ObservableProperty] Row<QuotaStatus>? _selectedQuota;

    [ObservableProperty] TrafficTarget _target;
    [ObservableProperty] string _path = "", _limit = "", _slow = "1";
    [ObservableProperty] QuotaPeriod _newPeriod = QuotaPeriod.Month;
    [ObservableProperty] QuotaDirection _direction;
    [ObservableProperty] QuotaAction _action;
    [ObservableProperty] int _monthDay = 1;
    [ObservableProperty] NamedDay _weekDay;
    bool _filling;
    DateTime _next;

    public UsageVm(ShellVm s) : base(s, "Data Usage", "\uE9F9") => _weekDay = WeekDays[0];

    public bool CanGoForward => Offset < 0;
    partial void OnOffsetChanged(int value) => OnPropertyChanged(nameof(CanGoForward));
    partial void OnPeriodChanged(QuotaPeriod value) { if (_jumping) return; Offset = 0; _ = Run(LoadAsync); }
    partial void OnSelectedAppChanged(Row<AppUsageRow>? value) { if (!_filling) _ = Run(LoadAsync); }

    public override async Task LoadAsync()
    {
        Quotas.Sync(await Api.GetAsync<List<QuotaStatus>>("quotas"), q => q.Policy.Id);
        var app = SelectedApp?.Data;
        var r = await Api.GetAsync<UsageReport>("usage.report", new UsageReportRequest(Period, Offset, Period == QuotaPeriod.Week ? 6 : 1, app?.Path));
        long total = Math.Max(1, r.Down + r.Up);
        _filling = true; // Replacing the rows must not count as a new selection.
        try { Apps.Sync(r.Apps.Select(a => new AppUsageRow(a.App, a.App.Contains('\\') ? System.IO.Path.GetFileNameWithoutExtension(a.App) : Loc.T(a.App), a.Down, a.Up, (a.Down + a.Up) * 100.0 / total)), a => a.Path!); }
        finally { _filling = false; }
        Report = r;
        var c = CultureInfo.InvariantCulture;
        DateTime from = r.From.LocalDateTime, last = r.To.LocalDateTime.AddDays(-1);
        Range = Period == QuotaPeriod.Day ? from.ToString("yyyy-MM-dd", c) : $"{from.ToString("yyyy-MM-dd", c)} – {last.ToString("yyyy-MM-dd", c)}";
        ChartTitle = $"{Loc.T(Period == QuotaPeriod.Day ? "Per hour" : "Per day")} · {app?.Name ?? Loc.T("All programs")}";
        Since = r.DataSince is not { } since ? Loc.T("Nothing is recorded yet.") : since > r.From ? Loc.T("Recorded since {0}. Anything earlier is unknown.").Replace("{0}", since.LocalDateTime.ToString("yyyy-MM-dd HH:mm", c)) : "";
        Chart = Bars(r, Period);
        Forecast = Period == QuotaPeriod.Day || Offset < 0 ? null : UsageForecast.Total(r.Down + r.Up, r.From, r.To, r.DataSince, DateTimeOffset.Now);
        if (Back == 0) await SheetAsync(); // Older sheets do not change.
        _next = DateTime.UtcNow.AddSeconds(15);
    }
    public override Task TickAsync() => DateTime.UtcNow < _next || Offset < 0 ? Task.CompletedTask : LoadAsync();

    static List<BarItem> Bars(UsageReport r, QuotaPeriod p)
    {
        var c = CultureInfo.InvariantCulture;
        bool hours = p == QuotaPeriod.Day;
        DateTime Slot(DateTimeOffset t) { var l = t.LocalDateTime; return hours ? l.Date.AddHours(l.Hour) : l.Date; }
        var data = r.Points.GroupBy(x => Slot(x.Hour)).ToDictionary(g => g.Key, g => (Down: g.Sum(x => x.Down), Up: g.Sum(x => x.Up)));
        var first = r.DataSince is { } s ? Slot(s) : DateTime.MaxValue;
        var now = Slot(DateTimeOffset.Now);
        var list = new List<BarItem>();
        for (var t = Slot(r.From); t < r.To.LocalDateTime; t = hours ? t.AddHours(1) : t.AddDays(1))
        {
            var v = data.GetValueOrDefault(t);
            list.Add(new BarItem(t.ToString(hours ? "HH" : "MM-dd", c), t.ToString(hours ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", c), v.Down, v.Up, t >= first && t <= now));
        }
        return list;
    }

    [RelayCommand] Task Older() => Run(async () => { Offset--; await LoadAsync(); });
    [RelayCommand] Task Newer() => Run(async () => { if (Offset < 0) Offset++; await LoadAsync(); });
    [RelayCommand] void AllApps() => SelectedApp = null;
    [RelayCommand] void Export()
    {
        if (Report is null) return;
        if (Ui.ExportCsv($"data-usage-{Report.From.LocalDateTime:yyyyMMdd}", ["Program", "Path", "Downloaded bytes", "Uploaded bytes", "From", "To"], Report.Apps.Select(a => new object?[] { System.IO.Path.GetFileName(a.App), a.App, a.Down, a.Up, Report.From, Report.To }))) Info = Loc.T("Exported.");
    }

    [RelayCommand] void Pick() { if ((Target == TrafficTarget.Folder ? PickFolder() : PickExe()) is not { } p) return; Path = p; if (Target == TrafficTarget.Device) Target = TrafficTarget.Application; }
    [RelayCommand] Task Add() => Run(async () =>
    {
        double gb = Input.Number(Limit, "Enter the allowance in GB, for example 50 or 0.5.") ?? throw new NexusException(Loc.T("Enter the allowance in GB, for example 50 or 0.5."));
        var q = new QuotaPolicy
        {
            Name = Target == TrafficTarget.Device ? Loc.T("This PC") : System.IO.Path.GetFileName(Path.TrimEnd('\\')), Target = Target, Path = Target == TrafficTarget.Device ? null : Path.Trim(), LimitBytes = (long)(gb * (1L << 30)), Direction = Direction,
            Period = NewPeriod, ResetDay = NewPeriod == QuotaPeriod.Week ? WeekDay.Number : MonthDay, Action = Action, SlowBps = Action == QuotaAction.Slow ? Input.Mbit(Slow) ?? 1_000_000 : 1_000_000,
        };
        if (q.Validate() is { } err) throw new NexusException(Loc.T(err));
        if (Action == QuotaAction.Block && !await Preview(Target == TrafficTarget.Device ? "quota.device" : "quota.program", false, $"{q.Name}: {Ui.Bytes(q.LimitBytes)}")) throw new OperationCanceledException();
        await Api.DoAsync("quota.save", q);
        (Limit, Path) = ("", "");
        await LoadAsync();
    }, "The allowance is active.");
    Task Change(Func<QuotaPolicy, Task> f) => Run(async () => { if (SelectedQuota is null) throw new NexusException(Loc.T("Select an allowance first.")); await f(SelectedQuota.Data.Policy); await LoadAsync(); });
    [RelayCommand] Task Except(string minutes) => Change(q => Api.DoAsync("quota.exception", new QuotaExceptionRequest(q.Id, int.Parse(minutes, CultureInfo.InvariantCulture))));
    [RelayCommand] Task Toggle() => Change(q => Api.DoAsync("quota.save", q with { Enabled = !q.Enabled }));
    [RelayCommand] Task Delete() => Change(q => Api.DoAsync("quota.delete", new IdRequest(q.Id)));
}
