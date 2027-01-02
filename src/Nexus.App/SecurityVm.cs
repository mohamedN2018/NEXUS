using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

public sealed partial class PrivacyVm(ShellVm s) : PageVm(s, "Privacy report", "\uE890")
{
    [ObservableProperty] IReadOnlyList<PartyReport>? _parties;
    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        var next = (await Api.GetAsync<SecurityStatus>("security")).Privacy.Where(p => p.Involved).ToList();
        // Building the list again would close open tooltips and reset the reading position.
        if (Parties is null || !Same(Parties, next)) Parties = next;
    }
    static bool Same(IReadOnlyList<PartyReport> a, IReadOnlyList<PartyReport> b) => a.Count == b.Count && a.Zip(b).All(x => x.First.Party == x.Second.Party && x.First.Items.SequenceEqual(x.Second.Items));

    /// <summary>The page is written to disk and opened in the standard browser. It sends nothing, except the address question behind its own button.</summary>
    [RelayCommand] void TestBrowser()
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS", "browser-test.html");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var r = new StreamReader(typeof(PrivacyVm).Assembly.GetManifestResourceStream("browser-test.html")!))
                File.WriteAllText(file, r.ReadToEnd().Replace("__LANG__", Loc.Language.Code == "ar" ? "ar" : "en", StringComparison.Ordinal));
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { Error = e.Message; }
    }
}

public sealed partial class SecurityVm(ShellVm s) : PageVm(s, "Security status", "\uEA18")
{
    public ObservableCollection<Row<SecurityCheck>> Checks { get; } = [];
    public ObservableCollection<Row<SecurityAlert>> Alerts { get; } = [];
    [ObservableProperty] Row<SecurityAlert>? _selected;
    [ObservableProperty] string _summary = Loc.T("Loading…");
    [ObservableProperty] bool _showKnown;
    [ObservableProperty] int _bad, _tips, _fine;
    [ObservableProperty] bool? _good;
    [ObservableProperty] WeekReport? _week;
    DateTime _weekNext;

    public override async Task LoadAsync() { await TickAsync(); await WeekAsync(); }

    /// <summary>The last seven days, from what this PC recorded anyway.</summary>
    async Task WeekAsync()
    {
        if (DateTime.UtcNow < _weekNext) return;
        var now = DateTimeOffset.Now;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var blocked = await Api.GetAsync<List<BlockedConnection>>("history.blocked", new HistoryQuery(Since: now.AddDays(-7), Limit: WeekReport.Most));
        var days = (await Api.GetAsync<UsageDaysReport>("usage.days", new UsageDaysRequest(today.AddDays(-6), today))).Days;
        Week = WeekReport.Of(now, blocked, _status?.Alerts ?? [], await Api.GetAsync<List<LanDevice>>("lan.devices"), days);
        _weekNext = DateTime.UtcNow.AddMinutes(1);
    }
    SecurityStatus? _status;

    public override async Task TickAsync() => Show(await Api.GetAsync<SecurityStatus>("security"));
    void Show(SecurityStatus x)
    {
        var checks = x.Checks.OrderBy(c => c.Level switch { CheckLevel.Warning => 0, CheckLevel.Advice => 1, CheckLevel.Unknown => 2, CheckLevel.Info => 3, _ => 4 }).ThenBy(c => c.Area).ToList();
        // The order carries meaning here, so a changed order builds the list again.
        if (!checks.Select(c => c.Id).SequenceEqual(Checks.Select(r => r.Data.Id))) Checks.Clear();
        Checks.Sync(checks, c => c.Id);
        Alerts.Sync(x.Alerts.Where(a => ShowKnown || !a.Known), a => a.Id);
        _status = x;
        int bad = checks.Count(c => c.Level == CheckLevel.Warning), tips = checks.Count(c => c.Level == CheckLevel.Advice);
        (Bad, Tips, Fine, Good) = (bad, tips, checks.Count(c => c.Level == CheckLevel.Good), x.ScannedAt is null ? null : bad == 0);
        Summary = x.ScannedAt is null ? Loc.T("The first check is running…")
            : Loc.T("{0} problems, {1} tips, {2} checks. Last look: {3}").Replace("{0}", bad.ToString(CultureInfo.InvariantCulture)).Replace("{1}", tips.ToString(CultureInfo.InvariantCulture)).Replace("{2}", checks.Count.ToString(CultureInfo.InvariantCulture)).Replace("{3}", x.ScannedAt.Value.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
    }
    partial void OnShowKnownChanged(bool value) => _ = Run(TickAsync);

    [RelayCommand] Task Scan() => Run(async () => Show(await Api.GetAsync<SecurityStatus>("security.scan")));
    [RelayCommand] void OpenPage(SecurityCheck c) { if (c.Page is { } p) Shell.OpenPage(p); }
    SecurityAlert Picked => Selected?.Data ?? throw new NexusException(Loc.T("Select an alert first."));
    [RelayCommand] Task Know() => Run(async () => { var a = Picked; await Api.DoAsync("security.alert", new AlertRequest(a.Id, !a.Known)); await TickAsync(); }, "Saved.");
    [RelayCommand] Task Block() => Run(async () =>
    {
        var a = Picked;
        if (a.Kind is AlertKind.DangerousSite or AlertKind.DangerousAddress) throw new NexusException(Loc.T("This is already blocked."));
        if (!SecurityAlert.HasFile(a.Kind)) throw new NexusException(Loc.T("There is no program to block here. The reason says what to do."));
        if (!await Preview("app.block", false, Path.GetFileName(a.Subject))) return;
        await Api.DoAsync("app.access", new SetAccessRequest(a.Subject, AppAccess.Blocked, null));
        Info = Loc.T("Saved.");
    });
    [RelayCommand] void ShowFile() { if (Selected?.Data is { } a && SecurityAlert.HasFile(a.Kind) && File.Exists(a.Subject)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{a.Subject}\"") { UseShellExecute = false })?.Dispose(); }
}

