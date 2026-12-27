using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Dns;

namespace Nexus.Tests;

public class DnsTests
{
    static readonly Clock Time = new(DateTimeOffset.UtcNow);
    static DnsService Service(IReadOnlyList<IResolver> r, FakeSystemDns? sys = null, TimeProvider? t = null)
    {
        t ??= TimeProvider.System;
        var s = new DnsService(sys ?? new FakeSystemDns(), new PlainEgress(), new DomainMap(), new Notifier(t), t, NullLogger<DnsService>.Instance);
        s.ConfigureResolvers(r, r.Select(x => x.Id).ToList());
        return s;
    }
    static async Task<DnsMessage> Ask(DnsService s, string name, DnsType type = DnsType.A) => DnsMessage.Parse((await s.HandleAsync(DnsMessage.BuildQuery(name, type, 0x1234), default)).Answer);

    [Fact]
    public void Codec_round_trip()
    {
        var q = DnsMessage.BuildQuery("www.Example.com", DnsType.AAAA, 7);
        var m = DnsMessage.Parse(q);
        Assert.Equal(("www.example.com", "AAAA", 7, 1232), (m.Question.Name, m.Question.TypeName, m.Id, m.UdpPayloadSize));
        var a = DnsMessage.Parse(Wire.Answer(DnsMessage.BuildQuery("example.com", DnsType.A), "93.184.216.34", 300));
        Assert.Equal("93.184.216.34", Assert.Single(a.Addresses).ToString());
        Assert.True(a.IsResponse);
    }

    [Fact]
    public void Malformed_messages_never_escape_as_other_exceptions()
    {
        var rnd = new Random(42);
        var good = Wire.Answer(DnsMessage.BuildQuery("example.com", DnsType.A), "1.2.3.4", 60);
        for (int i = 0; i < 50_000; i++)
        {
            var b = (byte[])good.Clone();
            for (int j = rnd.Next(1, 6); j > 0; j--) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
            b = b[..rnd.Next(b.Length + 1)];
            try { DnsMessage.Parse(b); } catch (FormatException) { }
        }
        Assert.Throws<FormatException>(() => DnsMessage.Parse([0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12, 0, 1, 0, 1])); // Pointer to itself
    }

    [Fact]
    public async Task Cache_ages_ttl_then_serves_stale_only_when_upstream_fails()
    {
        var clock = new Clock(DateTimeOffset.UtcNow);
        var r = FakeResolver.Address("a", "1.2.3.4", 100);
        var s = Service([r], t: clock);
        await Ask(s, "example.com");
        clock.Now += TimeSpan.FromSeconds(40);
        var hit = await Ask(s, "example.com");
        Assert.Equal((1, 60u, (ushort)0x1234), (r.Calls, hit.Answers[0].Ttl, hit.Id));
        clock.Now += TimeSpan.FromSeconds(100);
        r.Fail = new IOException("down");
        var stale = await Ask(s, "example.com");
        Assert.Equal(("1.2.3.4", 30u), (stale.Addresses[0].ToString(), stale.Answers[0].Ttl));
        clock.Now += TimeSpan.FromHours(2);
        Assert.Equal(DnsRcode.ServFail, (await Ask(s, "example.com")).Rcode);
    }

    [Fact]
    public async Task Fallback_uses_next_resolver_and_skips_the_broken_one()
    {
        var bad = FakeResolver.Address("bad", "9.9.9.9");
        bad.Fail = new SocketException(10061);
        var good = FakeResolver.Address("good", "1.2.3.4");
        var s = Service([bad, good]);
        for (int i = 0; i < 6; i++) Assert.Equal("1.2.3.4", (await Ask(s, $"n{i}.example.com")).Addresses[0].ToString());
        Assert.Equal(2, bad.Calls); // Circuit opens after two failures.
        Assert.Equal("good", s.Status.Resolvers.Single(r => r.Current).Id);
        Assert.False(s.Status.Resolvers.Single(r => r.Id == "bad").Healthy);
    }

    [Fact]
    public async Task Hanging_resolver_times_out_and_falls_back()
    {
        var slow = FakeResolver.Address("slow", "9.9.9.9");
        slow.Delay = TimeSpan.FromSeconds(30);
        var s = Service([slow, FakeResolver.Address("good", "1.2.3.4")]);
        Assert.Equal("1.2.3.4", (await Ask(s, "example.com").WaitAsync(TimeSpan.FromSeconds(6))).Addresses[0].ToString());
    }

