using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Tests;

public class NetMathTests
{
    static readonly DateTimeOffset Now = new(2027, 1, 16, 0, 0, 0, TimeSpan.Zero), From = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), To = new(2027, 1, 31, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("192.168.1.20/24", "192.168.1.0", 24, "255.255.255.0", "192.168.1.1", "192.168.1.254", "192.168.1.255", 254)]
    [InlineData("10.0.0.5 255.255.0.0", "10.0.0.0", 16, "255.255.0.0", "10.0.0.1", "10.0.255.254", "10.0.255.255", 65534)]
    [InlineData("172.16.5.130/26", "172.16.5.128", 26, "255.255.255.192", "172.16.5.129", "172.16.5.190", "172.16.5.191", 62)]
    [InlineData("10.0.0.0/31", "10.0.0.0", 31, "255.255.255.254", "10.0.0.0", "10.0.0.1", null, 2)]
    [InlineData("8.8.8.8", "8.8.8.8", 32, "255.255.255.255", "8.8.8.8", "8.8.8.8", null, 1)]
    [InlineData("1.2.3.4/0", "0.0.0.0", 0, "0.0.0.0", "0.0.0.1", "255.255.255.254", "255.255.255.255", 4294967294)]
    public void Subnets(string text, string network, int prefix, string mask, string first, string last, string? broadcast, long devices) =>
        Assert.Equal(new SubnetFacts(network, prefix, mask, first, last, broadcast, devices), SubnetMath.Of(text));

    [Theory]
    [InlineData("")] [InlineData(null)] [InlineData("10.1/8")] [InlineData("192.168.1.0/33")] [InlineData("192.168.1.0/-1")] [InlineData("192.168.1.0 255.0.255.0")] [InlineData("300.1.1.1/8")] [InlineData("fe80::1/64")] [InlineData("1.1.1.1/8/9")] [InlineData("abc")]
    public void No_subnet(string? text) => Assert.Null(SubnetMath.Of(text));

    [Fact]
    public void Pings()
    {
        var s = PingSummary.Of([10, null, 20, 14]);
        Assert.Equal((4, 1, 10.0, 20.0, 25.0), (s.Sent, s.Lost, s.Least, s.Most, s.LostPercent));
        Assert.Equal(44 / 3.0, s.Average!.Value, 6);
        Assert.Equal(8, s.Jitter!.Value, 6); // 10 → 20 and 20 → 14
        Assert.Equal(new PingSummary(2, 2, null, null, null, null), PingSummary.Of([null, null]));
        Assert.Null(PingSummary.Of([5]).Jitter);
        Assert.Equal(0, PingSummary.Of([]).LostPercent);
    }

    [Fact]
    public void Forecast()
    {
        Assert.Equal(200, UsageForecast.Total(100, From, To, From.AddDays(-40), Now)); // Half of the month is over.
        Assert.Equal(400, UsageForecast.Total(100, From, To, From.AddDays(10), Now)); // 100 in five days, fifteen days to go.
        Assert.Null(UsageForecast.Total(100, From, To, From, From.AddDays(2))); // Too early.
        Assert.Null(UsageForecast.Total(100, From, To, null, Now));
        Assert.Null(UsageForecast.Total(0, From, To, From, Now));
        Assert.Null(UsageForecast.Total(100, From, To, From, To)); // Over: nothing to guess.
    }

    [Theory]
    [InlineData("""{"dns_over_https":{"mode":"secure","templates":"https://dns.example/"}}""", true)]
    [InlineData("""{"dns_over_https":{"mode":"automatic"}}""", false)]
    [InlineData("""{"dns_over_https":{"mode":"off"}}""", false)]
    [InlineData("""{"dns_over_https":5}""", false)]
    [InlineData("{}", false)] [InlineData("[1]", false)] [InlineData("not json", false)] [InlineData("", false)]
    public void Browser_with_its_own_dns(string state, bool own) => Assert.Equal(own, BrowserDns.ChromiumBypasses(state));

    [Theory]
    [InlineData("user_pref(\"a\", 1);\nuser_pref(\"network.trr.mode\", 2);\n", true)]
    [InlineData("user_pref(\"network.trr.mode\", 3);", true)]
    [InlineData("user_pref(\"network.trr.mode\", 5);", false)]
    [InlineData("// user_pref(\"network.trr.mode\", 2);", false)]
    public void Firefox_with_its_own_dns(string prefs, bool own) => Assert.Equal(own, BrowserDns.FirefoxBypasses(prefs));

    [Fact]
    public void Week()
    {
        BlockedConnection B(string? app, double days) => new(Now.AddDays(-days), app, "203.0.113.1", 443, "TCP", "rule");
        LanDevice D(double days) => new() { IpAddress = "192.0.2.1", FirstSeen = Now.AddDays(-days) };
        SecurityAlert A(double days) => new() { Id = days.ToString(), Kind = default, At = Now.AddDays(-days), Subject = "x" };
        var w = WeekReport.Of(Now, [B(@"C:\a\One.exe", 1), B(@"c:\A\one.exe", 2), B("System", 1), B(null, 1), B(@"C:\old.exe", 8)], [A(1), A(9)], [D(60), D(2)], [new(new(2027, 1, 15), 10, 3), new(new(2027, 1, 14), 5, 1)]);
        Assert.Equal((4, 1, 1, 15L, 4L, "4"), (w.Blocked, w.Alerts, w.NewDevices, w.Down, w.Up, w.BlockedText));
        Assert.Equal(["One", "System"], w.Top.Select(t => t.Name));
        Assert.Equal((2, 2, @"C:\a\One.exe"), (w.Top[0].Times, w.Top[1].Most, w.Top[0].Path));
        Assert.Null(w.Top[1].Path);
        Assert.Equal(0, WeekReport.Of(Now, [], [], [D(2), D(1)], []).NewDevices); // Everything is new in the first week.
        Assert.EndsWith("+", WeekReport.Of(Now, [.. Enumerable.Repeat(B(null, 1), WeekReport.Most)], [], [], []).BlockedText);
    }
}
