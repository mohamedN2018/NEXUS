using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>A profile, or the standard one. A combo box cannot select null.</summary>
public sealed record ProfileChoice(GamingProfile? Value) { public override string ToString() => Value is { } v ? Loc.Name(v) : Loc.T("Standard profile"); }

public sealed partial class GamingVm : PageVm
{
    public ObservableCollection<Row<GameRow>> Games { get; } = [];
    public ObservableCollection<Row<GameSession>> History { get; } = [];
    public GamingProfile[] Profiles { get; } = Enum.GetValues<GamingProfile>();
    public ProfileChoice[] Choices { get; } = [new(null), .. Enum.GetValues<GamingProfile>().Select(p => new ProfileChoice(p))];
    [ObservableProperty] GamingStatus? _status;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] Row<GameRow>? _selected;
    [ObservableProperty] ProfileChoice _choice;
    [ObservableProperty] bool _detect, _reduce, _measure;
    [ObservableProperty] GamingProfile _profile;
    [ObservableProperty] string _background = "", _about = "";
    bool _reading;
    DateTime _nextHistory;

    public GamingVm(ShellVm s) : base(s, "Gaming", "\uE7FC") => _choice = Choices[0];

    public override Task LoadAsync() { _nextHistory = default; return TickAsync(); }
    public override async Task TickAsync()
    {
        var s = await Api.GetAsync<GamingStatus>("gaming");
        _reading = true;
        try { Games.Sync(s.Games, g => g.Game.Path); (Status, Detect, Reduce, Measure, Profile) = (s, s.Settings.Detect, s.Settings.ReduceBackground, s.Settings.Measure, s.Settings.Profile); }
        finally { _reading = false; }
        About = Describe(s.Settings.Profile);
        if (s.Active is { } a)
        {
            var list = new List<ChartSeries>();
            if (a.Points.Any(p => p.Ms is not null)) list.Add(new(Loc.T("Game server"), "NxDown", [.. a.Points.Select(p => new ChartPoint(p.At.LocalDateTime, p.Ms))]));
            if (a.RouterPoints.Any(p => p.Ms is not null)) list.Add(new(Loc.T("Your router"), "NxUp", [.. a.RouterPoints.Select(p => new ChartPoint(p.At.LocalDateTime, p.Ms))]));
            Chart = list;
            Background = !s.Settings.ReduceBackground ? Loc.T("Other programs keep their full speed.") : a.BackgroundNote is { } n ? Loc.T(n)
                : a.BackgroundDownBps is { } d ? Loc.T("Other programs share at most {0} down and {1} up.").Replace("{0}", Ui.Mbit(d)).Replace("{1}", a.BackgroundUpBps is { } u ? Ui.Mbit(u) : "—") : Loc.T("Other programs may use what the game leaves over.");
        }
        else Chart = null;
        if (DateTime.UtcNow < _nextHistory) return;
        _nextHistory = DateTime.UtcNow.AddSeconds(30);
        History.Sync(await Api.GetAsync<List<GameSession>>("gaming.history", new GameHistoryRequest()), h => h.Start);
    }

    static string Describe(GamingProfile p)
    {
        var plan = GamingPlan.For(p);
        string share = plan.BackgroundDown is { } d ? Loc.T("While a game runs, all other programs together get at most {0}% of the download and {1}% of the upload.").Replace("{0}", (d * 100).ToString("0", CultureInfo.InvariantCulture)).Replace("{1}", (plan.BackgroundUp!.Value * 100).ToString("0", CultureInfo.InvariantCulture)) : Loc.T("Downloads keep running and use everything that the game leaves over.");
        return share + " " + Loc.T(plan.KeepStreaming ? "Voice chat and streaming programs such as OBS are left out of this limit." : "Voice chat is left out of this limit.");
    }

    partial void OnDetectChanged(bool value) => SaveSettings();
    partial void OnReduceChanged(bool value) => SaveSettings();
    partial void OnMeasureChanged(bool value) => SaveSettings();
    partial void OnProfileChanged(GamingProfile value) => SaveSettings();
    void SaveSettings()
    {
        if (_reading) return;
        var next = new GamingSettings { Detect = Detect, ReduceBackground = Reduce, Measure = Measure, Profile = Profile };
        _ = Run(async () => { try { await Api.DoAsync("gaming.settings", next); } finally { await TickAsync(); } });
    }

    partial void OnSelectedChanged(Row<GameRow>? value) => Choice = Choices.First(c => c.Value == value?.Data.Profile);
    static GameChoice Of(GameRow r) => new() { Path = r.Game.Path, Name = r.Game.Source == GameSource.Manual ? r.Game.Name : null, Manual = r.Game.Source == GameSource.Manual, Profile = r.Profile, Ignored = r.Ignored };
    Task Change(Func<GameRow, GameChoice> f) => Run(async () =>
    {
        if (Selected?.Data is not { } r) throw new NexusException(Loc.T("Select a game first."));
        await Api.DoAsync("gaming.choice", f(r));
        await TickAsync();
    }, "Saved.");
    [RelayCommand] Task ApplyProfile() => Change(r => Of(r) with { Profile = Choice.Value });
    [RelayCommand] Task Ignore() => Change(r => Of(r) with { Ignored = !r.Ignored });
    [RelayCommand] Task Remove() => Change(r => r.Game.Source == GameSource.Manual ? new GameChoice { Path = r.Game.Path } : throw new NexusException(Loc.T("Only games that you added can be removed. Use “Not a game” for the others.")));
    [RelayCommand] Task AddProgram() => Add(PickExe());
    [RelayCommand] Task AddFolder() => Add(PickFolder());
    Task Add(string? path) => path is null ? Task.CompletedTask : Run(async () => { await Api.DoAsync("gaming.choice", new GameChoice { Path = path, Manual = true, Name = System.IO.Path.GetFileNameWithoutExtension(path.TrimEnd('\\')) }); await TickAsync(); }, "Saved.");
    [RelayCommand] Task Rescan() => Run(async () => { await Api.DoAsync("gaming.rescan"); await TickAsync(); });
    [RelayCommand] void Export() => Ui.ExportCsv("nexus-games", ["Game", "Profile", "Start", "End", "Measured by", "Median ms", "P95 ms", "Jitter ms", "Loss %", "Bytes", "Others held back"],
        History.Select(h => h.Data).Select(h => new object?[] { h.Game, h.Profile.ToString(), h.Start, h.End, h.Source.ToString(), h.Latency.Median, h.Latency.P95, h.Latency.Jitter, h.Latency.LossPercent, h.Bytes, h.BackgroundReduced }));
}