    [Fact]
    public async Task Servfail_counts_as_failure()
    {
        var s = Service([new FakeResolver("sf", (_, q) => DnsMessage.BuildReply(q, DnsRcode.ServFail)), FakeResolver.Address("good", "1.2.3.4")]);
        Assert.Equal("1.2.3.4", (await Ask(s, "example.com")).Addresses[0].ToString());
    }

    [Fact]
    public async Task Blocked_domains_and_overrides()
    {
        var main = FakeResolver.Address("main", "1.1.1.1");
        var alt = FakeResolver.Address("alt", "2.2.2.2");
        var s = Service([main, alt]);
        s.SetBlockedDomains(["ads.example"]);
        s.SetOverrides(new Dictionary<string, string> { ["fixed.example"] = "alt" });
        Assert.Equal(DnsRcode.NxDomain, (await Ask(s, "x.ads.example")).Rcode);
        Assert.Equal("2.2.2.2", (await Ask(s, "www.fixed.example")).Addresses[0].ToString());
        Assert.Equal("1.1.1.1", (await Ask(s, "other.example")).Addresses[0].ToString());
        Assert.Equal(1, s.Status.Blocked);
    }

    [Theory]
    [InlineData("nas", true)] [InlineData("printer.lan", true)] [InlineData("srv.office.example", true)] [InlineData("5.1.168.192.in-addr.arpa", true)] [InlineData("1.0.20.172.in-addr.arpa", true)]
    [InlineData("1.0.40.172.in-addr.arpa", false)] [InlineData("example.com", false)] [InlineData("lan.example.com", false)]
    public void Local_names_are_recognised(string name, bool local)
    {
        var s = Service([]);
        s.Configure(new NexusSettings());
        Assert.Equal(local, s.IsLocalName(name));
    }

    [Fact]
    public async Task Local_names_never_reach_public_resolvers()
    {
        var pub = FakeResolver.Address("pub", "6.6.6.6");
        var s = Service([pub]);
        Assert.Equal(DnsRcode.NxDomain, (await Ask(s, "secret-server.lan")).Rcode);
        Assert.Equal(0, pub.Calls);
    }

    [Fact]
    public async Task Answers_for_another_question_are_rejected()
    {
        var evil = new FakeResolver("evil", (_, _) => Wire.Answer(DnsMessage.BuildQuery("evil.example", DnsType.A), "6.6.6.6", 60));
        Assert.Equal(DnsRcode.ServFail, (await Ask(Service([evil]), "example.com")).Rcode);
    }

