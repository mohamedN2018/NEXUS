using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>A place that the program talked to, with its part of the traffic.</summary>
public sealed record Destination(string Name, string Country, double Bytes, double Most);

/// <summary>Everything about the chosen program in one place: speed, destinations, rules and what its file says about itself.</summary>
public sealed partial class AppsVm
{
    const int Kept = 90;
    readonly Dictionary<string, Queue<(DateTime At, double Down, double Up)>> _past = [];
    string? _wanted, _asked;
    DateTime _next;

    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] IReadOnlyList<Destination>? _destinations;
    [ObservableProperty] IReadOnlyList<string>? _rulesOf;
    [ObservableProperty] string? _company;
    public bool HasFile => Selected?.Data.ExecutablePath is not null;

    /// <summary>Opens the details of one program, also when its row is not read yet.</summary>
    public async Task OpenAsync(string key)
    {
        (Search, _wanted) = ("", key);
        try { await TickAsync(); } catch (NexusException e) { Error = e.Message; }
    }

    void Remember(List<AppTraffic> all)
    {
        var now = DateTime.Now;
        foreach (var a in all)
        {
            if (!_past.TryGetValue(a.Key, out var q)) _past[a.Key] = q = new();
            q.Enqueue((now, a.DownloadBps ?? 0, a.UploadBps ?? 0));
            while (q.Count > Kept) q.Dequeue();
        }
        foreach (var k in _past.Keys.Except(all.Select(a => a.Key)).ToList()) _past.Remove(k);
        if (_wanted is { } w && _rows.FirstOrDefault(r => r.Data.Key == w) is { } row) { _wanted = null; Selected = row; }
        Draw();
    }

    partial void OnSelectedChanged(Row<AppTraffic>? value)
    {
        OnPropertyChanged(nameof(HasFile));
        // Another row object of the same program changes nothing below.
        if (value?.Data.Key == _asked) { Draw(); return; }
        (_asked, Destinations, RulesOf, Company, _next) = (value?.Data.Key, null, null, CompanyOf(value?.Data.ExecutablePath), default);
        Draw();
        if (value is not null) _ = Details();
    }

    void Draw()
    {
        var q = Selected is { } s && _past.TryGetValue(s.Data.Key, out var x) ? x.ToList() : [];
        Chart = [new(Loc.T("Download"), "NxDown", [.. q.Select(p => new ChartPoint(p.At, p.Down))]), new(Loc.T("Upload"), "NxUp", [.. q.Select(p => new ChartPoint(p.At, p.Up))])];
    }

    /// <summary>Written by whoever made the file, so it is a hint and no proof.</summary>
    static string? CompanyOf(string? path)
    {
        if (!AppIcon.Readable(path)) return null;
        try { return FileVersionInfo.GetVersionInfo(path!).CompanyName is { Length: > 0 } c ? c.Trim() : null; } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The history and the rules of the program. They change slowly, so they are read every 15 seconds only.</summary>
    async Task Details()
    {
        if (Selected?.Data is not { } app || DateTime.UtcNow < _next) return;
        _next = DateTime.UtcNow.AddSeconds(15);
        try
        {
            string? path = app.ExecutablePath;
            var talks = path is null ? [] : await Api.GetAsync<List<Talk>>("talks", new TalkRequest(path, 24));
            bool Mine(string? p) => path is not null && string.Equals(p, path, StringComparison.OrdinalIgnoreCase);
            var blocks = (await Api.GetAsync<List<FirewallRule>>("rules")).Where(r => r.Enabled && Mine(r.ApplicationPath)).Select(r => $"{Loc.Name(r.Action)}: {Loc.Data(r.Name)}");
            var limits = (await Api.GetAsync<TrafficStatus>("traffic")).Policies.Where(p => p.Policy.Enabled && Mine(p.Policy.Path)).Select(p => Text(p.Policy));
            var quotas = (await Api.GetAsync<List<QuotaStatus>>("quotas")).Where(q => q.Policy.Enabled && Mine(q.Policy.Path)).Select(q => $"{Loc.T("Allowance")}: {Ui.Bytes(q.Used)} / {Ui.Bytes(q.Policy.LimitBytes)}");
            if (Selected?.Data.Key != app.Key) return; // Another program was chosen meanwhile.
            var places = talks.GroupBy(t => t.Domain ?? t.Address).Select(g => (Name: g.Key, g.First().Address, Bytes: (double)g.Sum(t => t.Sent + t.Received))).OrderByDescending(g => g.Bytes).Take(6).ToList();
            Destinations = [.. places.Select(p => new Destination(p.Name, (string)new FormatConverter().Convert(p.Address, typeof(string), "country", CultureInfo.InvariantCulture)!, p.Bytes, Math.Max(1, places[0].Bytes)))];
            RulesOf = [.. blocks, .. limits, .. quotas];
        }
        catch (NexusException e) { Error = e.Message; }
    }

    static string Text(TrafficPolicy p)
    {
        if (p.Exempt) return Loc.T("Full speed, no limits");
        List<string> parts = [];
        if (p.LimitDown is { } d) parts.Add("↓ " + Ui.Mbit(d));
        if (p.LimitUp is { } u) parts.Add("↑ " + Ui.Mbit(u));
        if (p.Priority is { } x) parts.Add(Loc.Name(x));
        return $"{Loc.T("Speed")}: {string.Join("  ·  ", parts)}";
    }

    [RelayCommand] void CloseDetails() => Selected = null;
    [RelayCommand] void ShowFile() { if (Selected?.Data.ExecutablePath is { } p && File.Exists(p)) using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{p}\""))) { } else Error = Loc.T("The application file was not found."); }
}
