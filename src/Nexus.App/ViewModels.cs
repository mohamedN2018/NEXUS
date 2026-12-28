using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

public abstract partial class PageVm(ShellVm shell, string title, string glyph) : ObservableObject
{
    protected ShellVm Shell => shell;
    protected NexusClient Api => shell.Client;
    public string Title { get; } = Loc.T(title);
    public string Glyph { get; } = glyph;
    [ObservableProperty] bool _busy;
    [ObservableProperty] string? _error;
    [ObservableProperty] string? _info;
    /// <summary>Called when the page opens and after each reconnect.</summary>
    public virtual Task LoadAsync() => Task.CompletedTask;
    /// <summary>Called about every two seconds while the page is visible.</summary>
    public virtual Task TickAsync() => Task.CompletedTask;

    protected async Task Run(Func<Task> work, string? done = null)
    {
        if (Busy) return;
        (Busy, Error, Info) = (true, null, null);
        try { await work(); if (done is not null) Info = Loc.T(done); }
        catch (NexusException e) { Error = e.Message; }
        catch (OperationCanceledException) { } // The user said no.
        finally { Busy = false; }
    }

    protected Task<bool> Confirm(string text) => shell.AskAsync(new ConfirmVm(Loc.T("Please confirm"), Loc.T(text), [], [], Loc.T("Continue")));
    /// <summary>Shows the effects of a change first. <paramref name="cuts"/>: it cuts the connections that are open now.</summary>
    protected Task<bool> Preview(string id, bool cuts = false, params string[] facts) => shell.PreviewAsync(id, cuts, facts);
    protected static string? PickFolder() { var d = new Microsoft.Win32.OpenFolderDialog(); return d.ShowDialog() == true ? d.FolderName : null; }
    /// <summary>Drivers are installed only after an explicit yes, asked once.</summary>
    protected async Task<bool> DriverConsent()
    {
        var s = await Api.GetAsync<NexusSettings>("settings");
        if (s.DriverConsent) return true;
        if (!await Confirm("Tunnels need a virtual network adapter.\n\nNEXUS uses the official drivers signed by WireGuard LLC (Wintun and WireGuardNT). Windows installs them the first time a tunnel starts, and the NEXUS uninstaller removes them.\n\nAllow driver installation?")) return false;
        await Api.DoAsync("settings.save", s with { DriverConsent = true });
        return true;
    }
    protected static string? PickExe() { var d = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe" }; return d.ShowDialog() == true ? d.FileName : null; }
    protected static ICollectionView View<T>(ObservableCollection<Row<T>> rows, Func<T, bool> filter) { var v = new ListCollectionView(rows) { Filter = o => filter(((Row<T>)o).Data) }; return v; }
    protected static bool Has(string? text, string q) => text?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
}

public sealed partial class DashboardVm(ShellVm s) : PageVm(s, "Dashboard", "\uE80F")
{
    public ObservableCollection<Row<AppTraffic>> TopApps { get; } = [];
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] IReadOnlyList<Notification>? _events;
    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        var p = await Api.GetAsync<List<ThroughputSample>>("samples");
        Chart = [new(Loc.T("Download"), "NxDown", p.Select(x => new ChartPoint(x.At.LocalDateTime, x.DownloadBps)).ToList()), new(Loc.T("Upload"), "NxUp", p.Select(x => new ChartPoint(x.At.LocalDateTime, x.UploadBps)).ToList())];
        var apps = (await Api.GetAsync<List<AppTraffic>>("apps")).Where(a => a.ActiveConnections > 0).Take(6).ToList();
        TopApps.Clear();
        foreach (var a in apps) TopApps.Add(new(a));
        Events = await Api.GetAsync<List<Notification>>("history.notifications", new LimitRequest(6));
        var x = await Api.GetAsync<SecurityStatus>("security");
        int bad = x.Checks.Count(c => c.Level == CheckLevel.Warning) + x.Alerts.Count(a => !a.Known), tips = x.Checks.Count(c => c.Level == CheckLevel.Advice);
        Problems = x.ScannedAt is null ? null : bad == 0;
        SecurityTitle = x.ScannedAt is null ? Loc.T("Security: checking…") : bad == 0 ? Loc.T("No security problems found") : Loc.T("Security problems: {0}").Replace("{0}", bad.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SecurityNote = x.ScannedAt is null ? "" : x.Checks.FirstOrDefault(c => c.Level == CheckLevel.Warning) is { } first ? Loc.T(first.Title) : tips > 0 ? Loc.T("Tips to improve: {0}").Replace("{0}", tips.ToString(System.Globalization.CultureInfo.InvariantCulture)) : Loc.T("NEXUS checks this PC by itself.");
    }
    /// <summary>True: none. False: some. Null: not checked yet.</summary>
    [ObservableProperty] bool? _problems;
    [ObservableProperty] string _securityTitle = "", _securityNote = "";
    [RelayCommand] void OpenPage(string page) => Shell.OpenPage(int.Parse(page, System.Globalization.CultureInfo.InvariantCulture));
    [RelayCommand] Task RefreshIp() => Run(async () => { if (await Api.GetAsync<string?>("publicip.refresh") is null) throw new NexusException(Loc.T("The public address could not be read.")); });
}

