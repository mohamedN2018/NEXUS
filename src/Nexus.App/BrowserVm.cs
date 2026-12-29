using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

/// <summary>Lives as long as the program, so that requests are kept while the window is closed or rebuilt.</summary>
public sealed class BrowserRecorder : IDisposable
{
    BrowserReceiver? _receiver;
    public static string Extension => Path.Combine(AppContext.BaseDirectory, "browser-extension");
    public RequestLog Log { get; } = new(TimeProvider.System);
    public bool On => _receiver is not null;
    public bool Connected => _receiver?.Clients > 0;
    public string? Error => _receiver?.Error;

    public void TurnOn()
    {
        if (On) return;
        BrowserSetup.Register(Path.Combine(AppContext.BaseDirectory, "Nexus.BrowserBridge.exe"));
        using var me = WindowsIdentity.GetCurrent();
        _receiver = new BrowserReceiver(Log, me.User!);
        _receiver.Start();
    }
    /// <summary>At program start a problem is only traced; the page shows that the feature is off.</summary>
    public void TryTurnOn() { try { TurnOn(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.TraceError(e.ToString()); } }
    public void TurnOff() { Dispose(); BrowserSetup.Unregister(); Log.Clear(); Log.ForgetAds(); }
    public AdState Ads => AdState.Of(this);
    public void Dispose() { _receiver?.Dispose(); _receiver = null; }
}

/// <summary>The ad blocker of the extension in one sentence.</summary>
public sealed record AdState(FeatureState State, string Text)
{
    public static AdState Of(BrowserRecorder r)
    {
        if (!r.On) return new(FeatureState.Off, Loc.T("Not connected with this window. Add the extension once, and Chrome removes ads by itself, also when NEXUS is closed."));
        if (r.Log.Ads is not { } a) return r.Connected
            ? new(FeatureState.NeedsSetup, Loc.T("Chrome still runs the older extension without the ad blocker. Open chrome://extensions and press the round arrow at NEXUS once, or start Chrome again."))
            : new(FeatureState.NeedsSetup, Loc.T("Chrome is closed, or the extension is not added yet."));
        if (!a.On) return new(FeatureState.Off, Loc.T("Switched off in Chrome. The icon of NEXUS beside the address turns it on."));
        if (a.Rules + a.Domains == 0) return new(a.Error is null ? FeatureState.Ready : FeatureState.Error, a.Error is null ? Loc.T("The lists are being downloaded…") : Loc.T("The lists could not be downloaded.") + " " + Loc.Ltr(a.Error));
        static string N(double n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        return new(FeatureState.Active, Loc.T("Blocked so far: {0}. Known: {1} rules and {2} domains.").Replace("{0}", N(a.Blocked)).Replace("{1}", N(a.Rules)).Replace("{2}", N(a.Domains)));
    }
}

public sealed record Choice(string? Value, string Label);

public sealed partial class BrowserVm : PageVm
{
    const int Shown = 1000;
    static readonly SiteSummary Everything = new("", SiteCategory.Unclassified, 0, 0, 0, [], default);
    BrowserRecorder Recorder => Shell.Browser;
    long _seen = -1;
    bool _updating;

    public ObservableCollection<Row<SiteSummary>> SiteRows { get; } = [new(Everything)];
    public ObservableCollection<Row<BrowserRequest>> Rows { get; } = [];
    public ObservableCollection<Choice> Countries { get; } = [new(null, Loc.T("All countries"))];
    public IReadOnlyList<Choice> Kinds { get; } = [new(null, Loc.T("All kinds of sites")), .. Enum.GetValues<SiteCategory>().Select(c => new Choice(c.ToString(), Loc.Name(c))).OrderBy(c => c.Label, StringComparer.CurrentCulture)];

