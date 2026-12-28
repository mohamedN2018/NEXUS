using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Tests;

public class IntelligenceTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    static NetworkSample S(double? delay, double down = 0, double up = 0, double? router = 2) => new(T0, delay, delay + 40, router, null, down, up);
    static NetworkCondition Judge(params NetworkSample[] s) => NetworkJudge.Judge(s, true, 100e6, 20e6);

    static AdvisorInput Full => new()
    {
        Now = T0, Condition = NetworkCondition.Congested, DelayMs = 180, RouterMs = 2, LineDownBps = 100e6, LineUpBps = 20e6, LineKnown = true, TrafficOn = true, Enforcing = true,
        Busiest = new(@"C:\Apps\Loader.exe", "Loader", 95e6, 1e6, false),
    };

    [Fact] public void A_free_line_is_good() => Assert.Equal(NetworkCondition.Good, Judge(S(4), S(6), S(3)));
    [Fact] public void Heavy_use_without_waiting_is_only_busy() => Assert.Equal(NetworkCondition.Busy, Judge(S(8, 90e6), S(9, 90e6), S(7, 90e6)));
    [Fact] public void Waiting_under_heavy_use_is_congestion() => Assert.Equal(NetworkCondition.Congested, Judge(S(150, 90e6), S(200, 90e6), S(180, 90e6)));
    [Fact] public void A_full_upload_counts_as_well() => Assert.Equal(NetworkCondition.Congested, Judge(S(150, 1e6, 19e6), S(200, 1e6, 19e6), S(180, 1e6, 19e6)));
    [Fact] public void Waiting_without_use_comes_from_outside() => Assert.Equal(NetworkCondition.OutsideProblem, Judge(S(150), S(200), S(180)));
    [Fact] public void A_slow_router_is_a_local_problem() => Assert.Equal(NetworkCondition.LocalProblem, Judge(S(5, router: 60), S(5, router: 80), S(5, router: 70)));
    [Fact] public void One_bad_moment_is_no_condition() => Assert.Equal(NetworkCondition.Good, Judge(S(5), S(400), S(6)));
    [Fact] public void One_single_high_value_is_no_proof() => Assert.NotEqual(NetworkCondition.OutsideProblem, Judge(S(null), S(400), S(null)));
    [Fact] public void Nothing_measured_is_unknown() => Assert.Equal(NetworkCondition.Unknown, Judge(S(null), S(null, 90e6), S(null)));
    [Fact] public void Too_few_samples_are_unknown() => Assert.Equal(NetworkCondition.Unknown, Judge(S(5), S(5)));
    [Fact] public void No_internet_wins_over_everything() => Assert.Equal(NetworkCondition.Offline, NetworkJudge.Judge([], false, null, null));
    [Fact] public void Without_a_known_line_nothing_is_called_congested() => Assert.Equal(NetworkCondition.OutsideProblem, NetworkJudge.Judge([S(150, 90e6), S(150, 90e6), S(150, 90e6)], true, null, null));

    [Fact]
    public void The_program_that_fills_the_line_can_be_held_back()
    {
        var a = Assert.Single(Advisor.Run(Full with { DownBps = 97e6 }));
        Assert.StartsWith(Advisor.Hold, a.Id);
        Assert.True(a is { Appliable: true, Automatic: true, UpBps: null, DownBps: 57_000_000 });
        Assert.Contains("180 ms", a.Reason);
    }

    [Fact] public void A_rule_of_the_user_is_never_overridden() => Assert.Empty(Advisor.Run(Full with { DownBps = 97e6, Busiest = Full.Busiest! with { UserRule = true } }));
    [Fact] public void A_running_game_keeps_its_own_profile() => Assert.Empty(Advisor.Run(Full with { DownBps = 97e6, GameRunning = true }));
    [Fact] public void No_single_culprit_means_no_limit() => Assert.Empty(Advisor.Run(Full with { DownBps = 97e6, Busiest = Full.Busiest! with { DownBps = 20e6 } }));
    [Fact] public void A_silenced_rule_stays_silent() => Assert.Empty(Advisor.Run(Full with { DownBps = 97e6, Silenced = new HashSet<string> { Advisor.Hold + @"c:\apps\loader.exe" } }));

    [Fact]
    public void A_queue_below_the_entered_speed_means_the_line_is_slower()
    {
        Assert.Contains("70 Mbit/s", Advisor.Run(Full with { DownBps = 70e6 }).Single(a => a.Id == "line-high").Reason);
        Assert.DoesNotContain(Advisor.Run(Full with { DownBps = 97e6 }), a => a.Id == "line-high");
    }

    [Fact]
    public void Traffic_management_is_recommended_but_never_turned_on_alone()
    {
        var a = Assert.Single(Advisor.Run(Full with { TrafficOn = false, Enforcing = false }));
        Assert.True(a is { Id: "traffic-on", Appliable: false, Automatic: false, Page: PageId.Traffic });
    }

    [Fact]
    public void Only_the_temporary_limit_may_happen_without_a_question()
    {
        var x = Full with
        {
            LineKnown = false, DnsOn = true, Dns = [new("a", "A", 80, true), new("b", "B", 20, true)], VpnWanted = true, LargePacketsLost = true, BestRoute = RouteCase.Vpn,
            Quotas = [Quota(50, 10)],
        };
        var all = Advisor.Run(x);
        Assert.Equal(7, all.Count);
        Assert.StartsWith(Advisor.Hold, Assert.Single(all, a => a.Automatic).Id);
        Assert.All(all, a => { Assert.NotEmpty(a.Title); Assert.NotEmpty(a.Reason); Assert.NotEmpty(a.Expected); });
    }

    [Theory]
    [InlineData(80, 20, true, true)]
    [InlineData(30, 20, true, false)]  // Hardly noticeable.
    [InlineData(80, 60, true, false)]
    [InlineData(80, 20, false, false)] // A sick provider is no advice.
    public void A_faster_dns_provider_must_be_clearly_faster(double first, double second, bool healthy, bool advised)
        => Assert.Equal(advised, Advisor.Run(new AdvisorInput { Now = T0, DnsOn = true, Dns = [new("a", "A", first, true), new("b", "B", second, healthy)] }).Any(a => a.Id == "dns:b"));

    static QuotaStatus Quota(long usedPercent, int day) => new() { Policy = new QuotaPolicy { Name = "Home", LimitBytes = 100_000 }, PeriodStart = T0.AddDays(-day), PeriodEnd = T0.AddDays(30 - day), Used = usedPercent * 1000 };

    [Fact] public void An_allowance_that_will_not_last_is_seen_early() => Assert.Equal(T0.AddDays(10), QuotaForecast.UsedUpAt(Quota(50, 10), T0)!.Value, TimeSpan.FromMinutes(1));
    [Fact] public void An_allowance_that_lasts_is_no_topic() => Assert.Null(QuotaForecast.UsedUpAt(Quota(30, 10), T0));
    [Fact] public void The_first_days_tell_nothing_yet() => Assert.Null(QuotaForecast.UsedUpAt(Quota(50, 3), T0));

    [Theory]
    [InlineData(200.0, 40.0, true)]
    [InlineData(200.0, 190.0, false)]
    [InlineData(10.0, 7.0, false)]
    [InlineData(null, 40.0, null)]
    [InlineData(200.0, null, null)]
    public void An_action_must_show_a_clear_gain(double? before, double? after, bool? helped) => Assert.Equal(helped, ActionJudge.Helped(before, after));

    [Fact]
    public void An_action_survives_storage()
    {
        var a = new AutomationAction { Rule = "dns:b", At = T0, Automatic = false, Title = "t", Reason = "r", Expected = "e", OrderBefore = ["a", "b"], OrderAfter = ["b", "a"], BeforeMs = 80 };
        var b = System.Text.Json.JsonSerializer.Deserialize<AutomationAction>(System.Text.Json.JsonSerializer.Serialize(a, IpcProtocol.Json), IpcProtocol.Json)!;
        Assert.Equal(a.OrderBefore, b.OrderBefore); Assert.Equal(a.Id, b.Id); Assert.True(b.Open);
    }
}