public sealed partial class MonitorVm : PageVm
{
    readonly ObservableCollection<Row<ConnectionInfo>> _rows = [];
    public ICollectionView Rows { get; }
    [ObservableProperty] string _search = "";
    [ObservableProperty] bool _paused;
    [ObservableProperty] Row<ConnectionInfo>? _selected;
    public MonitorVm(ShellVm s) : base(s, "Network Monitor", "\uE9D9") =>
        Rows = View(_rows, c => Search.Length == 0 || Has(c.ProcessName, Search) || Has(c.RemoteAddress, Search) || Has(c.Domain, Search) || c.RemotePort.ToString() == Search);
    partial void OnSearchChanged(string value) => Rows.Refresh();
    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync() { if (!Paused) _rows.Sync(await Api.GetAsync<List<ConnectionInfo>>("connections"), c => (c.Protocol, c.LocalAddress, c.LocalPort, c.RemoteAddress, c.RemotePort, c.ProcessId)); }
    [RelayCommand] void Export() { if (Exporter.Connections("connections", _rows.Select(r => r.Data))) Info = Loc.T("Exported."); }
    [RelayCommand] Task BlockApp() => Run(async () => { if (Selected?.Data.ExecutablePath is { } p && await Preview("app.block", false, System.IO.Path.GetFileName(p))) await Api.DoAsync("app.access", new SetAccessRequest(p, AppAccess.Blocked, null)); });
}

static class Exporter
{
    public static bool Connections(string name, IEnumerable<ConnectionInfo> items) => Ui.ExportCsv(name, ["Application", "Path", "PID", "Protocol", "Local", "Local port", "Remote", "Remote port", "Domain", "State", "Sent", "Received", "First seen", "Last seen"],
        items.Select(c => new object?[] { c.ProcessName, c.ExecutablePath, c.ProcessId, c.Protocol.ToString(), c.LocalAddress, c.LocalPort, c.RemoteAddress, c.RemotePort, c.Domain, c.State, c.BytesSent, c.BytesReceived, c.FirstSeen, c.LastSeen }));
}

public sealed partial class AppsVm : PageVm
{
    readonly ObservableCollection<Row<AppTraffic>> _rows = [];
    public ICollectionView Rows { get; }
    [ObservableProperty] string _search = "";
    [ObservableProperty] Row<AppTraffic>? _selected;
    public AppsVm(ShellVm s) : base(s, "Applications", "\uE71D") => Rows = View(_rows, a => Search.Length == 0 || Has(a.Name, Search) || Has(a.ExecutablePath, Search));
    partial void OnSearchChanged(string value) => Rows.Refresh();
    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync() => _rows.Sync(await Api.GetAsync<List<AppTraffic>>("apps"), a => a.Key);
    Task Set(AppAccess a, int? minutes = null) => Run(async () =>
    {
        if (Selected?.Data.ExecutablePath is not { } p) throw new NexusException(Loc.T("Select an application with a known file path."));
        await Api.DoAsync("app.access", new SetAccessRequest(p, a, minutes));
        await TickAsync();
    });
    [RelayCommand] Task Allow() => Set(AppAccess.Allowed);
    [RelayCommand] async Task Block() { if (Selected?.Data.ExecutablePath is not { } p || await Preview("app.block", false, System.IO.Path.GetFileName(p))) await Set(AppAccess.Blocked); }
    [RelayCommand] Task Pause(string minutes) => Set(AppAccess.Paused, int.Parse(minutes));
    [RelayCommand] void Limit() { if (Selected?.Data.ExecutablePath is { } p) Shell.LimitProgram(p); else Error = Loc.T("Select an application with a known file path."); }
}