public sealed record LoadSize(long Bytes) { public override string ToString() => Bytes == 0 ? Loc.T("No download") : $"{Bytes / 1_000_000} MB"; }
public sealed record VpnChoice(Guid Id, string Name) { public override string ToString() => Name; }

public sealed partial class RouteLabVm : PageVm
{
    public ObservableCollection<Row<RouteResult>> Results { get; } = [];
    public LoadSize[] Sizes { get; } = [new(0), new(10_000_000), new(25_000_000), new(50_000_000), new(100_000_000)];
    public ObservableCollection<VpnChoice> Vpns { get; } = [];
    [ObservableProperty] LoadSize _size;
    [ObservableProperty] VpnChoice? _vpn;
    [ObservableProperty] string _target = "", _step = "", _summary = "", _verdict = "";
    [ObservableProperty] bool _testing;
    DateTimeOffset? _shown;

    public RouteLabVm(ShellVm s) : base(s, "Route Lab", "\uE9D9") => _size = Sizes[0];

    public override async Task LoadAsync()
    {
        var list = (await Api.GetAsync<List<TunnelProfile>>("profiles")).Where(p => p.Kind == ProfileKind.WireGuard).Select(p => new VpnChoice(p.Id, p.Name)).ToList();
        if (!list.SequenceEqual(Vpns)) { Vpns.Clear(); foreach (var v in list) Vpns.Add(v); Vpn = list.FirstOrDefault(); }
        await TickAsync();
    }
    public override async Task TickAsync()
    {
        var lab = (await Api.GetAsync<GamingStatus>("gaming")).Lab;
        Testing = lab.Running;
        Step = lab is { Running: true, Case: { } c } ? $"{Loc.Name(c)}: {Loc.T(lab.UnderLoad ? "measuring during a download…" : "measuring on a quiet line…")}" : "";
        if (lab.Last is { } r && r.At != _shown) Show(r);
    }
    void Show(LabReport r)
    {
        _shown = r.At;
        Results.Sync(r.Results, x => x.Case);
        Summary = $"{r.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} · {r.Target} · {Loc.T(r.IsGameServer ? "server of the last game" : "test point, not a game server")}";
        Verdict = r.Best is { } b ? $"{Loc.Name(b)}: {Loc.T(r.Verdict)}" : Loc.T(r.Verdict);
    }

    [RelayCommand] Task Compare() => Run(async () =>
    {
        int cases = Vpn is null ? 2 : 4;
        if (Size.Bytes > 0 && !await Confirm(Loc.T("The test downloads data from speed.cloudflare.com to fill your line: at most {0} MB for each case, {1} MB in total. It counts against your data allowance, and Cloudflare sees your address as every website does.\n\nStart the test?").Replace("{0}", (Size.Bytes / 1_000_000).ToString(CultureInfo.InvariantCulture)).Replace("{1}", (Size.Bytes * cases / 1_000_000).ToString(CultureInfo.InvariantCulture)))) return;
        Testing = true;
        try { Show(await Api.GetAsync<LabReport>("gaming.lab", new LabRequest(Target.Trim(), Vpn?.Id, Size.Bytes), 180)); }
        finally { Testing = false; Step = ""; }
    });
}
