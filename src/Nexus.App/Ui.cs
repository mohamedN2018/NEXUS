using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

/// <summary>Stable row object around an immutable record: data changes, selection and sorting stay.</summary>
public sealed class Row<T>(T data) : ObservableObject
{
    T _data = data;
    public T Data { get => _data; set { _data = value; OnPropertyChanged(nameof(Data)); } }
}

public static class Ui
{
    public static void Sync<T>(this ObservableCollection<Row<T>> rows, IEnumerable<T> items, Func<T, object> key)
    {
        var next = new Dictionary<object, T>();
        foreach (var i in items) next[key(i)] = i;
        for (int i = rows.Count - 1; i >= 0; i--)
            if (next.Remove(key(rows[i].Data), out var v)) rows[i].Data = v; else rows.RemoveAt(i);
        foreach (var v in next.Values) rows.Add(new Row<T>(v));
    }

    public static string Bytes(double? n)
    {
        if (n is not { } v) return "—";
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1024; i++; }
        return Loc.Ltr($"{v.ToString(i > 0 && v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture)} {u[i]}");
    }
    public static string Rate(double? bitsPerSecond) => bitsPerSecond is { } b ? Loc.Ltr(Bytes(b / 8).Trim(Loc.LeftToRight) + "/s") : "—";
    /// <summary>Line and limit speeds are sold and set in megabits, so they are shown that way.</summary>
    public static string Mbit(double bps) => bps >= 1e9 ? Loc.Ltr((bps / 1e9).ToString("0.##", CultureInfo.InvariantCulture) + " Gbit/s") : Loc.Ltr((bps / 1e6).ToString(bps < 1e7 ? "0.##" : bps < 1e8 ? "0.#" : "0", CultureInfo.InvariantCulture) + " Mbit/s");
    public static string Ms(double? ms) => ms is { } v ? Loc.Ltr(v.ToString("0", CultureInfo.InvariantCulture) + " ms") : "—";
    public static Brush Brush(string key) => (Brush)System.Windows.Application.Current.Resources[key];

    /// <summary>Writes JSON, or CSV that spreadsheet programs cannot mistake for formulas.</summary>
    public static bool ExportCsv(string name, string[] header, IEnumerable<object?[]> rows)
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmm}.csv", Filter = "CSV|*.csv|JSON|*.json" };
        if (d.ShowDialog() != true) return false;
        if (d.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(d.FileName, JsonSerializer.Serialize(rows.Select(r => header.Zip(r).ToDictionary(x => x.First, x => x.Second)), Readable));
            return true;
        }
        File.WriteAllLines(d.FileName, rows.Prepend(header).Select(Line), new UTF8Encoding(true));
        return true;
    }
    static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string Line(object?[] cells) => string.Join(',', cells.Select(c =>
    {
        var s = c switch { null => "", DateTimeOffset t => t.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => c.ToString()! };
        if (s.Length > 0 && c is string && s[0] is '=' or '+' or '-' or '@' or '\t') s = "'" + s;
        return s.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }));
}

