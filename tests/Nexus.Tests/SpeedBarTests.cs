using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Monitoring;

namespace Nexus.Tests;

public class SpeedBarTests
{
    // The taskbar of a wide screen at 100 %, as measured on Windows 11 with the buttons in the middle.
    static readonly BarSpan Clock = new(3227, 3440), Buttons = new(1214, 1874);

    [Theory]
    [InlineData(1.0)] [InlineData(1.5)] [InlineData(2.0)]
    public void Stands_beside_the_clock_at_every_scale(double scale)
    {
        int P(double v) => (int)(v * scale);
        var (x, covers) = SpeedBarPlace.Find(P(90), P(1920), new(P(1700), P(1920)), new(P(700), P(1200)), false, 0, P(4));
        Assert.Equal((P(1700) - P(4) - P(90), false), (x, covers));
    }

    [Fact]
    public void Windows_from_right_to_left_has_the_clock_on_the_left() =>
        Assert.Equal((217, false), SpeedBarPlace.Find(90, 1920, new(0, 213), new(700, 1200), false, 0, 4));

    [Fact]
    public void Beside_start_needs_room_there()
    {
        Assert.Equal((1214 - 4 - 90, false), SpeedBarPlace.Find(90, 3440, Clock, Buttons, true, 0, 4));
        Assert.Equal((1878, false), SpeedBarPlace.Find(90, 3440, new(0, 213), Buttons, true, 0, 4));
        // Buttons at the left edge: back to the clock.
        Assert.Equal(3227 - 94, SpeedBarPlace.Find(90, 3440, Clock, new(0, 900), true, 0, 4).X);
        Assert.Equal(3227 - 94, SpeedBarPlace.Find(90, 3440, Clock, null, true, 0, 4).X);
    }

    [Fact]
    public void Little_room_is_told_and_the_speed_stays_on_the_taskbar()
    {
        Assert.Equal((1700 - 94, true), SpeedBarPlace.Find(90, 1920, new(1700, 1920), new(300, 1650), false, 0, 4));
        Assert.Equal(1830, SpeedBarPlace.Find(90, 1920, new(1700, 1920), null, false, 5000, 4).X);
        Assert.Equal(0, SpeedBarPlace.Find(90, 1920, new(1700, 1920), null, false, -5000, 4).X);
        Assert.Equal(0, SpeedBarPlace.Find(90, 50, new(40, 50), null, false, 0, 4).X);
        Assert.Equal(1700 - 94 - 20, SpeedBarPlace.Find(90, 1920, new(1700, 1920), null, false, -20, 4).X);
    }

    [Fact]
    public void Goes_next_to_the_window_of_another_program()
    {
        Assert.Equal(new BarSpan(3120, 3440), SpeedBarPlace.Widen(Clock, 3440, [new(3120, 3223)], 24));
        Assert.Equal(new BarSpan(3000, 3440), SpeedBarPlace.Widen(Clock, 3440, [new(3000, 3118), new(3120, 3223)], 24)); // Two of them.
        Assert.Equal(Clock, SpeedBarPlace.Widen(Clock, 3440, [new(1000, 1100), new(0, 3440), new(5, 5)], 24)); // Far away, a whole ground, and nothing.
        Assert.Equal(new BarSpan(0, 320), SpeedBarPlace.Widen(new(0, 213), 3440, [new(217, 320)], 24));
    }

    static InterfaceCounters Card(ulong received, ulong sent) => new(7, 1, "Ethernet", true, true, received, sent);

    [Fact]
    public void Speed_of_an_adapter_and_a_counter_that_starts_again()
    {
        Assert.Equal((1_250_000UL, 250_000UL), MonitoringEngine.Moved((1000, 1000), Card(1_251_000, 251_000)));
        Assert.Equal((0UL, 500UL), MonitoringEngine.Moved((9_000_000_000, 100), Card(4_000, 600))); // Not a jump of exabytes.
        var r = AdapterRate.Of(Card(0, 0), 1_250_000, 250_000, 0.5);
        Assert.Equal(("Ethernet", 20_000_000d, 4_000_000d), (r.Name, r.DownBps, r.UpBps));
        Assert.Equal(0, AdapterRate.Of(Card(0, 0), 1_250_000, 250_000, 0).DownBps);
    }