/// <summary>Requests of other programs can hold values that the app never sends.</summary>
public class RequestTests
{
    static QuotaPolicy? Read(string period) => System.Text.Json.JsonSerializer.Deserialize<QuotaPolicy>($$"""{"name":"x","limitBytes":5000000,"resetDay":40,"period":{{period}}}""", IpcProtocol.Json);

    [Theory]
    [InlineData("99")]
    [InlineData("\"Week, Month\"")]
    [InlineData("\"99\"")]
    public void An_unknown_period_is_never_accepted(string period)
    {
        QuotaPolicy? q;
        try { q = Read(period); } catch (System.Text.Json.JsonException) { return; }
        Assert.NotNull(q!.Validate());
    }

    [Fact] public void A_known_period_is_read() => Assert.Null((Read("\"Month\"")! with { ResetDay = 5 }).Validate());

    [Fact]
    public void Windows_is_asked_about_a_process_every_time()
    {
        Assert.Equal(Environment.ProcessPath, Nexus.Engine.Monitoring.ProcessResolver.Now(Environment.ProcessId).Path, ignoreCase: true);
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "whoami.exe")) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit(); int id = p.Id; p.Close();
        Assert.NotEqual(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Nexus.Engine.Monitoring.ProcessResolver.Now(id).Path, StringComparer.OrdinalIgnoreCase);
    }
}
