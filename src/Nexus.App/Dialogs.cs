using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>Something that covers the page until the user answers. It is part of the window, so it follows its language, colours and size.</summary>
public abstract partial class DialogVm : ObservableObject
{
    readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<bool> Answer => _answer.Task;
    public abstract string Title { get; }
    [RelayCommand] public void Yes() => _answer.TrySetResult(true);
    [RelayCommand] public void No() => _answer.TrySetResult(false);
}

/// <summary>A question, or a preview of what a change does before it is made.</summary>
public sealed class ConfirmVm(string title, string? text, IReadOnlyList<GuideItem> items, IReadOnlyList<string> facts, string yes) : DialogVm
{
    public override string Title => title;
    public string? Text => text;
    public IReadOnlyList<GuideItem> Items => items;
    /// <summary>Measured now, such as the number of connections that would be cut.</summary>
    public IReadOnlyList<string> Facts => facts;
    public string YesText => yes;
}

public sealed record Hit(string Title, string Place, string Glyph, string Words, Action Open);

/// <summary>Finds pages, settings and explanations by any word, in both languages.</summary>
public sealed partial class SearchVm : DialogVm
{
    readonly IReadOnlyList<Hit> _all;
    public override string Title => Loc.T("Search NEXUS");
    [ObservableProperty] string _text = "";
    [ObservableProperty] IReadOnlyList<Hit> _hits;
    [ObservableProperty] Hit? _selected;
    [ObservableProperty] bool _nothing;
    public SearchVm(IReadOnlyList<Hit> all) { _all = all; _hits = []; OnTextChanged(""); }
    partial void OnTextChanged(string value)
    {
        Hits = [.. Find(_all, value).Take(40)];
        Selected = Hits.FirstOrDefault();
        Nothing = Hits.Count == 0;
    }
    public static IEnumerable<Hit> Find(IEnumerable<Hit> all, string text)
    {
        var words = Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return all.Select(h => (h, t: Plain(h.Title), w: Plain(h.Title + " " + h.Words))).Where(x => words.All(w => x.w.Contains(w, StringComparison.Ordinal)))
            .OrderByDescending(x => words.Length > 0 && x.t.StartsWith(words[0], StringComparison.Ordinal)).ThenByDescending(x => words.Any(w => x.t.Contains(w, StringComparison.Ordinal))).Select(x => x.h);
    }
    /// <summary>Forms of a letter that people type in place of each other count as one.</summary>
    public static string Plain(string s) => string.Concat(s.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه');
    public void Move(int by) { if (Hits.Count == 0) return; int i = Selected is null ? 0 : Hits.ToList().IndexOf(Selected) + by; Selected = Hits[Math.Clamp(i, 0, Hits.Count - 1)]; }
    [RelayCommand] void Go(Hit? hit) { if ((hit ?? Selected) is not { } h) return; No(); h.Open(); }
}

public sealed record WelcomeFact(string Name, string Value, bool? Good);

/// <summary>First steps. It explains and shows what is there. It never turns anything on that changes the connection.</summary>
public sealed partial class WelcomeVm : DialogVm
{
    public const int Steps = 3;
    readonly ShellVm _shell;
    public override string Title => Heading;
    [ObservableProperty] int _step;
    [ObservableProperty] string _heading = "", _body = "", _progress = "";
    [ObservableProperty] IReadOnlyList<string> _points = [];
    [ObservableProperty] IReadOnlyList<WelcomeFact>? _facts;
    [ObservableProperty] bool _history, _queries, _updates;
    NexusSettings? _settings;

    public WelcomeVm(ShellVm shell, int step) { _shell = shell; _step = step; Show(); }
    public bool First => Step == 0;
    public bool Last => Step == Steps - 1;
    public string NextText => Loc.T(Last ? "Finish" : "Next");
    /// <summary>The step that asks what may be recorded.</summary>
    public bool Records => Step == 2 && _settings is not null;
    public IReadOnlyList<Language> Languages => Language.All;
    public Language Spoken { get => Loc.Language; set { if (value is not null && value != Loc.Language) _shell.SetLook(value, _shell.Prefs.Look); } }
    public IReadOnlyList<ThemeName> Themes { get; } = ThemeName.All;
    public ThemeName Theme { get => Themes.First(t => t.Value == _shell.Prefs.Look); set { if (value.Value != _shell.Prefs.Look) _shell.SetLook(Loc.Language, value.Value); } }