public sealed partial class SitesVm(ShellVm s) : PageVm(s, "Websites", "\uE774")
{
    public ObservableCollection<Row<WebsiteEntry>> Rows { get; } = [];
    [ObservableProperty] string _host = "";
    [ObservableProperty] int _interval = 300;
    public int[] Intervals { get; } = [60, 300, 900, 3600];
    [ObservableProperty] Row<WebsiteEntry>? _selected;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync() => Rows.Sync(await Api.GetAsync<List<WebsiteEntry>>("sites"), x => x.Host);
    partial void OnSelectedChanged(Row<WebsiteEntry>? value) => _ = LoadHistory();
    async Task LoadHistory()
    {
        if (Selected?.Data.Host is not { } h) { Chart = null; return; }
        try
        {
            var c = await Api.GetAsync<List<SiteCheck>>("site.history", new HostRequest(h));
            c.Reverse();
            Chart = [new(Loc.T("Response time"), "NxDown", c.Select(x => new ChartPoint(x.At.LocalDateTime, x.Status is SiteStatus.Up or SiteStatus.Slow ? x.Timings.TotalMs : null)).ToList())];
        }
        catch (NexusException e) { Error = e.Message; }
    }
    [RelayCommand] Task Add() => Run(async () => { var e = await Api.GetAsync<WebsiteEntry>("site.add", new AddSiteRequest(Host, Interval)); Host = ""; await Api.DoAsync("site.check", new HostRequest(e.Host)); await TickAsync(); });
    [RelayCommand] Task Check() => Run(async () => { if (Selected is null) return; await Api.DoAsync("site.check", new HostRequest(Selected.Data.Host)); await TickAsync(); await LoadHistory(); });
    [RelayCommand] Task Remove() => Run(async () => { if (Selected is null) return; await Api.DoAsync("site.remove", new HostRequest(Selected.Data.Host)); await TickAsync(); });
    [RelayCommand] void Fix() { if (Selected is not null) Shell.OpenFix(Selected.Data.Host); }
}

public sealed partial class SmartVm(ShellVm s) : PageVm(s, "Smart Connectivity", "\uE945")
{
    [ObservableProperty] string _host = "";
    [ObservableProperty] bool _allowDns = true;
    [ObservableProperty] bool _allowRoute;
    [ObservableProperty] FixReport? _report;
    [ObservableProperty] IReadOnlyList<DnsAnswerInfo>? _answers;
    [ObservableProperty] IReadOnlyList<SiteOverride>? _overrides;
    public override async Task LoadAsync() => Overrides = await Api.GetAsync<List<SiteOverride>>("overrides");
    [RelayCommand] public Task Fix() => Run(async () => { if (AllowRoute && !await Preview("site.route", true)) return; Report = null; Report = await Api.GetAsync<FixReport>("site.fix", new FixRequest(Host, AllowDns, AllowRoute), 180); await LoadAsync(); });
    [RelayCommand] Task Compare() => Run(async () => Answers = await Api.GetAsync<List<DnsAnswerInfo>>("dns.compare", new HostRequest(Host)));
    [RelayCommand] Task Revert(SiteOverride o) => Run(async () => { if (o.ProfileId is not null && !await Preview("site.direct", Shell.EngineRuns, o.Host)) throw new OperationCanceledException(); await Api.DoAsync("override.revert", new HostRequest(o.Host)); await LoadAsync(); }, "The original connection was restored.");
}

public sealed partial class ModeInfo(PrivacyMode mode, string name, string summary) : ObservableObject
{
    public PrivacyMode Mode => mode;
    public string Name => name;
    public string Summary => summary;
    [ObservableProperty] bool _inUse;
}
public sealed record VisibilityRow(string Who, string Standard, string PrivateDns, string Tunnel);