    [Fact]
    public async Task Identical_parallel_queries_share_one_upstream_call()
    {
        var r = FakeResolver.Address("a", "1.2.3.4");
        r.Delay = TimeSpan.FromMilliseconds(200);
        var s = Service([r]);
        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Ask(s, "example.com")));
        Assert.Equal(1, r.Calls);
    }

    [Fact]
    public async Task Proxy_answers_over_udp_and_tcp_and_survives_garbage()
    {
        using var s = Service([FakeResolver.Address("a", "1.2.3.4")]);
        s.Start(0);
        using var udp = new UdpClient();
        udp.Connect(s.Endpoint!);
        await udp.SendAsync(new byte[] { 1, 2, 3 });
        await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await udp.SendAsync(DnsMessage.BuildQuery("example.com", DnsType.A, 99));
        var m = DnsMessage.Parse((await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer);
        Assert.Equal((99, "1.2.3.4"), (m.Id, m.Addresses[0].ToString()));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(s.Endpoint!);
        var a = await DnsStream.ExchangeAsync(tcp.GetStream(), DnsMessage.BuildQuery("example.com", DnsType.A, 5), default);
        Assert.Equal("1.2.3.4", DnsMessage.Parse(a).Addresses[0].ToString());
    }

    [Fact]
    public async Task Large_udp_answers_are_truncated()
    {
        var big = new FakeResolver("big", (_, q) =>
        {
            var r = DnsMessage.BuildReply(q, DnsRcode.NoError).ToList();
            r[7] = 100;
            for (int i = 0; i < 100; i++) r.AddRange([0xC0, 12, 0, 1, 0, 1, 0, 0, 1, 0, 0, 4, 1, 2, 3, (byte)i]);
            return [.. r];
        });
        using var s = Service([big]);
        s.Start(0);
        using var udp = new UdpClient();
        udp.Connect(s.Endpoint!);
        await udp.SendAsync(DnsMessage.BuildQuery("example.com", DnsType.A, 1));
        Assert.True(DnsMessage.Parse((await udp.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer).Truncated);
    }

    [Fact]
    public async Task Windows_dns_is_not_changed_when_no_provider_works()
    {
        var dead = FakeResolver.Address("dead", "1.1.1.1");
        dead.Fail = new SocketException(10061);
        var sys = new FakeSystemDns();
        using var s = Service([dead], sys);
        s.Start(0);
        await Assert.ThrowsAsync<NexusException>(() => s.EnableSystemAsync(default));
        Assert.Equal(0, sys.Calls);
    }

    [Fact]
    public async Task Doh_client_uses_post_with_zero_id_and_verifies_certificates()
    {
        byte[]? seen = null;
        using var srv = new LocalServer(async (_, s, _, ct) =>
        {
            var tls = new SslStream(s);
            await tls.AuthenticateAsServerAsync(Certs.For("doh.test"));
            var head = new StringBuilder();
            var b = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) { await tls.ReadExactlyAsync(b, ct); head.Append((char)b[0]); }
            int len = int.Parse(head.ToString().Split("Content-Length: ")[1].Split('\r')[0]);
            seen = new byte[len];
            await tls.ReadExactlyAsync(seen, ct);
            var a = Wire.Answer(seen, "5.6.7.8", 60);
            await tls.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/dns-message\r\nContent-Length: {a.Length}\r\n\r\n"), .. a], ct);
        });
        var q = DnsMessage.BuildQuery("example.com", DnsType.A, 0xBEEF);
        using var trusting = new DohResolver("t", "t", "doh.test", "/dns-query", [IPAddress.Loopback], new PlainEgress(), srv.Port, (_, c, _, _) => c!.Subject == "CN=doh.test");
        var m = DnsMessage.Parse(await trusting.QueryAsync(q, default));
        Assert.Equal((0xBEEF, "5.6.7.8"), (m.Id, m.Addresses[0].ToString()));
        Assert.Equal(0, seen![0] | seen[1]);
        using var strict = new DohResolver("s", "s", "doh.test", "/dns-query", [IPAddress.Loopback], new PlainEgress(), srv.Port);
        await Assert.ThrowsAsync<HttpRequestException>(() => strict.QueryAsync(q, default));
    }

    [Fact]
    public async Task Dot_client_reuses_connections_and_reconnects()
    {
        using var srv = new LocalServer(async (_, s, _, ct) =>
        {
            var tls = new SslStream(s);
            await tls.AuthenticateAsServerAsync(Certs.For("dot.test"));
            for (int i = 0; i < 2; i++) { var q = await DnsStream.ReadAsync(tls, ct); await tls.WriteAsync(DnsStream.Frame(Wire.Answer(q!, "5.6.7.8", 60)), ct); }
        });
        using var r = new DotResolver("d", "d", "dot.test", [IPAddress.Loopback], new PlainEgress(), srv.Port, (_, _, _, _) => true);
        for (int i = 0; i < 4; i++) Assert.Equal("5.6.7.8", DnsMessage.Parse(await r.QueryAsync(DnsMessage.BuildQuery("example.com", DnsType.A, (ushort)i), default)).Addresses[0].ToString());
        Assert.Equal(2, srv.Connections);
        using var strict = new DotResolver("d", "d", "dot.test", [IPAddress.Loopback], new PlainEgress(), srv.Port);
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() => strict.QueryAsync(DnsMessage.BuildQuery("example.com", DnsType.A), default));
    }

    [Theory]
    [InlineData("cloudflare-doh")] [InlineData("quad9-doh")] [InlineData("google-doh")] [InlineData("adguard-doh")] [InlineData("cloudflare-dot")] [InlineData("quad9-dot")] [InlineData("google-dot")]
    [Trait("Category", "Live")]
    public async Task Live_providers_resolve_example_com(string id)
    {
        using var r = ResolverCatalog.Create([], new PlainEgress()).Single(x => x.Id == id);
        var m = DnsMessage.Parse(await r.QueryAsync(DnsMessage.BuildQuery("example.com", DnsType.A, 3), new CancellationTokenSource(8000).Token));
        Assert.NotEmpty(m.Addresses);
    }
}
