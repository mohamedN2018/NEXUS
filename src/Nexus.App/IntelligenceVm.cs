using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

public sealed partial class IntelligenceVm(ShellVm s) : PageVm(s, "Network Intelligence", "\uE950")
{
    public ObservableCollection<Row<Advice>> Advice { get; } = [];
    public ObservableCollection<Row<AppliedPolicy>> Policies { get; } = [];
    public ObservableCollection<Row<AutomationAction>> Actions { get; } = [];
    public AutomationLevel[] Levels { get; } = Enum.GetValues<AutomationLevel>();
    [ObservableProperty] IntelligenceStatus? _status;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] AutomationLevel _level = AutomationLevel.Recommended;
    [ObservableProperty] bool _ping;
    [ObservableProperty] string _about = "", _use = "", _noAdvice = "";
    bool _reading;
    DateTime _nextHistory;

    public override Task LoadAsync() { _nextHistory = default; return TickAsync(); }
    public override async Task TickAsync()
    {
        Show(await Api.GetAsync<IntelligenceStatus>("intelligence"));
        if (DateTime.UtcNow < _nextHistory) return;
        _nextHistory = DateTime.UtcNow.AddMinutes(1);
        var h = (await Api.GetAsync<List<NetworkPeriod>>("intelligence.history", new NetworkHistoryRequest())).OrderBy(p => p.At).ToList();
        Chart = h.Any(p => p.DelayMs is not null || p.RouterMs is not null)
            ? [new(Loc.T("Extra delay"), "NxDown", [.. h.Select(p => new ChartPoint(p.At.LocalDateTime, p.DelayMs))]), new(Loc.T("To your router"), "NxUp", [.. h.Select(p => new ChartPoint(p.At.LocalDateTime, p.RouterMs))])] : null;
    }

    void Show(IntelligenceStatus x)
    {
        _reading = true;
        try { (Status, Level, Ping) = (x, x.Settings.Level, x.Settings.Ping); } finally { _reading = false; }
        Advice.Sync(x.Advice, a => a.Id);
        Policies.Sync(x.Policies, p => (p.Source, p.Name));
        if (!x.Actions.Select(a => a.Id).SequenceEqual(Actions.Select(r => r.Data.Id))) Actions.Clear();
        Actions.Sync(x.Actions, a => a.Id);
        About = x.Settings.Level switch
        {
            AutomationLevel.Manual => Loc.T("NEXUS only measures. It recommends nothing and changes nothing."),
            AutomationLevel.Automatic => Loc.T("NEXUS also holds back a program that fills the line, for at most 30 minutes. Everything else still waits for you. This level always uses the ping below."),
            _ => Loc.T("NEXUS explains what would help. Nothing changes until you agree."),
        };
        static string Part(double v, double? line) => line is > 0 ? Math.Min(100, v * 100 / line.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
        Use = $"↓ {Part(x.Now.DownBps, x.LineDownBps)}   ↑ {Part(x.Now.UpBps, x.LineUpBps)}";
        NoAdvice = x.Advice.Count > 0 ? "" : x.Settings.Level == AutomationLevel.Manual ? Loc.T("Recommendations are off at the manual level.") : Loc.T("Nothing to recommend right now.");
    }

    partial void OnLevelChanged(AutomationLevel value) => SaveSettings();
    partial void OnPingChanged(bool value) => SaveSettings();
    void SaveSettings()
    {
        if (_reading) return;
        var next = new IntelligenceSettings { Level = Level, Ping = Ping };
        _ = Run(async () => { try { await Api.DoAsync("intelligence.settings", next); } finally { await TickAsync(); } });
    }

    [RelayCommand] Task Apply(Advice a) => Run(async () => Show(await Api.GetAsync<IntelligenceStatus>("intelligence.apply", new AdviceRequest(a.Id), 90)), "Applied. NEXUS now measures whether it helps.");
    [RelayCommand] void OpenPage(PageId? page) { if (page is { } p) Shell.OpenPage(p); }
    [RelayCommand] Task Dismiss(Advice a) => Run(async () => { await Api.DoAsync("intelligence.dismiss", new AdviceRequest(a.Id)); await TickAsync(); }, "This will not be recommended for 7 days.");
    [RelayCommand] Task Undo(AutomationAction a) => Run(async () => { await Api.DoAsync("intelligence.undo", new IdRequest(a.Id), 90); await TickAsync(); }, "Undone.");
    [RelayCommand] void Export() => Ui.ExportCsv("nexus-actions", ["Time", "Automatic", "Action", "Reason", "Expected", "State", "Before ms", "After ms", "Result"],
        Actions.Select(a => a.Data).Select(a => new object?[] { a.At, a.Automatic, a.Title, a.Reason, a.Expected, a.State.ToString(), a.BeforeMs, a.AfterMs, a.Result }));
}