public sealed partial class VpnVm(ShellVm s) : PageVm(s, "Local VPN", "\uE705")
{
    static string T(string t) => Loc.T(t);
    public IReadOnlyList<ModeInfo> Modes { get; } =
    [
        new(PrivacyMode.Standard, T("Standard"), T("Windows works as usual. NEXUS only monitors.")),
        new(PrivacyMode.PrivateDns, T("Private DNS"), T("DNS queries are encrypted. Your IP address and traffic path do not change. This is not a VPN.")),
        new(PrivacyMode.Tunnel, T("Tunnel"), T("Private DNS plus all traffic through your own WireGuard server or proxy.")),
        new(PrivacyMode.MaximumPrivacy, T("Maximum Privacy"), T("Tunnel with kill switch, plus a block on unencrypted DNS from any program.")),
    ];
    public IReadOnlyList<VisibilityRow> Visibility { get; } =
    [
        new(T("Router / local network"), T("Domains, IP addresses, volume"), T("IP addresses, site names in TLS, volume"), T("Only the tunnel server and volume")),
        new(T("Internet provider"), T("Domains, IP addresses, volume"), T("IP addresses, site names in TLS, volume"), T("Only the tunnel server and volume")),
        new(T("DNS provider"), T("Every domain, from your IP"), T("Every domain, from your IP"), T("Every domain, from the tunnel's IP")),
        new(T("Tunnel or proxy operator"), "—", "—", T("Everything your provider saw before")),
        new(T("Destination website"), T("Your IP and what you do there"), T("Your IP and what you do there"), T("The tunnel's IP and what you do there")),
    ];
    public ObservableCollection<Row<TunnelProfile>> Profiles { get; } = [];
    [ObservableProperty] Row<TunnelProfile>? _selected;
    [ObservableProperty] IReadOnlyList<RoutingRule>? _routing;
    [ObservableProperty] NexusSettings _settings = new();
    [ObservableProperty] string _name = "", _proxyHost = "", _user = "", _password = "";
    [ObservableProperty] int _port = 1080;
    [ObservableProperty] bool _useTls;
    [ObservableProperty] ProfileKind _kind = ProfileKind.Socks5;
    public ProfileKind[] Kinds { get; } = [ProfileKind.Socks5, ProfileKind.HttpProxy];
    [ObservableProperty] string _rulePattern = "";
    [ObservableProperty] RouteTarget _ruleTarget = RouteTarget.Direct;
    public RouteTarget[] Targets { get; } = Enum.GetValues<RouteTarget>();

    public override async Task LoadAsync()
    {
        Settings = await Api.GetAsync<NexusSettings>("settings");
        Profiles.Sync(await Api.GetAsync<List<TunnelProfile>>("profiles"), p => p.Id);
        Routing = await Api.GetAsync<List<RoutingRule>>("routing");
        Selected ??= Profiles.FirstOrDefault(p => p.Data.Id == Settings.ActiveProfileId) ?? Profiles.FirstOrDefault();
    }

    Task Save(NexusSettings s) => Run(async () => { try { await Api.DoAsync("settings.save", s, 90); } finally { await LoadAsync(); } });

    async Task<bool> Consent()
    {
        if (Settings.DriverConsent) return true;
        if (!await DriverConsent()) return false;
        Settings = Settings with { DriverConsent = true };
        return true;
    }