/// <summary>One converter with named formats: {Binding X, Converter={StaticResource F}, ConverterParameter=bytes}.</summary>
public sealed class FormatConverter : IValueConverter
{
    public object? Convert(object? v, Type t, object? p, CultureInfo c)
    {
        double? n = v is IConvertible and not string and not bool and not Enum ? System.Convert.ToDouble(v, CultureInfo.InvariantCulture) : null;
        return (string?)p switch
        {
            "bytes" => Ui.Bytes(n), "rate" => Ui.Rate(n), "ms" => Ui.Ms(n), "lat" => n is { } l && l < 10 ? Loc.Ltr(l.ToString("0.0", CultureInfo.InvariantCulture) + " ms") : Ui.Ms(n),
            "pct" => n is { } x ? x.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—",
            "time" => v is DateTimeOffset d ? d.LocalDateTime.ToString(d.LocalDateTime.Date == DateTime.Today ? "HH:mm:ss" : "MM-dd HH:mm", CultureInfo.InvariantCulture) : "—",
            "file" => v is string f ? Path.GetFileName(f) : "—",
            "loc" => v switch { null or "" => "—", Enum e => Loc.Name(e), true => Loc.T("Yes"), false => Loc.T("No"), _ => Loc.T(v.ToString()!) },
            "profile" => Loc.T(v is GamingProfile g ? Loc.Name(g) : "Standard profile"),
            "note" => v is string { Length: > 0 } text ? Loc.Data(text) : "",
            "source" => Loc.T(v switch
            {
                LatencySource.Connection => "measured by Windows on the game’s own connection", LatencySource.Ping => "estimate: ping to the same server address, not the ping that the game itself shows",
                LatencySource.TestPoint => "test point, not a game server", _ => "not measured yet",
            }),
            "seen" => Ui.Brush(v switch { Seen.No => "NxGood", Seen.Partly => "NxWarn", _ => "NxInk" }),
            // Names of programs and services in a list may be fixed texts or data; unknown ones stay as they are.
            "maybe" => v is string { Length: > 0 } any ? Loc.T(any) : "—",
            "dash" when v is TransportProtocol tp => tp.ToString().ToUpperInvariant(),
            "dash" => v is null or "" ? "—" : System.Convert.ToString(v, CultureInfo.InvariantCulture),
            "vis" => v is null or false or "" or 0 ? Visibility.Collapsed : Visibility.Visible,
            "invis" => v is null or false or "" or 0 ? Visibility.Visible : Visibility.Collapsed,
            "not" => v is not true,
            "has" => v is not null,
            "device" => v is LanDevice d1 ? d1.Kind switch
            {
                DeviceKind.Phone => "\uE8EA", DeviceKind.Tablet => "\uE70A", DeviceKind.Computer => "\uE977", DeviceKind.Laptop => "\uE7F8", DeviceKind.Television => "\uE7F4", DeviceKind.GameConsole => "\uE7FC", DeviceKind.Printer => "\uE749",
                DeviceKind.Camera => "\uE722", DeviceKind.Speaker => "\uE7F5", DeviceKind.SmartHome => "\uE80F", DeviceKind.Storage => "\uEDA2", DeviceKind.NetworkDevice => "\uE704", _ => d1.IsGateway ? "\uE704" : d1.IsThisPc ? "\uE977" : "\uE703",
            } : "",
            "devicename" => v is LanDevice d2 ? d2.OwnName is { Length: > 0 } own ? own : d2.IsThisPc ? Loc.T("This PC") : d2.IsGateway ? Loc.T("Router") : d2.HostName is { Length: > 0 } host ? Loc.Data(host) : d2.Manufacturer is { Length: > 0 } maker ? Loc.Data(maker) : Loc.T("Unknown device") : "—",
            "event" => v switch { NotificationKind.NewApplication => "\uE71D", NotificationKind.WebsiteDown or NotificationKind.WebsiteRecovered => "\uE774", NotificationKind.TunnelDown or NotificationKind.TunnelUp => "\uE705", NotificationKind.QuotaWarning or NotificationKind.QuotaReached => "\uE9F9", NotificationKind.SecurityAlert => "\uE7BA", NotificationKind.Device => "\uE703", NotificationKind.Automation => "\uE945", NotificationKind.Error => "\uEA39", _ => "\uE946" },
            // A shield with a check, with an exclamation mark, or empty.
            "shield" => v switch { true => "\uEA18", false => "\uE7BA", _ => "\uE7B3" },
            "country" => Place(v as GeoInfo ?? GeoIp.Default.Find(v as string)),
            "owner" => (v as GeoInfo ?? GeoIp.Default.Find(v as string))?.Owner ?? "—",
            "result" when v is BrowserRequest q => q.FromCache ? Loc.T("Cached") : q.Error ?? q.Status?.ToString(CultureInfo.InvariantCulture) ?? "—",
            "scope" when v is TrafficPolicy r => string.Join("  ·  ", new[] { r.Exempt ? Loc.T("Full speed, no limits") : null, r.Share == LimitShare.Connection && r.Limits ? Loc.T("For each connection") : null, r.Protocol?.ToString().ToUpperInvariant(), r.Hosts.Count > 0 ? Loc.Ltr(string.Join(", ", r.Hosts)) : null, r.Addresses.Count > 0 ? Loc.Ltr(string.Join(", ", r.Addresses)) : null, r.Ports is { Length: > 0 } ports ? Loc.T("Port") + " " + Loc.Ltr(ports) : null }.OfType<string>()),
            "scoped" => v is TrafficPolicy { Exempt: false, Filtered: false, Share: LimitShare.Together } or null ? Visibility.Collapsed : Visibility.Visible,
            "mbit" => n is { } b ? Ui.Mbit(b) : "—",
            // The large sign on Home: only red when something is wrong would frighten, so everything that needs the user is a warning.
            "mood" => Ui.Brush(v switch { true => "NxGood", false => "NxWarn", _ => "NxMuted" }),
            "own" => v is PrivacyLevel.Own ? Visibility.Visible : Visibility.Collapsed,
            "none" => v is null ? Visibility.Visible : Visibility.Collapsed,
            "half" => v is double h ? h / 2 : double.PositiveInfinity,
            "gone" => v is true ? Visibility.Collapsed : Visibility.Visible,
            "tip" => v is string { Length: > 0 } r ? Loc.T(r) : null,
            "alert" => v is FeatureState.Attention or FeatureState.Error ? Visibility.Visible : Visibility.Collapsed,
            "status" => Ui.Brush(v switch
            {
                SiteStatus.Up or FixStepResult.Passed or TunnelState.Up or AppAccess.Allowed or RuleAction.Allow or FeatureState.Active or CheckLevel.Good or Seen.No or NetworkCondition.Good or NetworkCondition.Busy or true => "NxGood",
                SiteStatus.Slow or TunnelState.Starting or TunnelState.Degraded or TunnelState.Stopping or AppAccess.Paused or FeatureState.Attention or FeatureState.NeedsSetup or CheckLevel.Advice or Seen.Partly or NetworkCondition.Congested or NetworkCondition.LocalProblem or NetworkCondition.OutsideProblem => "NxWarn",
                SiteStatus.Down or FixStepResult.Failed or TunnelState.Down or AppAccess.Blocked or RuleAction.Block or FeatureState.Error or CheckLevel.Warning or NetworkCondition.Offline or false => "NxBad",
                _ => "NxMuted",
            }),
            // Shape differs as well as colour, so state is readable without colour vision.
            "glyph" => v switch
            {
                SiteStatus.Up or FixStepResult.Passed or FeatureState.Active or FeatureState.Ready or CheckLevel.Good or NetworkCondition.Good or NetworkCondition.Busy or true => "\uE73E", CheckLevel.Advice => "\uE82F", CheckLevel.Unknown => "\uE9CE", Seen.Yes => "\uE7B3", Seen.Partly => "\uF19D", Seen.No => "\uED1A", FeatureState.Attention or CheckLevel.Warning or NetworkCondition.Congested or NetworkCondition.LocalProblem or NetworkCondition.OutsideProblem or FeatureState.NeedsSetup => "\uE7BA", FeatureState.Error or NetworkCondition.Offline => "\uEA39", FeatureState.Off => "\uE738", SiteStatus.Slow => "\uE823", SiteStatus.Down or FixStepResult.Failed or false => "\uE711",
                FixStepResult.Skipped => "\uE72A", _ => "\uE946",
            },
            _ => v,
        };
    }
    static string Place(GeoInfo? g) => g switch { { Local: true } => Loc.T("Local network"), { Country: { } c } => Loc.Country(c), _ => "—" };
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => (string?)p == "not" ? v is not true : Binding.DoNothing;
}
