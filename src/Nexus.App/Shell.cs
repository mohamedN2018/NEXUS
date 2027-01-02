using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>How the window looks for this user. New fields get a standard value, so files of older versions keep working.</summary>
public sealed record UiPrefs(bool Arabic, bool Light, bool Browser = false, ThemeChoice? Theme = null, bool NarrowMenu = false, bool Welcomed = false, SettingLevel Level = SettingLevel.Advanced, bool TrackersSetDns = false, SpeedUnit Unit = SpeedUnit.Mbit, int Zoom = 100, SpeedBar.SpeedBarPrefs? Bar = null, string? Language = null)
{
    /// <summary>Versions up to 1.1 knew only whether it is Arabic.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Language Lang => Language is null ? Nexus.App.Language.Of(Arabic ? "ar" : "en") : Nexus.App.Language.Of(Language);
    [System.Text.Json.Serialization.JsonIgnore] public SpeedBar.SpeedBarPrefs Speed => (Bar ?? new()).Sane();

    /// <summary>Tests use another folder, so that they never change how the program of this user looks.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS");
    static string File => Path.Combine(Folder, "ui.json");
    /// <summary>Test versions knew only the two fixed themes.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public ThemeChoice Look => Theme ?? (Light ? ThemeChoice.Light : ThemeChoice.Dark);
    [System.Text.Json.Serialization.JsonIgnore] public bool IsLight => Look == ThemeChoice.System ? Nexus.App.Theme.SystemLight : Look == ThemeChoice.Light;
    public static UiPrefs Load()
    {
        try { return JsonSerializer.Deserialize<UiPrefs>(System.IO.File.ReadAllText(File))!; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(false, false, Theme: ThemeChoice.System, Language: Nexus.App.Language.OfWindows.Code); }
    }
    public void Save() { Directory.CreateDirectory(Path.GetDirectoryName(File)!); System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this)); }
}

static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("NEXUS") is not null; }
        set { using var k = Registry.CurrentUser.CreateSubKey(Key); if (value) k.SetValue("NEXUS", $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue("NEXUS", false); }
    }
}

/// <summary>One entry of the navigation. Several pages in it are shown as tabs. Each page belongs to a feature that the service reports on.</summary>
public sealed partial class SectionVm : ObservableObject
{
    readonly IReadOnlyList<string> _features;

    public SectionVm(string title, string glyph, params (PageVm Page, string Feature)[] pages)
    {
        (Title, Glyph) = (Loc.T(title), glyph);
        (Pages, _features) = ([.. pages.Select(p => p.Page)], [.. pages.Select(p => p.Feature)]);
        Page = Pages[0];
    }

    public string Title { get; }
    public string Glyph { get; }
    public IReadOnlyList<PageVm> Pages { get; }
    public bool HasTabs => Pages.Count > 1;
    public PageVm Page { get; set; }
    /// <summary>The most serious state among the pages. Null while the service is not connected.</summary>
    [ObservableProperty] FeatureStatus? _status;

    public FeatureStatus? StatusOf(PageVm page, IReadOnlyList<FeatureStatus>? all) => all?.FirstOrDefault(f => f.Id == _features[Pages.ToList().IndexOf(page)]);
    public void Show(IReadOnlyList<FeatureStatus>? all) => Status = all?.Where(f => _features.Contains(f.Id)).OrderBy(f => f.State switch { FeatureState.Error => 0, FeatureState.Attention => 1, _ => 2 }).FirstOrDefault();
}