    partial void OnSettingsChanged(NexusSettings value) { foreach (var m in Modes) m.InUse = m.Mode == value.Mode; OnPropertyChanged(nameof(CanUseSelected)); }
    partial void OnSelectedChanged(Row<TunnelProfile>? value) => OnPropertyChanged(nameof(CanUseSelected));
    /// <summary>A tunnel mode is on, and another profile than its own is selected.</summary>
    public bool CanUseSelected => Settings.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy && Selected is { } p && p.Data.Id != Settings.ActiveProfileId;
    [RelayCommand] Task UseSelected() => SetMode(Settings.Mode);
    [RelayCommand] Task SetMode(PrivacyMode m) => Run(async () =>
    {
        if (m is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy)
        {
            if (Selected is null) throw new NexusException(T("This mode needs a real tunnel. Add a WireGuard or proxy profile under Local VPN and select it first."));
            if (!await Preview(m == PrivacyMode.Tunnel ? "mode.tunnel" : "mode.max", true, Selected.Data.Name) || !await Consent()) return;
            if (Settings.ActiveProfileId != Selected.Data.Id) await Api.DoAsync("settings.save", Settings with { ActiveProfileId = Selected.Data.Id }, 90);
        }
        else if (m != Settings.Mode && !await Preview(m == PrivacyMode.PrivateDns ? "mode.dns" : "mode.standard", Settings.Mode is PrivacyMode.Tunnel or PrivacyMode.MaximumPrivacy)) return;
        await Api.DoAsync("mode.set", new SetModeRequest(m), 90);
        await LoadAsync();
        Info = T("Done.");
    });
    [RelayCommand] async Task ToggleKillSwitch() { if (await Shell.PreviewKillSwitchAsync(Settings, !Settings.KillSwitch)) await Save(Settings with { KillSwitch = !Settings.KillSwitch }); else OnPropertyChanged(nameof(Settings)); }
    [RelayCommand] async Task ToggleLan() { if (await Shell.PreviewLanAsync(Settings, !Settings.KillSwitchAllowLan)) await Save(Settings with { KillSwitchAllowLan = !Settings.KillSwitchAllowLan }); else OnPropertyChanged(nameof(Settings)); }
    [RelayCommand] Task Import() => Run(async () =>
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "WireGuard|*.conf" };
        if (d.ShowDialog() != true) return;
        if (new FileInfo(d.FileName).Length > 64 * 1024) throw new NexusException(T("Configuration is too large."));
        await Api.DoAsync("profile.import", new ImportWireGuardRequest(Path.GetFileNameWithoutExtension(d.FileName), await File.ReadAllTextAsync(d.FileName)));
        await LoadAsync();
    });
    [RelayCommand] Task AddProxy() => Run(async () =>
    {
        await Api.DoAsync("profile.proxy", new SaveProxyRequest(null, Name, Kind, ProxyHost, Port, User, Password, UseTls));
        (Name, ProxyHost, User, Password) = ("", "", "", "");
        await LoadAsync();
    });
    [RelayCommand] Task Test() => Run(async () =>
    {
        if (Selected is null || (Selected.Data.Kind == ProfileKind.WireGuard && !await Consent())) return;
        try { Info = $"{T("The tunnel answers.")} {Ui.Ms(await Api.GetAsync<double>("profile.test", new IdRequest(Selected.Data.Id)))}"; } finally { await LoadAsync(); }
    });
    [RelayCommand] Task Delete() => Run(async () => { if (Selected is null || !await Confirm("Delete this profile and its stored keys?")) return; await Api.DoAsync("profile.delete", new IdRequest(Selected.Data.Id)); Selected = null; await LoadAsync(); });
    [RelayCommand] void PickApp() { if (PickExe() is { } p) RulePattern = p; }
    [RelayCommand] Task AddRule() => Run(async () =>
    {
        if (RulePattern.Trim().Length == 0) throw new NexusException(T("Enter a program or a site first."));
        if (!await Preview("split.add", true, RulePattern.Trim()) || !await Consent()) return;
        bool app = Path.IsPathFullyQualified(RulePattern);
        await Api.DoAsync("routing.save", new RoutingRule { Match = app ? RouteMatch.Application : RouteMatch.Domain, Pattern = RulePattern.Trim(), Target = RuleTarget, ProfileId = RuleTarget == RouteTarget.Profile ? Selected?.Data.Id : null }, 90);
        RulePattern = "";
        await LoadAsync();
    });
    [RelayCommand] Task DeleteRule(RoutingRule r) => Run(async () => { if (!await Preview("split.delete", Shell.EngineRuns, r.Pattern)) return; await Api.DoAsync("routing.delete", new IdRequest(r.Id), 90); await LoadAsync(); });
}

