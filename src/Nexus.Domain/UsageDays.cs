using System.Globalization;

namespace Nexus.Domain;

/// <summary>Traffic of one local day. Imported: counted by another program, which also counts the local network.</summary>
public sealed record UsageDay(DateOnly Day, long Down, long Up, bool Imported = false);

/// <summary>Days of NEXUS and days of another program in one calendar.</summary>
public static class UsageCalendar
{
    /// <summary>About 27 years. More is not a history of this PC.</summary>
    public const int MaxImported = 10_000;

    /// <summary>
    /// A day that NEXUS counted is never replaced. Only its very first day is usually incomplete, so there the larger figure counts.
    /// </summary>
    public static IReadOnlyList<UsageDay> Merge(IEnumerable<UsageDay> own, IEnumerable<UsageDay> imported, DateOnly? firstOwn)
    {
        var all = imported.ToDictionary(d => d.Day);
        foreach (var d in own)
            if (!all.TryGetValue(d.Day, out var other) || d.Day != firstOwn || d.Down + d.Up >= other.Down + other.Up) all[d.Day] = d;
        return [.. all.Values.OrderBy(d => d.Day)];
    }

    /// <summary>Returns null when valid, otherwise a reason for the user.</summary>
    public static string? Validate(IReadOnlyList<UsageDay>? days, DateOnly today) =>
        days is null or { Count: 0 } ? "The file holds no day."
        : days.Count > MaxImported ? "The file holds too many days."
        : days.Any(d => d is null || d.Day.Year < 2000 || d.Day > today.AddDays(1) || d.Down is < 0 or > 1L << 50 || d.Up is < 0 or > 1L << 50) || days.DistinctBy(d => d.Day).Count() != days.Count ? "The file holds days that cannot be right."
        : null;
}

/// <summary>
/// The file history_traffic.dat of TrafficMonitor: one line for each day, "2026/12/31 upload/download" in KB. Very old versions
/// wrote one number for both directions, which is shown as download.
/// </summary>
public static class TrafficMonitorHistory
{
    /// <summary>Lines that cannot be read are left out and counted.</summary>
    public static (IReadOnlyList<UsageDay> Days, int Skipped) Parse(string text)
    {
        var days = new Dictionary<DateOnly, UsageDay>();
        int skipped = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith("lines:", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            long down = 0, up = 0;
            if (parts.Length < 2 || !DateOnly.TryParseExact(parts[0], "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || !Amounts(parts[1], out up, out down)) { skipped++; continue; }
            days[day] = days.TryGetValue(day, out var d) ? d with { Down = d.Down + down, Up = d.Up + up } : new UsageDay(day, down, up, true);
        }
        return ([.. days.Values.OrderBy(d => d.Day)], skipped);
    }

    static bool Amounts(string text, out long up, out long down)
    {
        up = down = 0;
        var x = text.Split('/');
        if (x.Length == 1) return Kilobytes(x[0], out down);
        return x.Length == 2 && Kilobytes(x[0], out up) && Kilobytes(x[1], out down);
    }

    static bool Kilobytes(string text, out long bytes)
    {
        bytes = 0;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long kb) || kb > 1L << 40) return false;
        bytes = kb * 1024;
        return true;
    }
}
