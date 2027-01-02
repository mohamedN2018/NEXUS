using Nexus.Domain;
using Nexus.Engine.Firewall;

namespace Nexus.Tests;

public class LanTests
{
    static readonly DateTimeOffset T = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_device_comes_at_once_and_leaves_only_after_a_while()
    {
        var p = new Presence(TimeSpan.FromMinutes(5));
        Assert.Null(p.Look("a", true, T)); // The first look is no news.
        Assert.Null(p.Look("a", false, T.AddMinutes(1)));
        Assert.Null(p.Look("a", true, T.AddMinutes(4))); // It only slept.
        Assert.Null(p.Look("a", false, T.AddMinutes(8)));
        Assert.False(p.Look("a", false, T.AddMinutes(9)));
        Assert.Null(p.Look("a", false, T.AddMinutes(10))); // Told once.
        Assert.True(p.Look("a", true, T.AddMinutes(11)));
        p.Clear();
        Assert.Null(p.Look("a", false, T.AddMinutes(12))); // After a sleep of this PC nothing is known.
    }

    [Fact]
    public void Wake_packet_has_the_standard_form()
    {
        var w = WakePacket.For("02:00:5e:10:00:01")!;
        Assert.Equal(102, w.Length);
        Assert.All(w[..6], b => Assert.Equal(0xFF, b));
        for (int i = 0; i < 16; i++) Assert.Equal<byte>([2, 0, 0x5E, 0x10, 0, 1], w[(6 + i * 6)..(12 + i * 6)]);
        Assert.Null(WakePacket.For("02:00:5e"));
        Assert.Null(WakePacket.For("zz:00:5e:10:00:01"));
        Assert.Null(WakePacket.For(null));
    }

    [Fact]
    public void A_late_change_keeps_its_time_when_another_one_follows()
    {
        var d = new Delay();
        d.Changed(T.AddHours(-1));
        Assert.False(d.LateRecently(T.AddMinutes(-50))); // Never worked yet: perhaps this PC cannot be asked this way.
        d.Works(T.AddHours(-1).AddMilliseconds(5));
        d.Changed(T);
        d.Works(T.AddMilliseconds(40));
        Assert.Equal(40, d.Last!.Value.TotalMilliseconds);
        Assert.False(d.LateRecently(T.AddSeconds(1)));
        d.Changed(T.AddSeconds(10));
        d.Changed(T.AddSeconds(11)); // Still open, so both wait since the first.
        Assert.Equal(TimeSpan.FromSeconds(3), d.Waiting(T.AddSeconds(13)));
        Assert.True(d.LateRecently(T.AddSeconds(13)));
        d.Works(T.AddSeconds(14));
        Assert.Null(d.Waiting(T.AddSeconds(15)));
        Assert.True(d.LateRecently(T.AddMinutes(5)));
        Assert.False(d.LateRecently(T.AddMinutes(11)));
    }
}