public sealed partial class DnsVm(ShellVm s) : PageVm(s, "DNS Protection", "\uEA18")
{
    [ObservableProperty] NexusSettings _settings = new();
    [ObservableProperty] LeakReport? _leaks;
    [ObservableProperty] string _customName = "", _customHost = "", _customIp = "";
    [ObservableProperty] ResolverKind _customKind = ResolverKind.DnsOverHttps;
    public ResolverKind[] Kinds { get; } = [ResolverKind.DnsOverHttps, ResolverKind.DnsOverTls];
    public override async Task LoadAsync() => Settings = await Api.GetAsync<NexusSettings>("settings");
    Task Save(NexusSettings s) => Run(async () => { try { await Api.DoAsync("settings.save", s, 90); } finally { await LoadAsync(); } }, "Saved.");
    /// <summary>The tunnel modes contain private DNS, so they are left on the page of the modes.</summary>
    public bool IsOff => Settings.Mode == PrivacyMode.Standard;
    public bool IsOn => Settings.Mode == PrivacyMode.PrivateDns;
    public bool InTunnel => !IsOff && !IsOn;
    partial void OnSettingsChanged(NexusSettings value) { foreach (var p in new[] { nameof(IsOff), nameof(IsOn), nameof(InTunnel) }) OnPropertyChanged(p); }
    [RelayCommand] void OpenModes() => Shell.OpenPage(5);
    [RelayCommand] Task Toggle() => Run(async () =>
    {
        var next = IsOff ? PrivacyMode.PrivateDns : PrivacyMode.Standard;
        if (!await Preview(IsOff ? "mode.dns" : "mode.standard")) return;
        await Api.DoAsync("mode.set", new SetModeRequest(next), 90);
        await LoadAsync();
    });
    [RelayCommand] Task Prefer(string id) => Save(Settings with { ResolverOrder = [id, .. Settings.ResolverOrder.Where(x => x != id)] });
    [RelayCommand] Task Disable(string id) => Save(Settings with { ResolverOrder = [.. Settings.ResolverOrder.Where(x => x != id)] });
    [RelayCommand] async Task TogglePlain() { if (!await Preview(Settings.AllowPlainDnsFallback ? "plaindns.off" : "plaindns.on")) { OnPropertyChanged(nameof(Settings)); return; } await Save(Settings with { AllowPlainDnsFallback = !Settings.AllowPlainDnsFallback }); }
    [RelayCommand] Task Health() => Run(() => Api.DoAsync("dns.health"), "All providers were tested.");
    [RelayCommand] Task Flush() => Run(() => Api.DoAsync("dns.flush"), "The DNS cache was cleared.");
    [RelayCommand] Task TestLeaks() => Run(async () => Leaks = await Api.GetAsync<LeakReport>("leaks.test"));
    [RelayCommand] Task AddCustom() { var id = "custom-" + Guid.NewGuid().ToString("N")[..8]; return Save(Settings with { CustomResolvers = [.. Settings.CustomResolvers, new CustomResolver(id, CustomName.Trim(), CustomKind, CustomHost.Trim(), CustomIp.Trim())], ResolverOrder = [.. Settings.ResolverOrder, id] }); }
}