    [Fact]
    public async Task The_adapters_together_give_the_speed_of_the_pc()
    {
        using var e = new MonitoringEngine(new DomainMap(), new Notifier(TimeProvider.System), TimeProvider.System, NullLogger<MonitoringEngine>.Instance);
        e.Tick();
        Assert.All(e.Adapters, a => Assert.Equal(0, a.DownBps)); // One reading is not a speed.
        await Task.Delay(700);
        e.Tick();
        Assert.NotEmpty(e.Adapters);
        Assert.Equal(e.DownloadBps, e.Adapters.Sum(a => a.DownBps), 1.0);
        Assert.Equal(e.UploadBps, e.Adapters.Sum(a => a.UpBps), 1.0);
        Assert.Equal(e.Adapters.Count, e.Adapters.DistinctBy(a => a.Name).Count());
    }

    [Fact]
    public void A_snapshot_of_an_older_service_is_still_read()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<DashboardSnapshot>("""{"at":"2027-01-01T00:00:00+00:00","tunnel":{},"dns":{},"firewall":{"enabled":false},"capabilities":{},"downloadBps":5}""", IpcProtocol.Json)!;
        Assert.Empty(s.Adapters);
        Assert.Null(s.TodayDown);
        Assert.Null(s.TopProgram);
    }

    [Fact]
    public void History_of_TrafficMonitor()
    {
        var (days, skipped) = TrafficMonitorHistory.Parse("\uFEFFlines: \"5\"\r\n2027/01/01 2267370/9668694\r\n2026/12/31 10/20\r\n2026/12/31 1/2\r\n2018/02/03 77\r\nbroken\r\n2026/13/40 1/2\r\n2026/12/30 -5/2\r\n2026/12/29 1/2/3\r\n2026/12/28 99999999999999999999/1\r\n\r\n");
        Assert.Equal(5, skipped);
        Assert.Equal([new(2018, 2, 3), new(2026, 12, 31), new(2027, 1, 1)], days.Select(d => d.Day));
        Assert.Equal((9668694L * 1024, 2267370L * 1024, true), (days[2].Down, days[2].Up, days[2].Imported));
        Assert.Equal((22L * 1024, 11L * 1024), (days[1].Down, days[1].Up)); // One day written twice.
        Assert.Equal((77L * 1024, 0L), (days[0].Down, days[0].Up)); // The form of very old versions.
        Assert.Empty(TrafficMonitorHistory.Parse("").Days);
    }

    [Fact]
    public void Days_of_NEXUS_win_over_imported_ones()
    {
        DateOnly d1 = new(2027, 1, 1), d2 = d1.AddDays(1), d3 = d1.AddDays(2);
        UsageDay[] own = [new(d2, 50, 5), new(d3, 60, 6)], other = [new(d1, 100, 1, true), new(d2, 900, 9, true), new(d3, 999, 9, true)];
        var all = UsageCalendar.Merge(own, other, d2);
        Assert.Equal([new(d1, 100, 1, true), new(d2, 900, 9, true), new(d3, 60, 6)], all); // The first day began in the middle, so the larger one is nearer to the truth.
        Assert.Equal([new(d1, 100, 1, true), new(d2, 50, 5), new(d3, 60, 6)], UsageCalendar.Merge(own, other, d1));
    }

    [Fact]
    public void Imported_days_are_checked()
    {
        DateOnly today = new(2027, 1, 1);
        Assert.Null(UsageCalendar.Validate([new(today, 1, 1)], today));
        Assert.NotNull(UsageCalendar.Validate([], today));
        Assert.NotNull(UsageCalendar.Validate(null, today));
        Assert.NotNull(UsageCalendar.Validate([new(today, -1, 1)], today));
        Assert.NotNull(UsageCalendar.Validate([new(today.AddDays(5), 1, 1)], today));
        Assert.NotNull(UsageCalendar.Validate([new(today, 1, 1), new(today, 2, 2)], today));
    }
}
