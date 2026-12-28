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
public sealed record UiPrefs(bool Arabic, bool Light, bool Browser = false, ThemeChoice? Theme = null, bool NarrowMenu = false, bool Welcomed = false, SettingLevel Level = SettingLevel.Advanced)
{
    /// <summary>Tests use another folder, so that they never change how the program of this user looks.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS");
    static string File => Path.Combine(Folder, "ui.json");
    /// <summary>Before version 1.4 there were only the two fixed themes.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public ThemeChoice Look => Theme ?? (Light ? ThemeChoice.Light : ThemeChoice.Dark);
    [System.Text.Json.Serialization.JsonIgnore] public bool IsLight => Look == ThemeChoice.System ? Nexus.App.Theme.SystemLight : Look == ThemeChoice.Light;
    public static UiPrefs Load()
    {
        try { return JsonSerializer.Deserialize<UiPrefs>(System.IO.File.ReadAllText(File))!; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar", false, Theme: ThemeChoice.System); }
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

/// <summary>One entry of the navigation. Several pages in it are shown as tabs.</summary>
public sealed partial class SectionVm(string group, string title, string glyph, string feature, params PageVm[] pages) : ObservableObject
{
    public string Title { get; } = Loc.T(title);
    public string Group { get; } = Loc.T(group);
    public string Glyph { get; } = glyph;
    public string Feature { get; } = feature;
    public IReadOnlyList<PageVm> Pages { get; } = pages;
    public bool HasTabs => Pages.Count > 1;
    public PageVm Page { get; set; } = pages[0];
    /// <summary>Reported by the service. Null while it is not connected.</summary>
    [ObservableProperty] FeatureStatus? _status;
}

public sealed partial class ShellVm : ObservableObject
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _loading, _again;

    public NexusClient Client { get; }
    public BrowserRecorder Browser { get; }
    public UiPrefs Prefs { get; private set; }
    /// <summary>Every page in a fixed order. "--page" uses the position, so new pages go to the end.</summary>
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
            gaming = new GamingVm(this), lab = new RouteLabVm(this), privacy = new PrivacyVm(this), security = new SecurityVm(this), exposure = new ExposureVm(this), lists = new BlocklistVm(this), brain = new IntelligenceVm(this), gateway = new GatewayVm(this), vpnDevices = new VpnDevicesVm(this);
        Pages = [dash, monitor, apps, sites, smart, vpn, dns, firewall, lan, history, settings, usage, traffic, vpnOnly, requests, gaming, lab, privacy, security, exposure, lists, brain, gateway, vpnDevices];
        Sections =
        [
            new SectionVm("Home", "Overview", "\uE80F", "overview", dash),
            new SectionVm("Network", "Network Monitor", "\uE9D9", "monitor", monitor, requests),
            new SectionVm("Network", "Diagnostics & Tools", "\uE90F", "tools", sites, smart),
            new SectionVm("Protection", "Privacy & VPN", "\uE705", "privacy", vpn, dns, privacy),
            new SectionVm("Protection", "Application Control", "\uE71D", "apps", apps, firewall, vpnOnly),
            new SectionVm("Protection", "Security Center", "\uEA18", "security", security, exposure, lists),
            new SectionVm("Performance", "Gaming Accelerator", "\uE7FC", "gaming", gaming, lab),
            new SectionVm("Performance", "Traffic Management", "\uEC4A", "traffic", traffic),
            new SectionVm("Data", "Data Usage", "\uE9F9", "usage", usage),
            new SectionVm("Data", "Reports & History", "\uE81C", "history", history),
            new SectionVm("Management", "Network Intelligence", "\uE950", "intelligence", brain),
            new SectionVm("Management", "Device Manager", "\uE968", "devices", lan, vpnDevices),
            new SectionVm("Management", "Gateway Management", "\uE753", "gateway", gateway),
            new SectionVm("System", "Settings", "\uE713", "settings", settings),
        ];
        var menu = new System.Windows.Data.ListCollectionView(Sections.SkipLast(1).ToList());
        menu.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(SectionVm.Group)));
        Menu = menu;
        Bottom = [Sections[^1]];
        _narrowMenu = prefs.NarrowMenu;
        _current = Pages[Math.Clamp(page, 0, Pages.Count - 1)];
        _section = Sections.First(x => x.Pages.Contains(_current));
        _section.Page = _current;
        (_connected, _impostor) = (client.Connected, client.Impostor);
        client.ConnectionChanged += OnConnection;
        client.Snapshot += OnSnapshot;
        _timer.Tick += async (_, _) => await Guard(Current.TickAsync);
        if (_connected) _ = Guard(Current.LoadAsync);
        OnPageShown();
    }

    void OnConnection(bool c) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { Connected = c; Impostor = Client.Impostor; if (!c) { Snap = null; foreach (var x in Sections) x.Status = null; } else _ = Guard(Current.LoadAsync); });
    void OnSnapshot(DashboardSnapshot s) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        Snap = s;
        foreach (var x in Sections) x.Status = s.Features.FirstOrDefault(f => f.Id == x.Feature);
    });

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
    public void OpenPage(int index) => Current = Pages[index];
    public void LimitProgram(string path) { var p = Pages.OfType<TrafficVm>().First(); p.Prefill(path); Current = p; }
    public void SetLook(bool arabic, ThemeChoice theme) { Keep(Prefs with { Arabic = arabic, Light = theme == ThemeChoice.Light, Theme = theme }); LookChanged?.Invoke(); }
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