    [ObservableProperty] Row<SiteSummary>? _site;
    [ObservableProperty] Row<BrowserRequest>? _selected;
    [ObservableProperty] Choice _country;
    [ObservableProperty] Choice _kind;
    [ObservableProperty] string _search = "";
    [ObservableProperty] bool _paused;
    [ObservableProperty] bool _on;
    [ObservableProperty] bool _connected;
    /// <summary>The extension has never reported since the feature was turned on.</summary>
    [ObservableProperty] bool _needsSetup;
    [ObservableProperty] bool _listening;
    [ObservableProperty] FeatureState _link;
    [ObservableProperty] string? _exposure;
    [ObservableProperty] string? _summary;
    [ObservableProperty] AdState? _ads;
    public string Folder => BrowserRecorder.Extension;
    public string Source => Loc.T($"Server locations are estimates from DB-IP.com data of {GeoIp.Default.Month}. Large networks answer from the nearest place.");

    public BrowserVm(ShellVm s) : base(s, "Chrome Requests", "\uE774") { (_country, _kind, _site) = (Countries[0], Kinds[0], SiteRows[0]); _on = Recorder.On; }

    // While the lists are renewed WPF selects null for a moment; that is not the user's choice.
    partial void OnSiteChanged(Row<SiteSummary>? value) { if (!_updating) _ = Refresh(true); }
    partial void OnCountryChanged(Choice value) { if (!_updating) _ = Refresh(true); }
    partial void OnKindChanged(Choice value) => _ = Refresh(true);
    partial void OnSearchChanged(string value) => _ = Refresh(true);
    public override Task LoadAsync() => Refresh(true);
    public override Task TickAsync() => Refresh(false);

    async Task Refresh(bool force)
    {
        (On, Connected, Ads) = (Recorder.On, Recorder.Connected, Recorder.Ads);
        NeedsSetup = On && !Connected && Recorder.Log.Count == 0;
        (Listening, Link) = (On && !NeedsSetup, Connected ? FeatureState.Active : FeatureState.NeedsSetup);
        if (Recorder.Error is { } e) Error = Loc.T(e);
        Exposure = Describe(Shell.Snap);
        long version = Recorder.Log.Version;
        if (!force && (Paused || version == _seen)) return;
        _seen = version;
        string? site = Site?.Data.Site is { Length: > 0 } x ? x : null, country = Country?.Value, search = Search.Trim();
        SiteCategory? kind = Kind?.Value is { } k ? Enum.Parse<SiteCategory>(k) : null;
        bool Match(BrowserRequest r) => (country is null || r.Country == country) && (kind is null || r.Category == kind) && (search.Length == 0 || new[] { r.Address, r.Ip, r.Owner, r.Site, r.Country is { } c ? GeoIp.Name(c, Loc.IsArabic) : null }.Any(t => t?.Contains(search, StringComparison.OrdinalIgnoreCase) == true));
        var log = Recorder.Log;
        var (sites, rows, all) = await Task.Run(() => (log.BySite(), log.Latest(site, Match, Shown), log.Latest(site)));
        if (version != log.Version && !Paused) _seen = -1; // More arrived meanwhile; the next tick shows it.
        _updating = true;
        try
        {
            string? keep = Site?.Data.Site;
            SiteRows.Sync(sites.Prepend(Everything with { Requests = sites.Sum(s => s.Requests), ThirdParties = sites.Count }), s => s.Site);
            Site = SiteRows.FirstOrDefault(r => r.Data.Site == keep) ?? SiteRows[0];
            var counts = RequestLog.Countries(all);
            var next = counts.Where(c => c.Country is not null).Select(c => new Choice(c.Country, $"{GeoIp.Name(c.Country!, Loc.IsArabic)} ({c.Requests})")).Prepend(new Choice(null, Loc.T("All countries"))).ToList();
            if (!next.SequenceEqual(Countries)) { Countries.Clear(); foreach (var c in next) Countries.Add(c); }
            Country = Countries.FirstOrDefault(c => c.Value == country) ?? Countries[0];
            // Rows are added and removed one by one, so the list neither jumps nor loses the selection while it is read.
            var chosen = Selected?.Data.Id;
            var wanted = rows.Select(r => r.Id).ToHashSet();
            if (Rows.Count == 0 || !Rows.Any(r => wanted.Contains(r.Data.Id))) { Rows.Clear(); foreach (var r in rows) Rows.Add(new(r)); }
            else
            {
                for (int i = Rows.Count - 1; i >= 0; i--) if (!wanted.Contains(Rows[i].Data.Id)) Rows.RemoveAt(i);
                // Both lists have the same order now, so every difference is a new row.
                for (int i = 0; i < rows.Count; i++) if (i >= Rows.Count || Rows[i].Data.Id != rows[i].Id) Rows.Insert(i, new(rows[i]));
            }
            Selected = chosen is null ? null : Rows.FirstOrDefault(r => r.Data.Id == chosen);
            int places = counts.Count(c => c.Country is not null), open = all.Count(r => r.Exposed);
            Summary = all.Count == 0 ? null : string.Join("  ·  ", new[] { Loc.T($"Requests: {all.Count}"), Loc.T($"Countries: {places}"), open == 0 ? Loc.T("All encrypted") : Loc.T($"Not encrypted: {open}"), rows.Count == Shown ? Loc.T($"Newest {Shown} shown") : null }.OfType<string>());
        }
        finally { _updating = false; }
    }

