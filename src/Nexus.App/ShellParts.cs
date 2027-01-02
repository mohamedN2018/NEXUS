using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>The parts of the window around the page: menu, title, help, search, questions and the state of the protection.</summary>
public sealed partial class ShellVm
{
    /// <summary>Settings stand apart, so they are always visible.</summary>
    public IReadOnlyList<SectionVm> Menu { get; }
    public IReadOnlyList<SectionVm> Bottom { get; }
    [ObservableProperty] bool _narrowMenu;
    /// <summary>Set by the window when it is too small for the full menu or for its groups.</summary>
    [ObservableProperty] bool _small, _low;
    /// <summary>There is room for information beside a table that needs all its columns.</summary>
    [ObservableProperty] bool _wide;
    [ObservableProperty] bool _impostor;
    [ObservableProperty] DialogVm? _dialog;
    public bool Narrow => NarrowMenu || Small;
    partial void OnSmallChanged(bool value) => OnPropertyChanged(nameof(Narrow));
    partial void OnNarrowMenuChanged(bool value) { OnPropertyChanged(nameof(Narrow)); Keep(Prefs with { NarrowMenu = value }); }
    [RelayCommand] void ToggleMenu() { if (!Small) NarrowMenu = !NarrowMenu; }

    public string Heading => Section.HasTabs ? Current.Title : Section.Title;
    /// <summary>The section above the name of a tab. Null when the section is one page.</summary>
    public string? Trail => Section.HasTabs ? Section.Title : null;
    public string Lead => Guide.Lead(Current);
    void OnPageShown() { foreach (var p in new[] { nameof(Heading), nameof(Trail), nameof(Lead), nameof(Help), nameof(PageStatus) }) OnPropertyChanged(p); }

    // Help
    [ObservableProperty] bool _helpOpen;
    public IReadOnlyList<GuideItem>? Help => HelpOpen ? Guide.Page(Current) : null;
    partial void OnHelpOpenChanged(bool value) => OnPropertyChanged(nameof(Help));
    [RelayCommand] void ToggleHelp() => HelpOpen = !HelpOpen;

    [RelayCommand] void ShowHelp() => HelpOpen = true;

    // Questions
    public async Task<bool> AskAsync(DialogVm d)
    {
        Dialog?.No();
        Dialog = d;
        try { return await d.Answer; } finally { if (Dialog == d) Dialog = null; }
    }
    /// <summary>Shows what a change does before it is made, with the number of connections that are open now if it cuts them.</summary>
    public Task<bool> PreviewAsync(string id, bool cuts = false, params string[] facts)
    {
        var (title, items, button) = Guide.Impact(id);
        var now = new List<string>(facts);
        if (cuts && Snap is { ActiveConnections: > 0 } s) now.Insert(0, Loc.T("{0} connections of {1} programs are open now. They are cut once and must connect again.").Replace("{0}", s.ActiveConnections.ToString(CultureInfo.InvariantCulture)).Replace("{1}", s.ActiveApplications.ToString(CultureInfo.InvariantCulture)));
        return AskAsync(new ConfirmVm(title, null, items, now, button));
    }
    /// <summary>Whether traffic runs through the packet engine now, so that stopping it cuts connections.</summary>
    public bool EngineRuns => Snap?.Tunnel.State is TunnelState.Up or TunnelState.Degraded or TunnelState.Starting;

    /// <summary>The kill switch belongs to the plan of the tunnel, so changing it in the tunnel mode builds the tunnel again.</summary>
    public async Task<bool> PreviewKillSwitchAsync(NexusSettings s, bool on)
    {
        bool now = s.Mode == PrivacyMode.Tunnel;
        return !on && !now || await PreviewAsync(on ? "killswitch" : "killswitch.off", now && EngineRuns);
    }
    /// <summary>The exception for the local network changes something only while a kill switch works.</summary>
    public async Task<bool> PreviewLanAsync(NexusSettings s, bool on) => s is not ({ Mode: PrivacyMode.MaximumPrivacy } or { Mode: PrivacyMode.Tunnel, KillSwitch: true }) || await PreviewAsync(on ? "lan.on" : "lan.off", EngineRuns);

    [RelayCommand] void Search() { if (Dialog is null) _ = AskAsync(new SearchVm(Index())); }
    public IReadOnlyList<Hit> Index()
    {
        static string All(string part, string id) => string.Join(' ', Guide.Texts(part, id).Concat(Guide.Texts(part, id, Language.English)));
        var hits = new List<Hit>();
        foreach (var s in Sections)
            foreach (var p in s.Pages) hits.Add(new(s.HasTabs ? p.Title : s.Title, s.HasTabs ? s.Title : "", s.Glyph, $"{s.Title} {All("pages", Guide.Id(p))}", () => Current = p));
        var settings = Pages.OfType<SettingsVm>().First();
        foreach (var x in settings.All) hits.Add(new(x.Name, $"{Sections[^1].Title} · {x.Group}", "\uE713", All("settings", x.Id), () => { Current = settings; settings.Show(x); }));
        foreach (var s in Sections)
            foreach (var p in s.Pages) hits.Add(new(Loc.T("Help: {0}").Replace("{0}", s.HasTabs ? p.Title : s.Title), Loc.T("Explanation"), "\uE897", All("pages", Guide.Id(p)), () => { Current = p; HelpOpen = true; }));
        return hits;
    }

    // First steps
    public async Task WelcomeAsync(int step = 0) { await AskAsync(new WelcomeVm(this, step)); if (!_detached) Keep(Prefs with { Welcomed = true }); }
    bool _detached;

