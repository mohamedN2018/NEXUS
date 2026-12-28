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
                File.WriteAllText(file, r.ReadToEnd().Replace("__LANG__", Loc.IsArabic ? "ar" : "en", StringComparison.Ordinal));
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
    [ObservableProperty] string _summary = "";
    [ObservableProperty] bool _showKnown;

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync() => Show(await Api.GetAsync<SecurityStatus>("security"));
    void Show(SecurityStatus x)
    {
        var checks = x.Checks.OrderBy(c => c.Level switch { CheckLevel.Warning => 0, CheckLevel.Advice => 1, CheckLevel.Unknown => 2, CheckLevel.Info => 3, _ => 4 }).ThenBy(c => c.Area).ToList();
        // The order carries meaning here, so a changed order builds the list again.
        if (!checks.Select(c => c.Id).SequenceEqual(Checks.Select(r => r.Data.Id))) Checks.Clear();
        Checks.Sync(checks, c => c.Id);
        Alerts.Sync(x.Alerts.Where(a => ShowKnown || !a.Known), a => a.Id);
        int bad = checks.Count(c => c.Level == CheckLevel.Warning), tips = checks.Count(c => c.Level == CheckLevel.Advice);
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
        if (a.Kind == AlertKind.DangerousSite) throw new NexusException(Loc.T("This site is already blocked."));
        if (!Confirm("Block this program from the network? You can allow it again under Applications.")) return;
        await Api.DoAsync("app.access", new SetAccessRequest(a.Subject, AppAccess.Blocked, null));
        Info = Loc.T("Saved.");
    });
    [RelayCommand] void ShowFile() { if (Selected?.Data is { Kind: not AlertKind.DangerousSite } a && File.Exists(a.Subject)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{a.Subject}\"") { UseShellExecute = false })?.Dispose(); }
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

public sealed partial class BlocklistVm(ShellVm s) : PageVm(s, "Blocklists", "\uE8F8")
{
    public ObservableCollection<Row<BlocklistStatus>> Lists { get; } = [];
    [ObservableProperty] SecurityStatus? _status;
    [ObservableProperty] string _site = "";

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        Status = await Api.GetAsync<SecurityStatus>("security");
        Lists.Sync(Status.Lists, l => l.Id);
    }
    async Task Save(BlocklistSettings s) { try { await Api.DoAsync("security.lists", s); } finally { await TickAsync(); } }

    [RelayCommand] Task Toggle(BlocklistStatus l) => Run(async () =>
    {
        var cur = (await Api.GetAsync<SecurityStatus>("security")).Blocklist;
        if (!l.On && !Confirm("NEXUS downloads this public list from GitHub now and once a day. GitHub sees your address, but not which sites you open: those are compared on this PC only.\n\nTurn the list on?")) { await TickAsync(); return; }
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
    [RelayCommand] void OpenDns() => Shell.OpenPage(6);
}