    public bool Speed { get => _shell.Prefs.Speed.Taskbar; set { if (value != Speed) { _shell.SetBar(_shell.Prefs.Speed with { Taskbar = value }); OnPropertyChanged(); } } }

    partial void OnStepChanged(int value) => Show();
    public void Reload() => _ = LoadAsync(Step);
    [RelayCommand] void Next() { if (Last) Yes(); else Step++; }
    [RelayCommand] void Back() { if (!First) Step--; }

    void Show()
    {
        var t = Guide.Texts("welcome", Step.ToString(CultureInfo.InvariantCulture));
        (Heading, Body, Points, Facts) = (t[0], t[1], t[2..], null);
        Progress = $"{Step + 1} / {Steps}";
        foreach (var p in new[] { nameof(First), nameof(Last), nameof(NextText), nameof(Records), nameof(Title) }) OnPropertyChanged(p);
        _ = LoadAsync(Step);
    }

    async Task LoadAsync(int step)
    {
        try
        {
            if (step == 1)
            {
                var c = _shell.Snap?.Capabilities;
                var nets = await _shell.Client.GetAsync<List<SubnetInfo>>("lan.subnets");
                if (Step != step) return;
                Facts =
                [
                    new("Windows", Environment.OSVersion.Version.Build >= 22000 ? "Windows 11" : Environment.OSVersion.VersionString, Environment.OSVersion.Version.Build >= 22000),
                    new(Loc.T("Part with administrator rights"), Loc.T(_shell.Connected ? "Running" : "Not running"), _shell.Connected),
                    new(Loc.T("Network adapter"), nets.FirstOrDefault(n => n.Gateway is not null) is { } n ? Loc.Data($"{n.InterfaceName} · {n.LocalAddress}") : Loc.T("Not found"), nets.Any(n => n.Gateway is not null)),
                    new(Loc.T("Internet"), Loc.T(_shell.Snap?.InternetUp switch { true => "Connected", false => "Offline", _ => "Not known yet" }), _shell.Snap?.InternetUp),
                    new(Loc.T("Control over programs"), Loc.T(c is { PerAppTraffic: true, Firewall: true } ? "Available" : "Not available"), c is { PerAppTraffic: true, Firewall: true }),
                ];
                var s = await _shell.Client.GetAsync<SecurityStatus>("security");
                if (Step != step || s.ScannedAt is null) return;
                var found = s.Checks.Where(x => x.Level is CheckLevel.Warning or CheckLevel.Advice).OrderBy(x => x.Level != CheckLevel.Warning).Take(3).Select(x => new WelcomeFact(Loc.T(x.Title), Loc.Name(x.Level), x.Level == CheckLevel.Warning ? false : null)).ToList();
                Facts = [.. Facts, .. found.Count > 0 ? found : [new(Loc.T("Security check"), Loc.T("No problems found"), true)]];
            }
            else if (step == 2)
            {
                _settings = await _shell.Client.GetAsync<NexusSettings>("settings");
                _reading = true;
                (History, Queries, Updates) = (_settings.KeepConnectionHistory, _settings.LogDnsQueries, _settings.CheckUpdates);
                _reading = false;
                OnPropertyChanged(nameof(Records));
            }
        }
        catch (NexusException e) { if (Step == step) Facts = [new(Loc.T("Part with administrator rights"), e.Message, false)]; }
    }
    partial void OnHistoryChanged(bool value) => _ = SaveAsync();
    partial void OnQueriesChanged(bool value) => _ = SaveAsync();
    partial void OnUpdatesChanged(bool value) => _ = SaveAsync();
    bool _reading;
    async Task SaveAsync()
    {
        if (_reading) return;
        try { await _shell.Client.DoAsync("settings.save", await _shell.Client.GetAsync<NexusSettings>("settings") with { KeepConnectionHistory = History, LogDnsQueries = Queries, CheckUpdates = Updates }, 90); }
        catch (NexusException e) { Facts = [new(Loc.T("Not saved"), e.Message, false)]; }
    }
}

public enum ThemeChoice { System, Dark, Light }
public sealed record ThemeName(ThemeChoice Value)
{
    public static IReadOnlyList<ThemeName> All => [new(ThemeChoice.System), new(ThemeChoice.Dark), new(ThemeChoice.Light)];
    public override string ToString() => Loc.T(Value switch { ThemeChoice.System => "Same as Windows", ThemeChoice.Dark => "Dark", _ => "Light" });
}
