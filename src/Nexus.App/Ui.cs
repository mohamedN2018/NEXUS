using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Nexus.Application;
using Nexus.Domain;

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
        return string.Create(CultureInfo.InvariantCulture, $"{(i == 0 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture))} {u[i]}");
    }
    public static string Rate(double? bitsPerSecond) => bitsPerSecond is { } b ? Bytes(b / 8) + "/s" : "—";
    public static string Ms(double? ms) => ms is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + " ms" : "—";
    public static Brush Brush(string key) => (Brush)System.Windows.Application.Current.Resources[key];

    /// <summary>Writes CSV that spreadsheet programs cannot mistake for formulas.</summary>
    public static bool ExportCsv(string name, string[] header, IEnumerable<object?[]> rows)
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = $"{name}-{DateTime.Now:yyyyMMdd-HHmm}.csv", Filter = "CSV|*.csv" };
        if (d.ShowDialog() != true) return false;
        File.WriteAllLines(d.FileName, rows.Prepend(header).Select(Line), new UTF8Encoding(true));
        return true;
    }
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
            "bytes" => Ui.Bytes(n), "rate" => Ui.Rate(n), "ms" => Ui.Ms(n),
            "pct" => n is { } x ? x.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "—",
            "time" => v is DateTimeOffset d ? d.LocalDateTime.ToString(d.LocalDateTime.Date == DateTime.Today ? "HH:mm:ss" : "MM-dd HH:mm", CultureInfo.InvariantCulture) : "—",
            "file" => v is string f ? Path.GetFileName(f) : "—",
            "loc" => v switch { null or "" => "—", Enum e => Loc.Name(e), true => Loc.T("Yes"), false => Loc.T("No"), _ => Loc.T(v.ToString()!) },
            "dash" when v is TransportProtocol tp => tp.ToString().ToUpperInvariant(),
            "dash" => v is null or "" ? "—" : System.Convert.ToString(v, CultureInfo.InvariantCulture),
            "vis" => v is null or false or "" or 0 ? Visibility.Collapsed : Visibility.Visible,
            "invis" => v is null or false or "" or 0 ? Visibility.Visible : Visibility.Collapsed,
            "not" => v is not true,
            "status" => Ui.Brush(v switch
            {
                SiteStatus.Up or FixStepResult.Passed or TunnelState.Up or AppAccess.Allowed or RuleAction.Allow or true => "NxGood",
                SiteStatus.Slow or TunnelState.Starting or TunnelState.Degraded or TunnelState.Stopping or AppAccess.Paused => "NxWarn",
                SiteStatus.Down or FixStepResult.Failed or TunnelState.Down or AppAccess.Blocked or RuleAction.Block or false => "NxBad",
                _ => "NxMuted",
            }),
            // Shape differs as well as colour, so state is readable without colour vision.
            "glyph" => v switch
            {
                SiteStatus.Up or FixStepResult.Passed or true => "\uE73E", SiteStatus.Slow => "\uE823", SiteStatus.Down or FixStepResult.Failed or false => "\uE711",
                FixStepResult.Skipped => "\uE72A", _ => "\uE946",
            },
            _ => v,
        };
    }
    public object ConvertBack(object? v, Type t, object? p, CultureInfo c) => (string?)p == "not" ? v is not true : Binding.DoNothing;
}
