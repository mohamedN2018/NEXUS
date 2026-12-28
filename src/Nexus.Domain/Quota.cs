namespace Nexus.Domain;

public enum QuotaPeriod { Day, Week, Month }
public enum QuotaDirection { Both, Download, Upload }
public enum QuotaAction { Notify, Slow, Block }

/// <summary>
/// Data allowance for this PC or one program. It is a local aid for this PC: an administrator can change it, so it is
/// not an authoritative limit.
/// </summary>
public sealed record QuotaPolicy
{
    public static readonly int[] Steps = [50, 80, 90, 100];

    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public TrafficTarget Target { get; init; } = TrafficTarget.Device;
    public string? Path { get; init; }
    public QuotaPeriod Period { get; init; } = QuotaPeriod.Month;
    /// <summary>Month: day 1-28. Week: 0 = Sunday. Not used for days.</summary>
    public int ResetDay { get; init; } = 1;
    public QuotaDirection Direction { get; init; }
    public required long LimitBytes { get; init; }
    public QuotaAction Action { get; init; }
    public long SlowBps { get; init; } = 1_000_000;
    /// <summary>Emergency exception: until then the action is suspended. Counting continues.</summary>
    public DateTimeOffset? ExceptionUntil { get; init; }
    public bool Enabled { get; init; } = true;

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 200) return "Rule name must be 1-200 characters.";
        if (!Enum.IsDefined(Period) || !Enum.IsDefined(Direction) || !Enum.IsDefined(Action) || !Enum.IsDefined(Target)) return "The request is missing its data.";
        if (Target == TrafficTarget.Background) return "Choose this PC, a program or a folder.";
        if (Target != TrafficTarget.Device && (Path is null || !System.IO.Path.IsPathFullyQualified(Path))) return "Application path must be a full path.";
        if (LimitBytes is < 1_000_000 or > 1_000_000_000_000_000) return "The allowance must be at least 1 MB.";
        if (Period == QuotaPeriod.Month && ResetDay is < 1 or > 28) return "The reset day must be 1-28.";
        if (Period == QuotaPeriod.Week && ResetDay is < 0 or > 6) return "The reset day is not valid.";
        if (Action == QuotaAction.Slow && SlowBps < TrafficPolicy.MinBps) return "A speed limit must be at least 64 kbit/s.";
        return null;
    }

    public bool Matches(string? exe) => Target switch
    {
        TrafficTarget.Device => true,
        TrafficTarget.Application => exe is not null && exe.Equals(Path, StringComparison.OrdinalIgnoreCase),
        _ => exe is not null && AppPath.InFolder(Path!, exe),
    };

    public long Count(long down, long up) => Direction switch { QuotaDirection.Download => down, QuotaDirection.Upload => up, _ => down + up };
}

/// <summary>The highest warning already given in one period, so that a restart does not repeat it.</summary>
public sealed record QuotaState(Guid Id, DateTimeOffset PeriodStart, int Step);

public sealed record QuotaStatus
{
    public required QuotaPolicy Policy { get; init; }
    public required DateTimeOffset PeriodStart { get; init; }
    public required DateTimeOffset PeriodEnd { get; init; }
    public required long Used { get; init; }
    public double Percent => Used * 100.0 / Policy.LimitBytes;
    public bool Reached => Used >= Policy.LimitBytes;
    /// <summary>What is in force now. Null when the allowance is not used up, or an exception is active.</summary>
    public QuotaAction? ActiveAction { get; init; }
    /// <summary>The action should be in force, but Windows or the engine did not accept it.</summary>
    public bool NotEnforced { get; init; }
}

public static class QuotaCalendar
{
    /// <summary>The period that contains the given moment, in local time and correct across clock changes.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Window(QuotaPeriod period, int resetDay, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var (from, to) = period switch
        {
            QuotaPeriod.Day => (today, today.AddDays(1)),
            QuotaPeriod.Week when today.AddDays(-(((int)today.DayOfWeek - resetDay + 7) % 7)) is var w => (w, w.AddDays(7)),
            _ when new DateTime(today.Year, today.Month, resetDay) is var m => today >= m ? (m, m.AddMonths(1)) : (m.AddMonths(-1), m),
            _ => throw new ArgumentOutOfRangeException(nameof(period)),
        };
        return (Midnight(from, zone), Midnight(to, zone));
    }

    static DateTimeOffset Midnight(DateTime local, TimeZoneInfo zone)
    {
        // Some countries, Egypt among them, change the clock at midnight, so that midnight does not exist that day.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}

public static class QuotaEvaluator
{
    /// <summary>Returns the status, and the warning step reached since the last evaluation, if any.</summary>
    public static (QuotaStatus Status, QuotaState State, int? NewStep) Evaluate(QuotaPolicy p, long used, QuotaState? before, DateTimeOffset now, TimeZoneInfo zone)
    {
        var (start, end) = QuotaCalendar.Window(p.Period, p.ResetDay, now, zone);
        int last = before is not null && before.PeriodStart == start ? before.Step : 0;
        double percent = used * 100.0 / p.LimitBytes;
        int step = QuotaPolicy.Steps.LastOrDefault(s => percent >= s);
        bool act = used >= p.LimitBytes && !(p.ExceptionUntil > now);
        // The remembered step follows downwards too: raising the allowance makes the later warnings possible again.
        return (new QuotaStatus { Policy = p, PeriodStart = start, PeriodEnd = end, Used = used, ActiveAction = act ? p.Action : null }, new QuotaState(p.Id, start, step), step > last ? step : null);
    }
}