public sealed partial class ExposureVm(ShellVm s) : PageVm(s, "Network exposure", "\uE968")
{
    static readonly HashSet<string> Ids = ["host-name", "ipv6-id", "rdp", "smb1", "proxy", "tls"];
    public ObservableCollection<Row<Listener>> Listeners { get; } = [];
    public ObservableCollection<Row<SecurityCheck>> Checks { get; } = [];
    [ObservableProperty] MtuResult? _mtu;
    [ObservableProperty] bool _testing;

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        var x = await Api.GetAsync<SecurityStatus>("security");
        Listeners.Sync(x.Listeners, l => (l.Port, l.Program));
        Checks.Sync(x.Checks.Where(c => Ids.Contains(c.Id) || c.Id.StartsWith("network:", StringComparison.Ordinal)), c => c.Id);
        Mtu = x.Mtu;
    }
    [RelayCommand] Task TestMtu() => Run(async () => { Testing = true; try { Mtu = await Api.GetAsync<MtuResult>("security.mtu", null, 90); } finally { Testing = false; } });
    [RelayCommand] void Export() => Ui.ExportCsv("nexus-open-ports", ["Port", "Usual use", "Program", "File"], Listeners.Select(l => l.Data).Select(l => new object?[] { l.Port, l.Service, l.Program, l.Path }));
}