    // State of the protection, always visible
    public string InternetText => Loc.T(Snap?.InternetUp switch { true => "Internet works", false => "No internet", _ => "Internet: not known yet" });
    public string ProtectionText => Snap is not { } s ? Loc.T(Connected ? "Loading…" : "Not connected to the service") : Loc.Name(s.Mode) + (s.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy && s.Tunnel.State != TunnelState.Up ? $" · {Loc.T("Tunnel")}: {Loc.Name(s.Tunnel.State)}" : "");
    /// <summary>True: the chosen protection works. False: it was chosen and does not work. Null: nothing was chosen.</summary>
    public bool? ProtectionOk => Snap is not { } s || s.Mode == PrivacyMode.Standard ? null : s.Mode == PrivacyMode.PrivateDns ? s.Dns is { ProxyRunning: true, SystemUsesProxy: true, Encrypted: not false } : s.Tunnel.State == TunnelState.Up;
    /// <summary>What the protection means, in one sentence.</summary>
    public string ProtectionNote => Snap is not { } s ? "" : Loc.T(ProtectionOk == false ? "The protection that you chose does not work right now." : s.Mode switch
    {
        PrivacyMode.Standard => "NEXUS watches only. Your network and your provider can see which sites you open.",
        PrivacyMode.PrivateDns => "Site names are asked for encrypted. Your address and your route are unchanged.",
        PrivacyMode.Tunnel => "All traffic goes through your own server. Websites see its address.",
        _ => "All traffic goes through your own server, and nothing may leave past it.",
    });
    partial void OnSnapChanged(DashboardSnapshot? value) { States(); SwitchesChanged(); }
    partial void OnConnectedChanged(bool value)
    {
        States();
        if (value && Dialog is WelcomeVm w) w.Reload(); // The first start of the portable copy opens the first steps before its other part answers.
    }
    void States() { foreach (var p in new[] { nameof(InternetText), nameof(ProtectionText), nameof(ProtectionOk), nameof(ProtectionNote) }) OnPropertyChanged(p); }

    /// <summary>Starts the other part of the portable copy again. Set by the program.</summary>
    public Action? Restart { get; init; }
    public bool CanRestart => Restart is not null;
    [ObservableProperty] bool _starting;
    [RelayCommand] void StartAgain() => Restart?.Invoke();

    [RelayCommand] void CloseMessage() => (Current.Error, Current.Info) = (null, null);
    [RelayCommand] void CopyDetails()
    {
        try { Clipboard.SetText(Report(Current.Error)); Current.Info = Loc.T("Copied."); }
        catch (System.Runtime.InteropServices.COMException) { Current.Info = Loc.T("The clipboard is in use. Try again."); }
    }

    public static string Version => typeof(ShellVm).Assembly.GetName().Version!.ToString(3);
    /// <summary>For asking somebody for help: states only. No addresses, sites, programs, names or keys.</summary>
    public string Report(string? error = null)
    {
        var b = new StringBuilder();
        void Line(string name, object? value) => b.Append(name).Append(": ").AppendLine(System.Convert.ToString(value ?? "unknown", CultureInfo.InvariantCulture));
        Line("NEXUS", Version + (Portable.Active ? " portable" : " installed"));
        Line("Windows", Environment.OSVersion.Version);
        Line("Time", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        Line("Page", Guide.Id(Current));
        if (error is not null) Line("Message", Hide(error, Snap?.Tunnel.ProfileName));
        Line("Service connected", Connected);
        if (Snap is { } s)
        {
            Line("Internet", s.InternetUp); Line("Mode", s.Mode); Line("Tunnel", $"{s.Tunnel.State}, {s.Tunnel.Nature}"); Line("Tunnel message", Hide(s.Tunnel.Error ?? "none", s.Tunnel.ProfileName));
            Line("DNS", $"running {s.Dns.ProxyRunning}, used by Windows {s.Dns.SystemUsesProxy}, encrypted {s.Dns.Encrypted}"); Line("DNS message", Hide(s.Dns.Error ?? "none")); Line("DNS latency", s.Dns.AverageLatencyMs);
            Line("Capabilities", $"traffic {s.Capabilities.PerAppTraffic}, firewall {s.Capabilities.Firewall}, tunnel {s.Capabilities.Tunnel}, dns {s.Capabilities.SystemDns}, {s.Capabilities.Reason ?? "complete"}");
            Line("Connections", s.ActiveConnections); Line("Resent packets %", s.RetransmitPercent); Line("Network", s.Condition);
            foreach (var f in s.Features) Line("Feature " + f.Id, $"{f.State} {Hide(f.Reason ?? "")}");
        }
        return b.ToString();
    }
    /// <summary>Messages can contain an address, a site, a file or the name of a tunnel.</summary>
    public static string Hide(string text, string? name) => Hide(name is { Length: > 0 } ? text.Replace(name, "[hidden]", StringComparison.OrdinalIgnoreCase) : text);
    public static string Hide(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"[A-Za-z]:\\[^""\r\n]*|\\\\[^""\r\n]+|(?<=The tunnel ).+(?= is not connected)|(?<![\w.])(?:[\w-]+\.)+(?:xn--[\w-]+|\p{L}{2,})(?!\w)|\b\d{1,3}(?:\.\d{1,3}){3}\b|(?:[0-9a-fA-F]{0,4}:){2,}[0-9a-fA-F.]*", "[hidden]");
    public void SaveReport()
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = $"nexus-report-{DateTime.Now:yyyyMMdd-HHmm}.txt", Filter = "Text|*.txt" };
        if (d.ShowDialog() != true) return;
        try { File.WriteAllText(d.FileName, Report()); Current.Info = Loc.T("Saved. Read the file before you give it to somebody."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Current.Error = e.Message; }
    }
}
