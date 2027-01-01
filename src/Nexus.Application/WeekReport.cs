using System.Globalization;
using Nexus.Domain;

namespace Nexus.Application;

public sealed record StoppedProgram(string Name, string? Path, int Times, int Most);

/// <summary>What was blocked and what was new in the last seven days.</summary>
public sealed record WeekReport(int Blocked, int Alerts, int NewDevices, long Down, long Up, IReadOnlyList<StoppedProgram> Top)
{
    /// <summary>More lines are not read. The number then says "or more" instead of pretending to be exact.</summary>
    public const int Most = 5000;
    public string BlockedText => Blocked.ToString("N0", CultureInfo.InvariantCulture) + (Blocked >= Most ? "+" : "");

    public static WeekReport Of(DateTimeOffset now, IReadOnlyList<BlockedConnection> blocked, IReadOnlyList<SecurityAlert> alerts, IReadOnlyList<LanDevice> devices, IReadOnlyList<UsageDay> days)
    {
        var from = now.AddDays(-7);
        var mine = blocked.Where(b => b.At >= from).ToList();
        var groups = mine.Where(b => !string.IsNullOrEmpty(b.Application)).GroupBy(b => b.Application!, StringComparer.OrdinalIgnoreCase).Select(g => (App: g.Key, Times: g.Count())).OrderByDescending(g => g.Times).ThenBy(g => g.App, StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        // In the first week every device is new, which would say nothing.
        bool compare = devices.Count > 0 && devices.Min(d => d.FirstSeen) < from;
        return new(mine.Count, alerts.Count(a => a.At >= from), compare ? devices.Count(d => d.FirstSeen >= from) : 0, days.Sum(d => d.Down), days.Sum(d => d.Up),
            [.. groups.Select(g => new StoppedProgram(g.App.Contains('\\') ? System.IO.Path.GetFileNameWithoutExtension(g.App) : g.App, g.App.Contains('\\') ? g.App : null, g.Times, groups[0].Times))]);
    }
}