public sealed partial class FirewallVm(ShellVm s) : PageVm(s, "Firewall", "\uE785")
{
    public ObservableCollection<Row<FirewallRule>> Rules { get; } = [];
    [ObservableProperty] NexusSettings _settings = new();
    [ObservableProperty] IReadOnlyList<BlockedConnection>? _blocked;
    [ObservableProperty] Row<FirewallRule>? _selected;
    [ObservableProperty] string _name = "", _app = "", _domain = "", _ip = "", _ports = "", _minutes = "", _from = "", _to = "";
    [ObservableProperty] string _protocol = "Any";
    [ObservableProperty] RuleAction _action = RuleAction.Block;
    [ObservableProperty] RuleDirection _direction = RuleDirection.Outbound;
    public string[] Protocols { get; } = ["Any", "Tcp", "Udp"];
    public RuleAction[] Actions { get; } = Enum.GetValues<RuleAction>();
    public RuleDirection[] Directions { get; } = Enum.GetValues<RuleDirection>();
    public override async Task LoadAsync() { Settings = await Api.GetAsync<NexusSettings>("settings"); await TickAsync(); }
    public override async Task TickAsync()
    {
        Rules.Sync(await Api.GetAsync<List<FirewallRule>>("rules"), r => r.Id);
        Blocked = await Api.GetAsync<List<BlockedConnection>>("history.blocked", new HistoryQuery(Limit: 100));
    }
    [RelayCommand] void PickApp() { if (PickExe() is { } p) App = p; }
    [RelayCommand] Task Add() => Run(async () =>
    {
        static NexusException Bad(string what) => new(Loc.T(what));
        int? from = null, to = null;
        if (Ports.Trim() is { Length: > 0 } p)
        {
            var x = p.Split('-', StringSplitOptions.TrimEntries);
            if (x.Length > 2 || !int.TryParse(x[0], out var a) || (x.Length == 2 && !int.TryParse(x[1], out _))) throw Bad("Port range is not valid.");
            (from, to) = (a, x.Length == 2 ? int.Parse(x[1]) : null);
        }
        RuleSchedule? schedule = null;
        if (From.Length + To.Length > 0) schedule = TimeOnly.TryParse(From, out var f) && TimeOnly.TryParse(To, out var t) ? new RuleSchedule(127, f, t) : throw Bad("Enter times as HH:mm.");
        int m = 0;
        if (Minutes.Length > 0 && (!int.TryParse(Minutes, out m) || m < 1)) throw Bad("Enter the duration in minutes.");
        var r = new FirewallRule
        {
            Name = Name, Action = Action, Direction = Direction, ApplicationPath = App.Length > 0 ? App : null, Domain = Domain.Trim() is { Length: > 0 } d ? d : null, RemoteCidr = Ip.Trim() is { Length: > 0 } i ? i : null,
            PortFrom = from, PortTo = to, Protocol = Protocol == "Any" ? null : Enum.Parse<TransportProtocol>(Protocol), Schedule = schedule, ExpiresAt = m > 0 ? DateTimeOffset.UtcNow.AddMinutes(m) : null,
        };
        if (r.Validate() is { } err) throw Bad(err);
        await Api.DoAsync("rule.save", r);
        (Name, App, Domain, Ip, Ports, Minutes, From, To) = ("", "", "", "", "", "", "", "");
        await TickAsync();
    }, "The rule is active.");
    [RelayCommand] Task ToggleRule() => Run(async () => { if (Selected is null) return; await Api.DoAsync("rule.save", Selected.Data with { Enabled = !Selected.Data.Enabled }); await TickAsync(); });
    [RelayCommand] Task Delete() => Run(async () => { if (Selected is null) return; await Api.DoAsync("rule.delete", new IdRequest(Selected.Data.Id)); await TickAsync(); });
    [RelayCommand] Task TogglePolicy() => Run(async () =>
    {
        if (Settings.FirewallPolicy == FirewallPolicy.AllowlistOnly) await Api.DoAsync("settings.save", Settings with { FirewallPolicy = FirewallPolicy.AllowByDefault });
        else if (await Preview("allowlist"))
        {
            var online = (await Api.GetAsync<List<AppTraffic>>("apps")).Select(a => a.ExecutablePath).OfType<string>();
            await Api.DoAsync("settings.save", Settings with { FirewallPolicy = FirewallPolicy.AllowlistOnly, AllowedApps = [.. Settings.AllowedApps.Union(online, StringComparer.OrdinalIgnoreCase)] });
        }
        await LoadAsync();
    });
    [RelayCommand] Task AllowApp() => Run(async () => { if (PickExe() is not { } p) return; await Api.DoAsync("settings.save", Settings with { AllowedApps = [.. Settings.AllowedApps.Append(p).Distinct(StringComparer.OrdinalIgnoreCase)] }); await LoadAsync(); });
    [RelayCommand] Task RemoveAllowed(string p) => Run(async () => { await Api.DoAsync("settings.save", Settings with { AllowedApps = [.. Settings.AllowedApps.Where(x => x != p)] }); await LoadAsync(); });
}

public sealed record SubnetInfo(string Cidr, string InterfaceName, string LocalAddress, string? Gateway) { public override string ToString() => $"{Cidr}  ·  {InterfaceName}"; }