    /// <summary>Who else can see these requests now. It follows from the running tunnel and DNS state, not from the chosen mode.</summary>
    static string? Describe(DashboardSnapshot? s) => s switch
    {
        null => null,
        { Tunnel: { State: TunnelState.Up, Nature: TunnelNature.ExternalWireGuard or TunnelNature.ExternalProxy } } => Loc.T("Outside this PC: your internet provider sees only the tunnel server, and websites see that server's address. Programs or sites that a rule sends directly are not covered."),
        { Dns: { Encrypted: true, SystemUsesProxy: true } } => Loc.T("Outside this PC: page content and DNS questions are encrypted, but your internet provider still sees the server addresses and usually the site names. Only a VPN server hides those."),
        _ => Loc.T("Outside this PC: page content is encrypted, but your internet provider sees the server addresses and the site names. A VPN server hides them; Private DNS hides only the DNS questions."),
    };

    [RelayCommand] Task TurnOn() => Run(() =>
    {
        try { Recorder.TurnOn(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new NexusException(Loc.T(e.Message)); }
        Shell.SetBrowser(true);
        return Refresh(true);
    });
    [RelayCommand] Task TurnOff() => Run(async () =>
    {
        if (!await Confirm("Turn this off and forget the listed requests? You can also remove the extension in Chrome.")) return;
        Recorder.TurnOff();
        Shell.SetBrowser(false);
        await Refresh(true);
    });
    [RelayCommand] Task Clear() { Recorder.Log.Clear(); return Refresh(true); }
    [RelayCommand] void OpenFolder() { using var _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Folder}\"") { UseShellExecute = true }); }
    [RelayCommand] void CopyFolder() => Copy(Folder);
    [RelayCommand] void CopyExtensionsPage() => Copy("chrome://extensions");
    void Copy(string text) { try { Clipboard.SetText(text); Info = Loc.T("Copied."); } catch (System.Runtime.InteropServices.COMException) { Error = Loc.T("The clipboard is in use. Try again."); } }
    [RelayCommand] void Export()
    {
        string? site = Site?.Data.Site is { Length: > 0 } x ? x : null;
        if (Ui.ExportCsv("chrome-requests", ["Time", "Open site", "Address", "Method", "Type", "Country", "Server address", "Network owner", "Kind of site", "Status", "Error", "Milliseconds", "From browser store", "Encrypted"],
            Recorder.Log.Latest(site).Select(r => new object?[] { r.At, r.Site, r.Address, r.Method, r.Kind.ToString(), r.Country, r.Ip, r.Owner, r.Category.ToString(), r.Status, r.Error, r.DurationMs, r.FromCache, r.Encrypted }))) Info = Loc.T("Exported.");
    }
}