/// <summary>Reads one setting of the browsers of this user, and nothing else of them.</summary>
public static class Browsers
{
    /// <summary>Replaced for pictures with sample data.</summary>
    public static Func<IReadOnlyList<string>> WithOwnDns { get; set; } = Find;
    static IReadOnlyList<string> Find()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), firefox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles");
        List<string> found = [];
        foreach (var (name, folder) in new[] { ("Chrome", @"Google\Chrome"), ("Edge", @"Microsoft\Edge"), ("Brave", @"BraveSoftware\Brave-Browser") })
            if (Text(Path.Combine(local, folder, "User Data", "Local State")) is { } t && BrowserDns.ChromiumBypasses(t)) found.Add(name);
        try { if (Directory.Exists(firefox) && Directory.EnumerateDirectories(firefox).Any(d => Text(Path.Combine(d, "prefs.js")) is { } t && BrowserDns.FirefoxBypasses(t))) found.Add("Firefox"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }
    /// <summary>The browser may be writing the file.</summary>
    static string? Text(string file)
    {
        try { if (!File.Exists(file)) return null; using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); if (s.Length > 20_000_000) return null; using var r = new StreamReader(s); return r.ReadToEnd(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

public sealed partial class BlocklistVm(ShellVm s) : PageVm(s, "Blocklists", "\uE8F8")
{
    public ObservableCollection<Row<BlocklistStatus>> Lists { get; } = [];
    [ObservableProperty] SecurityStatus? _status;
    [ObservableProperty] string _site = "";
    /// <summary>Ready-made selections. The single lists are below.</summary>
    public IReadOnlyList<Way> Levels { get; } =
    [
        new(PrivacyLevel.Off, Loc.T("Off"), Loc.T("Nothing is blocked by lists.")),
        new(PrivacyLevel.Basic, Loc.T("Basic"), Loc.T("Known phishing and malware sites. Hardly ever blocks something that you need.")),
        new(PrivacyLevel.Balanced, Loc.T("Balanced"), Loc.T("Also ads, trackers, and usage data of Windows and Office. Good for most people.")),
        new(PrivacyLevel.Strict, Loc.T("Strict"), Loc.T("The long lists. Some sites or programs may miss a part until you allow it.")),
        new(PrivacyLevel.Aggressive, Loc.T("Aggressive"), Loc.T("Everything that is known as an ad, a tracker or a popup. Expect to allow a site now and then.")),
    ];
    public string? PauseText => Status?.PausedUntil is { } u ? Loc.T("The lists pause until {0}.").Replace("{0}", u.LocalDateTime.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)) : null;
    public bool Paused => Status?.PausedUntil is not null;
    void ShowLevel(bool force) { foreach (var l in Levels) { bool on = l.Value.Equals(Status?.Level); if (force) l.On = false; l.On = on; } OnPropertyChanged(nameof(PauseText)); OnPropertyChanged(nameof(Paused)); }
    [RelayCommand] Task SetLevel(Way c) => Run(async () =>
    {
        try
        {
            var level = (PrivacyLevel)c.Value;
            if (level == Status?.Level || level != PrivacyLevel.Off && (level == PrivacyLevel.Aggressive || level > (Status?.Level ?? PrivacyLevel.Off)) && !await Preview("blocklist", false, c.Name)) return;
            await Api.DoAsync("security.level", new LevelRequest(level), 60);
        }
        finally { await TickAsync(); ShowLevel(true); }
    });
    [RelayCommand] Task Pause(string minutes) => Run(async () => { await Api.DoAsync("security.lists.pause", new PauseRequest(double.Parse(minutes, System.Globalization.CultureInfo.InvariantCulture))); await TickAsync(); });

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        Ads = Shell.Browser.Ads;
        if (DateTime.UtcNow >= _look) { _look = DateTime.UtcNow.AddSeconds(30); var own = await Task.Run(Browsers.WithOwnDns); Bypass = own.Count == 0 ? null : Loc.T("The lists do not reach {0}: it asks an encrypted DNS of its own.").Replace("{0}", string.Join(Loc.Rtl ? "، " : ", ", own.Select(Loc.Ltr))); }
        Status = await Api.GetAsync<SecurityStatus>("security");
        Lists.Sync(Status.Lists, l => l.Id);
        ShowLevel(false);
    }
    DateTime _look;
    /// <summary>Browsers of this user that go past the lists. Null when there is none.</summary>
    [ObservableProperty] string? _bypass;
    /// <summary>The blocker inside Chrome reaches what a list of names cannot, so its state stands here too.</summary>
    [ObservableProperty] AdState? _ads;
    [RelayCommand] void OpenRequests() => Shell.OpenPage(PageId.Requests);
    async Task Save(BlocklistSettings s) { try { await Api.DoAsync("security.lists", s); } finally { await TickAsync(); } }

    [RelayCommand] Task Toggle(BlocklistStatus l) => Run(async () =>
    {
        var cur = (await Api.GetAsync<SecurityStatus>("security")).Blocklist;
        if (!l.On && !await Preview("blocklist", false, Loc.T(l.Name))) { await TickAsync(); return; }
        await Save(cur with { Lists = l.On ? [.. cur.Lists.Where(x => x != l.Id)] : [.. cur.Lists, l.Id] });
    });
    [RelayCommand] Task UpdateLists() => Run(async () => { await Api.GetAsync<SecurityStatus>("security.lists.update", null, 150); await TickAsync(); });
    [RelayCommand] Task Allow() => Run(async () =>
    {
        if (!DomainPattern.TryNormalizeHost(Site.Trim(), out var host)) throw new NexusException(Loc.T("Enter a valid domain."));
        var cur = (await Api.GetAsync<SecurityStatus>("security")).Blocklist;
        await Save(cur with { Allowed = [.. cur.Allowed.Where(a => a != host), host] });
        Site = "";
    }, "Saved.");
    [RelayCommand] Task Forbid(string host) => Run(async () => { var cur = (await Api.GetAsync<SecurityStatus>("security")).Blocklist; await Save(cur with { Allowed = [.. cur.Allowed.Where(a => a != host)] }); });
    [RelayCommand] void OpenDns() => Shell.OpenPage(PageId.Dns);
}