public sealed partial class ShellVm : ObservableObject
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _loading, _again;

    public NexusClient Client { get; }
    public BrowserRecorder Browser { get; }
    public UiPrefs Prefs { get; private set; }
    /// <summary>Every page in a fixed order. Positions are the values of <see cref="PageId"/>.</summary>
    public IReadOnlyList<PageVm> Pages { get; }
    public IReadOnlyList<SectionVm> Sections { get; }
    public bool LanConfirmed { get; set; }
    public event Action? LookChanged;
    [ObservableProperty] bool _connected;
    [ObservableProperty] DashboardSnapshot? _snap;

    PageVm _current;
    SectionVm _section;
    /// <summary>The open page. The list of tabs has no selection for a moment while its items change, and says so with null; the page stays.</summary>
    public PageVm Current
    {
        get => _current;
        set
        {
            if (value is null || value == _current) return;
            _current = value;
            var section = Sections.First(x => x.Pages.Contains(value));
            section.Page = value;
            Section = section;
            OnPropertyChanged();
            OnPageShown();
            _again = _loading; // The page that is still loading must not keep the new one empty.
            _ = Guard(value.LoadAsync);
        }
    }
    public SectionVm Section
    {
        get => _section;
        set
        {
            if (value == _section) return;
            _section = value;
            if (!value.Pages.Contains(Current)) Current = value.Page;
            foreach (var p in new[] { nameof(Section), nameof(MenuSection), nameof(BottomSection) }) OnPropertyChanged(p);
        }
    }
    /// <summary>The two lists of sections: the one that does not hold the open section marks nothing, and its "nothing" closes no page.</summary>
    public SectionVm? MenuSection { get => Bottom.Contains(Section) ? null : Section; set { if (value is not null) Section = value; } }
    public SectionVm? BottomSection { get => Bottom.Contains(Section) ? Section : null; set { if (value is not null) Section = value; } }

    public ShellVm(NexusClient client, BrowserRecorder browser, UiPrefs prefs, int page)
    {
        (Client, Browser, Prefs) = (client, browser, prefs);
        PageVm dash = new DashboardVm(this), monitor = new MonitorVm(this), apps = new AppsVm(this), sites = new SitesVm(this), smart = new SmartVm(this), vpn = new VpnVm(this), dns = new DnsVm(this), firewall = new FirewallVm(this),
            lan = new LanVm(this), history = new HistoryVm(this), settings = new SettingsVm(this), usage = new UsageVm(this), traffic = new TrafficVm(this), vpnOnly = new VpnOnlyVm(this), requests = new BrowserVm(this),
            gaming = new GamingVm(this), lab = new RouteLabVm(this), privacy = new PrivacyVm(this), security = new SecurityVm(this), exposure = new ExposureVm(this), lists = new BlocklistVm(this), brain = new IntelligenceVm(this),
            countries = new AddressVm(this), talks = new TalksVm(this), modes = new SituationVm(this), activity = new ActivityVm(this), tools = new NetToolsVm(this), about = new AboutVm(this);
        Pages = [dash, monitor, apps, sites, smart, vpn, dns, firewall, lan, history, settings, usage, traffic, vpnOnly, requests, gaming, lab, privacy, security, exposure, lists, brain, countries, talks, modes, activity, tools, about];
        Sections =
        [
            new("Home", "\uE80F", (dash, "overview")),
            new("Programs", "\uE71D", (apps, "apps"), (firewall, "lock"), (talks, "monitor"), (monitor, "monitor"), (vpnOnly, "apps")),
            new("Privacy", "\uE72E", (lists, "security"), (privacy, "privacy"), (requests, "monitor"), (dns, "privacy"), (vpn, "privacy")),
            new("Protection", "\uEA18", (security, "security"), (countries, "security"), (exposure, "security")),
            new("Speed", "\uEC4A", (activity, "traffic"), (traffic, "traffic"), (gaming, "gaming"), (lab, "gaming"), (brain, "intelligence")),
            new("Usage", "\uE9F9", (usage, "usage"), (history, "history")),
            new("Network", "\uE968", (lan, "devices"), (tools, "tools"), (smart, "tools"), (sites, "tools")),
            new("Settings", "\uE713", (settings, "settings"), (modes, "settings"), (about, "about")),
        ];
        Menu = [.. Sections.SkipLast(1)];
        Bottom = [Sections[^1]];
        _narrowMenu = prefs.NarrowMenu;
        _current = Pages[Math.Clamp(page, 0, Pages.Count - 1)];
        _section = Sections.First(x => x.Pages.Contains(_current));
        _section.Page = _current;
        (_connected, _impostor) = (client.Connected, client.Impostor);
        client.ConnectionChanged += OnConnection;
        client.Snapshot += OnSnapshot;
        _timer.Tick += async (_, _) => await Guard(Current.TickAsync);
        if (_connected) { _ = ReadSwitchesAsync(); _ = Guard(Current.LoadAsync); }
        OnPageShown();
    }

    void OnConnection(bool c) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { Connected = c; Impostor = Client.Impostor; if (!c) { Snap = null; ShowStates(); } else { _ = ReadSwitchesAsync(); _ = Guard(Current.LoadAsync); } });
    void OnSnapshot(DashboardSnapshot s) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        Snap = s;
        ShowStates();
    });

    /// <summary>The state of what the open page is about.</summary>
    public FeatureStatus? PageStatus => Section.StatusOf(Current, Snap?.Features);
    void ShowStates() { foreach (var x in Sections) x.Show(Snap?.Features); OnPropertyChanged(nameof(PageStatus)); }

    /// <summary>Data is requested only while the window is visible.</summary>
    public bool Visible { set { if (value) { _timer.Start(); if (Connected) _ = Guard(Current.LoadAsync); } else _timer.Stop(); } }

    async Task Guard(Func<Task> f)
    {
        if (_loading || !Client.Connected) return;
        _loading = true;
        try { await f(); }
        catch (NexusException e) { if (Client.Connected) Current.Error = e.Message; } // Without a connection the window says so already.
        finally { _loading = false; }
        if (_again) { _again = false; await Guard(Current.LoadAsync); }
    }

    public void OpenFix(string host) { var p = Pages.OfType<SmartVm>().First(); p.Host = host; Current = p; p.FixCommand.Execute(null); }
    /// <summary>Ctrl and a number opens the section at this place of the menu.</summary>
    [RelayCommand] void OpenSection(string number) { if (int.Parse(number, System.Globalization.CultureInfo.InvariantCulture) is var n && n <= Sections.Count) Section = Sections[n - 1]; }
    [RelayCommand] void OpenAbout() => OpenPage(PageId.About);
    public void OpenPage(PageId page) => Current = Pages[(int)page];
    /// <summary>Opens the list of programs with the details of one.</summary>
    public void OpenProgram(string key) { var p = Pages.OfType<AppsVm>().First(); Current = p; _ = p.OpenAsync(key); }
    public void LimitProgram(string path) { var p = Pages.OfType<TrafficVm>().First(); p.Prefill(path); Current = p; }
    /// <summary>Opens the full form for a rule, or a new one for a program or for one of its connections.</summary>
    public void EditRule(TrafficPolicy? rule, string path, ConnectionInfo? c) { var p = Pages.OfType<TrafficVm>().First(); p.Open(rule, path, c); Current = p; }
    /// <summary>Sizes of text and everything around it, in percent.</summary>
    public static readonly IReadOnlyList<int> Zooms = [80, 90, 100, 110, 125, 150, 175, 200];
    public int Zoom
    {
        get => Prefs.Zoom is >= 80 and <= 200 ? Prefs.Zoom : 100;
        set { if (value == Zoom || !Zooms.Contains(value)) return; Keep(Prefs with { Zoom = value }); OnPropertyChanged(); }
    }
    [RelayCommand] void Larger() => Zoom = Zooms.FirstOrDefault(z => z > Zoom, Zooms[^1]);
    [RelayCommand] void Smaller() => Zoom = Zooms.LastOrDefault(z => z < Zoom, Zooms[0]);
    [RelayCommand] void NormalSize() => Zoom = 100;
    public void SetBar(SpeedBar.SpeedBarPrefs bar) { Keep(Prefs with { Bar = bar }); BarChanged?.Invoke(); }
    public event Action? BarChanged;
    /// <summary>Why the speed is not on the taskbar as asked, for the settings.</summary>
    [ObservableProperty] string? _barNote;
    public void SetUnit(SpeedUnit unit) => Keep(Prefs with { Unit = unit });
    public void SetLook(Language language, ThemeChoice theme) { Keep(Prefs with { Arabic = language.Code == "ar", Language = language.Code, Light = theme == ThemeChoice.Light, Theme = theme }); LookChanged?.Invoke(); }
    public void SetLevel(SettingLevel level) => Keep(Prefs with { Level = level });
    void Keep(UiPrefs p) { Prefs = p; try { p.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Current.Error = e.Message; } }
    public void SetBrowser(bool on) => Keep(Prefs with { Browser = on });
    public void Detach()
    {
        _detached = true;
        _timer.Stop();
        Client.ConnectionChanged -= OnConnection;
        Client.Snapshot -= OnSnapshot;
        Dialog?.No();
    }
}