public sealed partial class LanVm(ShellVm s) : PageVm(s, "LAN Devices", "\uE968")
{
    public ObservableCollection<Row<LanDevice>> Rows { get; } = [];
    [ObservableProperty] IReadOnlyList<SubnetInfo>? _subnets;
    [ObservableProperty] SubnetInfo? _subnet;
    public override async Task LoadAsync()
    {
        Subnets = await Api.GetAsync<List<SubnetInfo>>("lan.subnets");
        Subnet ??= Subnets.FirstOrDefault();
        Rows.Sync(await Api.GetAsync<List<LanDevice>>("lan.devices"), d => d.MacAddress ?? d.IpAddress);
    }
    [RelayCommand] Task Scan() => Run(async () =>
    {
        if (!Shell.LanConfirmed && !await Confirm("NEXUS will send ARP and name queries to every address in this network. Only scan networks you own or are allowed to manage. Continue?")) return;
        Shell.LanConfirmed = true;
        Rows.Sync(await Api.GetAsync<List<LanDevice>>("lan.scan", new LanScanRequest(Subnet?.Cidr), 120), d => d.MacAddress ?? d.IpAddress);
        Info = $"{Rows.Count(r => r.Data.IsOnline)} {Loc.T("devices online")}";
    });
}

public sealed partial class HistoryVm(ShellVm s) : PageVm(s, "History", "\uE81C")
{
    [ObservableProperty] string _search = "";
    [ObservableProperty] int _tab;
    [ObservableProperty] IReadOnlyList<ConnectionInfo>? _connections;
    [ObservableProperty] IReadOnlyList<DnsQueryRecord>? _dns;
    [ObservableProperty] IReadOnlyList<BlockedConnection>? _blocked;
    [ObservableProperty] IReadOnlyList<AuditEntry>? _audit;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _usage;
    partial void OnTabChanged(int value) => _ = Query();
    public override Task LoadAsync() => Query();
    [RelayCommand] Task Query() => Run(async () =>
    {
        var q = new HistoryQuery(Search, Limit: 1000);
        switch (Tab)
        {
            case 0: Connections = await Api.GetAsync<List<ConnectionInfo>>("history.connections", q); break;
            case 1: Dns = await Api.GetAsync<List<DnsQueryRecord>>("history.dns", q); break;
            case 2: Blocked = await Api.GetAsync<List<BlockedConnection>>("history.blocked", q); break;
            case 3:
                var u = await Api.GetAsync<List<UsageBucket>>("history.usage", new LimitRequest(24 * 7));
                Usage = [new(Loc.T("Download"), "NxDown", u.Select(x => new ChartPoint(x.Hour.LocalDateTime, x.Down)).ToList()), new(Loc.T("Upload"), "NxUp", u.Select(x => new ChartPoint(x.Hour.LocalDateTime, x.Up)).ToList())];
                break;
            default: Audit = await Api.GetAsync<List<AuditEntry>>("history.audit", new LimitRequest(500)); break;
        }
    });
    [RelayCommand] void Export()
    {
        bool ok = Tab switch
        {
            0 => Exporter.Connections("connection-history", Connections ?? []),
            1 => Ui.ExportCsv("dns-history", ["Time", "Application", "Name", "Type", "Status", "Answers", "Source", "Resolver", "ms"], (Dns ?? []).Select(d => new object?[] { d.At, d.ProcessName, d.Name, d.Type, d.Status, d.Answers, d.Source, d.Resolver, d.LatencyMs })),
            2 => Ui.ExportCsv("blocked", ["Time", "Application", "Remote", "Port", "Protocol", "Reason"], (Blocked ?? []).Select(b => new object?[] { b.At, b.Application, b.RemoteAddress, b.RemotePort, b.Protocol, b.Reason })),
            3 => Ui.ExportCsv("usage", ["Hour", "Downloaded", "Uploaded"], Usage is null ? [] : Usage[0].Points.Zip(Usage[1].Points, (a, b) => new object?[] { new DateTimeOffset(a.At), a.Value, b.Value })),
            _ => Ui.ExportCsv("changes", ["Time", "Action", "Detail"], (Audit ?? []).Select(a => new object?[] { a.At, a.Action, a.Detail })),
        };
        if (ok) Info = Loc.T("Exported.");
    }
}
