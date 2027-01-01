using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

// The calendar on the page Data Usage: every day of a month, or every month of a year, and the history of TrafficMonitor.
public sealed partial class UsageVm
{
    [ObservableProperty] bool _year;
    [ObservableProperty] MonthData? _month;
    [ObservableProperty] IReadOnlyList<BarItem>? _months;
    [ObservableProperty] string _sheet = "", _sheetNote = "";
    [ObservableProperty] long _sheetDown, _sheetUp;
    [ObservableProperty] int _imported;
    /// <summary>Months or years back from now.</summary>
    [ObservableProperty] int _back;
    [ObservableProperty] bool _canGoBack;
    public bool CanComeBack => Back > 0;
    partial void OnBackChanged(int value) => OnPropertyChanged(nameof(CanComeBack));
    partial void OnYearChanged(bool value) { Back = 0; _ = Run(SheetAsync); }

    async Task SheetAsync()
    {
        var c = CultureInfo.InvariantCulture;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var first = Year ? new DateOnly(today.Year, 1, 1).AddYears(-Back) : new DateOnly(today.Year, today.Month, 1).AddMonths(-Back);
        var last = (Year ? first.AddYears(1) : first.AddMonths(1)).AddDays(-1);
        var r = await Api.GetAsync<UsageDaysReport>("usage.days", new UsageDaysRequest(first, last));
        Sheet = first.ToString(Year ? "yyyy" : "yyyy-MM", c);
        (SheetDown, SheetUp, Imported) = (r.Days.Sum(d => d.Down), r.Days.Sum(d => d.Up), r.Imported);
        CanGoBack = r.FirstDay is { } f && first > f;
        bool mixed = r.Days.Any(d => d.Imported);
        SheetNote = r.Days.Count == 0 ? Loc.T("Nothing was recorded in this time.") : mixed ? Loc.T("Days with a dot were imported. They count the whole adapter, also the local network, so they can be higher than the days of NEXUS.") : "";
        if (!Year) { Month = new MonthData(first, r.Days.ToDictionary(d => d.Day), today); return; }
        var sums = r.Days.GroupBy(d => d.Day.Month).ToDictionary(g => g.Key, g => (Down: g.Sum(x => x.Down), Up: g.Sum(x => x.Up)));
        Months = [.. Enumerable.Range(1, 12).Select(m => new BarItem(m.ToString("00", c), $"{first.Year}-{m:00}", sums.GetValueOrDefault(m).Down, sums.GetValueOrDefault(m).Up, sums.ContainsKey(m)))];
    }

    [RelayCommand] Task SheetOlder() => Run(async () => { if (CanGoBack) Back++; await SheetAsync(); });
    [RelayCommand] Task SheetNewer() => Run(async () => { if (Back > 0) Back--; await SheetAsync(); });

    /// <summary>A click on a day shows its hours and its programs in the card above.</summary>
    [RelayCommand] Task ShowDay(DateOnly day) => Run(async () =>
    {
        int back = DateOnly.FromDateTime(DateTime.Now).DayNumber - day.DayNumber;
        if (back is < 0 or > 400) return;
        _filling = true;
        try { SelectedApp = null; } finally { _filling = false; }
        _jumping = true;
        try { Period = QuotaPeriod.Day; } finally { _jumping = false; }
        Offset = -back;
        await LoadAsync();
    });
    bool _jumping;

    [RelayCommand] Task ImportDays() => Run(async () =>
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "TrafficMonitor|history_traffic.dat|*.dat|*.dat", Title = Loc.T("The file history_traffic.dat in the folder of TrafficMonitor") };
        if (d.ShowDialog() != true) return;
        string text;
        try { text = new FileInfo(d.FileName).Length < 2_000_000 ? await File.ReadAllTextAsync(d.FileName) : throw new NexusException(Loc.T("This is not the history of TrafficMonitor.")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new NexusException(e.Message); }
        var (days, skipped) = TrafficMonitorHistory.Parse(text);
        if (days.Count == 0) throw new NexusException(Loc.T("This is not the history of TrafficMonitor."));
        string facts = Loc.T("{0} days from {1} to {2}, ↓ {3}, ↑ {4}.").Replace("{0}", days.Count.ToString(CultureInfo.InvariantCulture)).Replace("{1}", days[0].Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Replace("{2}", days[^1].Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Replace("{3}", Ui.Bytes(days.Sum(x => x.Down))).Replace("{4}", Ui.Bytes(days.Sum(x => x.Up)));
        if (skipped > 0) facts += " " + Loc.T("Lines that could not be read: {0}.").Replace("{0}", skipped.ToString(CultureInfo.InvariantCulture));
        facts += "\n\n" + Loc.T("They fill only days that NEXUS did not count itself, and are marked as imported. Your allowances do not change. Continue?");
        if (!await Confirm(facts)) throw new OperationCanceledException();
        await Api.DoAsync("usage.import", new UsageImportRequest(days));
        await SheetAsync();
        Info = Loc.T("The days were imported.");
    });
    [RelayCommand] Task ForgetDays() => Run(async () =>
    {
        if (!await Confirm("Remove the imported days? What NEXUS counted itself stays.")) throw new OperationCanceledException();
        await Api.DoAsync("usage.forget");
        Back = 0;
        await SheetAsync();
    }, "Removed.");
}
