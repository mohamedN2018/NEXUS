using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;

namespace Nexus.Tests;

public class MonitoringTests
{
    static MonitoringEngine Engine(TimeProvider? t = null, INotifier? n = null) { t ??= TimeProvider.System; return new(new DomainMap(), n ?? new Notifier(t), t, NullLogger<MonitoringEngine>.Instance); }

    [Fact]
    public async Task Real_connection_is_attributed_to_this_process()
    {
        using var c = new TcpClient();
        await c.ConnectAsync("1.1.1.1", 443);
        int port = ((IPEndPoint)c.Client.LocalEndPoint!).Port;
        using var e = Engine();
        e.Tick();
        var me = Assert.Single(e.Connections(), x => x.LocalPort == port && x.RemotePort == 443);
        Assert.Equal((Environment.ProcessId, "Established"), (me.ProcessId, me.State));
        Assert.Equal(Environment.ProcessPath, me.ExecutablePath, ignoreCase: true);
        Assert.Null(me.BytesSent); // Without ETW the engine says "unknown", not zero.
        Assert.Contains(e.Applications(), a => string.Equals(a.ExecutablePath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && a.ActiveConnections >= 1);
    }

    [Fact]
    public void Interface_counters_match_the_dotnet_view()
    {
        var ours = IpHelper.Interfaces().Where(i => i is { Hardware: true, Up: true }).ToList();
        Assert.NotEmpty(ours);
        foreach (var i in ours)
        {
            var n = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Name == i.Alias && x.OperationalStatus == OperationalStatus.Up);
            if (n is null) continue;
            var direct = IpHelper.Interface(i.Index)!.Value;
            Assert.InRange(n.GetIPStatistics().BytesReceived - (long)direct.InOctets, -50_000_000, 50_000_000);
            Assert.Equal(i.Luid, direct.Luid);
        }
    }

    static byte[] Event(int pid, uint size, string remote, string local, ushort rport, ushort lport)
    {
        byte[] r = IPAddress.Parse(remote).GetAddressBytes(), l = IPAddress.Parse(local).GetAddressBytes();
        var b = new byte[8 + r.Length * 2 + 4 + 8];
        BinaryPrimitives.WriteInt32LittleEndian(b, pid);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), size);
        r.CopyTo(b, 8); l.CopyTo(b, 8 + r.Length);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8 + r.Length * 2), rport);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10 + r.Length * 2), lport);
        return b;
    }

    [Theory]
    [InlineData(10, "93.184.216.34", "10.0.0.5", TransportProtocol.Tcp, FlowEventKind.Sent)]
    [InlineData(27, "2606:4700::1", "fd00::5", TransportProtocol.Tcp, FlowEventKind.Received)]
    [InlineData(43, "8.8.8.8", "10.0.0.5", TransportProtocol.Udp, FlowEventKind.Received)]
    public void Etw_events_are_decoded(ushort id, string remote, string local, TransportProtocol p, FlowEventKind kind)
    {
        var e = EtwNetworkTrace.ParseFlow(id, Event(77, 1500, remote, local, 443, 50000))!.Value;
        Assert.Equal((kind, p, 77, 1500u, (ushort)443, (ushort)50000), (e.Kind, e.Key.Protocol, e.Key.Pid, e.Bytes, e.Key.RemotePort, e.Key.LocalPort));
        Assert.Equal((remote, local), (FlowKey.ToAddress(e.Key.Remote).ToString(), FlowKey.ToAddress(e.Key.Local).ToString()));
        Assert.Null(EtwNetworkTrace.ParseFlow(id, new byte[10]));
        Assert.Null(EtwNetworkTrace.ParseFlow(9999, new byte[100]));
    }

    [Fact]
    public void Dns_events_link_addresses_to_domains()
    {
        var map = new DomainMap();
        using var e = new MonitoringEngine(map, new Notifier(TimeProvider.System), TimeProvider.System, NullLogger<MonitoringEngine>.Instance);
        byte[] data = [.. Encoding.Unicode.GetBytes("www.Example.com\0"), 1, 0, 0, 0, .. new byte[8], 0, 0, 0, 0, .. Encoding.Unicode.GetBytes("type:  5 cdn.example.net;::ffff:93.184.216.34;\0")];
        e.OnDns(EtwNetworkTrace.ParseDns(5, data)!);
        Assert.Equal("www.example.com", map.Find(IPAddress.Parse("93.184.216.34")));
        Assert.Equal(("A", "OK"), (e.Drain().Dns[0].Type, "OK"));
        Assert.Null(EtwNetworkTrace.ParseDns(5, new byte[7]));
    }

    [Theory]
    [InlineData(0, 20)] [InlineData(2, 24)] [InlineData(3, 60)] [InlineData(4, 60)]
    public void Process_start_events_are_decoded(byte version, int name)
    {
        var image = Encoding.Unicode.GetBytes("\\Device\\NoSuchVolume\\a b\\tool.exe\0");
        var d = new byte[name + image.Length + 12];
        BinaryPrimitives.WriteInt32LittleEndian(d, 4711);
        if (version >= 3) (d[48], d[49]) = (1, 1); // A security identifier with one part: 12 bytes.
        image.CopyTo(d, name);
        Assert.Equal(new ProcessStartEvent(4711, @"\Device\NoSuchVolume\a b\tool.exe"), EtwNetworkTrace.ParseProcessStart(version, d));
        for (int cut = 0; cut < name + 2; cut++) Assert.Null(EtwNetworkTrace.ParseProcessStart(version, d.AsSpan(0, cut)));
    }

    [Fact]
    public void A_program_that_has_already_ended_keeps_its_name()
    {
        const int gone = 0x7FFF_FFF0; // No process has this number, as after its end.
        using var e = Engine();
        e.OnFlow(new FlowEvent(FlowEventKind.Received, new FlowKey(TransportProtocol.Tcp, gone, FlowKey.V4([10, 0, 0, 5]), 50001, FlowKey.V4([1, 1, 1, 1]), 443), 500));
        Assert.Contains(e.DrainUsage(), u => u is { App: "Unknown", Down: 500 });
        e.OnProcessStart(new ProcessStartEvent(gone, @"C:\Tools\quick.exe"));
        e.OnFlow(new FlowEvent(FlowEventKind.Received, new FlowKey(TransportProtocol.Tcp, gone, FlowKey.V4([10, 0, 0, 5]), 50002, FlowKey.V4([1, 1, 1, 1]), 443), 700));
        Assert.Contains(e.DrainUsage(), u => u is { App: @"C:\Tools\quick.exe", Down: 700 });
    }

    [Fact]
    public async Task New_applications_are_announced_once_after_learning()
    {
        var n = new Notifier(TimeProvider.System);
        var seen = new List<Notification>();
        n.Published += x => { lock (seen) seen.Add(x); };
        using var c = new TcpClient();
        await c.ConnectAsync("1.1.1.1", 443);
        using (var learning = Engine(n: n)) { learning.Tick(); Assert.NotEmpty(learning.Drain().NewApps); }
        await Task.Delay(100);
        Assert.Empty(seen);
        using var e = Engine(n: n);
        e.Learning = false;
        e.Tick(); e.Tick();
        await Task.Delay(200);
        lock (seen) Assert.Single(seen, x => string.Equals(x.Subject, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Domain_map_is_bounded()
    {
        var m = new DomainMap(3);
        for (int i = 1; i <= 5; i++) m.Learn($"d{i}.example", [IPAddress.Parse($"1.1.1.{i}")]);
        Assert.Null(m.Find(IPAddress.Parse("1.1.1.1")));
        Assert.Equal("d5.example", m.Find(IPAddress.Parse("::ffff:1.1.1.5")));
    }

    [Fact]
    public void Lan_helpers()
    {
        Cidr.TryParse("192.168.1.0/29", out var c);
        Assert.Equal(["192.168.1.1", "192.168.1.6"], LanScanner.Hosts(c).Select(h => h.ToString()).Where((_, i) => i is 0 or 5));
        Assert.Equal(6, LanScanner.Hosts(c).Count());
        Assert.False(LanScanner.IsPrivate(IPAddress.Parse("8.8.8.8")));
        Assert.Contains("Raspberry", Oui.Lookup("B827EB123456"));
        Assert.Null(Oui.Lookup("DA0000123456")); // Randomised addresses have no vendor.
        Assert.True(Oui.IsLocallyAdministered("DA0000123456"));
    }

    [Fact]
    public async Task Lan_scan_refuses_networks_that_are_not_attached() =>
        await Assert.ThrowsAsync<NexusException>(() => new LanScanner(TimeProvider.System).ScanAsync("8.8.8.0/24", default));

    [Fact]
    public void Gateway_answers_arp()
    {
        var gw = LanScanner.Subnets().FirstOrDefault(s => s.Gateway is not null)?.Gateway;
        if (gw is null) return;
        Assert.Matches("^[0-9A-F]{12}$", IpHelper.Arp(IPAddress.Parse(gw)));
    }
}

public class FirewallTests
{
    [Fact]
    public void Every_group_of_filters_has_its_place_in_windows() => Assert.Equal(Enum.GetValues<Nexus.Engine.Firewall.FilterGroup>().Order(), Nexus.Engine.Firewall.Wfp.Sublayers.Keys.Order());

    [Fact]
    public void A_change_is_asked_for_again_only_when_windows_was_busy()
    {
        int calls = 0;
        Assert.Equal(7, Nexus.Engine.Firewall.FirewallEngine.Patient(() => ++calls == 1 ? throw new System.ComponentModel.Win32Exception(unchecked((int)0x80320012)) : 7));
        Assert.Equal(2, calls);
        calls = 0;
        Assert.Throws<System.ComponentModel.Win32Exception>(() => Nexus.Engine.Firewall.FirewallEngine.Patient<int>(() => { calls++; throw new System.ComponentModel.Win32Exception(unchecked((int)0x80320012)); }));
        Assert.Equal(2, calls);
        calls = 0;
        Assert.Throws<System.ComponentModel.Win32Exception>(() => Nexus.Engine.Firewall.FirewallEngine.Patient<int>(() => { calls++; throw new System.ComponentModel.Win32Exception(5); }));
        Assert.Equal(1, calls);
    }

    const string Svc = @"C:\Program Files\NEXUS\Nexus.Service.exe";
    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void Block_rule_covers_both_ip_versions_and_ignores_inactive_rules()
    {
        var f = FilterCompiler.Rules([new() { Name = "b", ApplicationPath = @"C:\a.exe" }, new() { Name = "old", ApplicationPath = @"C:\b.exe", ExpiresAt = Now.AddSeconds(-1) }, new() { Name = "d", Domain = "example.com" }], FirewallPolicy.AllowByDefault, [], Svc, Now);
        Assert.Equal(2, f.Count(x => !x.Permit));
        Assert.All(f.Where(x => !x.Permit), x => Assert.Equal(@"C:\a.exe", x.AppPath));
        Assert.All(f.Where(x => !x.Permit), x => Assert.True(x.Weight < f.First(y => y.LoopbackOnly).Weight));
    }

    [Fact]
    public void Ipv4_rule_creates_no_ipv6_filter()
    {
        var f = FilterCompiler.Rules([new() { Name = "ip", RemoteCidr = "1.2.3.0/24", Direction = RuleDirection.Both, PortFrom = 80, PortTo = 90 }], FirewallPolicy.AllowByDefault, [], Svc, Now).Where(x => !x.Permit).ToList();
        Assert.Equal([FilterLayer.OutboundV4, FilterLayer.InboundV4], f.Select(x => x.Layer));
        Assert.Equal(((ushort)80, (ushort)90), f[0].RemotePort);
    }

    [Fact]
    public void Allowlist_blocks_the_rest_but_keeps_windows_and_nexus_working()
    {
        var f = FilterCompiler.Rules([], FirewallPolicy.AllowlistOnly, [@"C:\ok.exe"], Svc, Now);
        Assert.Contains(f, x => !x.Permit && x.Weight == 0 && x.AppPath is null);
        Assert.Contains(f, x => x.Permit && x.AppPath == @"C:\ok.exe");
        Assert.Contains(f, x => x.Permit && x.AppPath == Svc);
        Assert.Contains(f, x => x.Permit && x.AppPath!.EndsWith("svchost.exe") && x.RemotePort == (53, 53));
    }

    [Fact]
    public void Asking_blocks_unknown_programs_and_keeps_windows_and_the_local_network()
    {
        var f = FilterCompiler.Rules([new() { Name = "b", ApplicationPath = @"C:\bad.exe" }], FirewallPolicy.Ask, [@"C:\ok.exe"], Svc, Now);
        Assert.All(f.Where(x => x is { Permit: false, AppPath: null }), x => Assert.Equal((FilterCompiler.Unanswered, 0), (x.Name, (int)x.Weight)));
        foreach (var app in new[] { @"C:\ok.exe", Svc, FilterCompiler.Kernel, FilterCompiler.WindowsItself[0] }) Assert.Equal(2, f.Count(x => x.Permit && x.AppPath == app));
        Assert.True(f.First(x => x.Name == "Local network").Weight < f.First(x => x.AppPath == @"C:\bad.exe").Weight); // A blocked program stays blocked there too.
        Assert.DoesNotContain(f, x => x.Layer is FilterLayer.InboundV4 && !x.Permit && x.AppPath is null);
    }

    [Fact]
    public void The_lock_leaves_only_the_local_network()
    {
        var f = FilterCompiler.Lock();
        foreach (var l in Enum.GetValues<FilterLayer>()) Assert.Single(f, x => x.Layer == l && !x.Permit && x is { AppPath: null, Remote: null, Protocol: null });
        Assert.All(f.Where(x => x.Permit), x => Assert.True(x.LoopbackOnly || x.Remote is not null || x.RemotePort is not null));
    }

    [Fact]
    public void Address_blocks_are_split_by_family_and_into_pieces()
    {
        static AddressRange R(string c) => Cidr.TryParse(c, out var x) ? x.Range : throw new ArgumentException(c);
        Assert.Equal(new AddressRange(IPAddress.Parse("10.1.0.0"), IPAddress.Parse("10.1.3.255")), R("10.1.0.0/22"));
        Assert.Equal(IPAddress.Parse("2001:db8:ffff:ffff:ffff:ffff:ffff:ffff"), R("2001:db8::/32").To);
        Assert.Empty(FilterCompiler.Addresses([], ["1.1.1.1"]));
        var f = FilterCompiler.Addresses([new("Blocked country", @"C:\a.exe", [.. Enumerable.Range(0, 1500).Select(i => R($"20.{i / 256}.{i % 256}.0/24")), R("2001:db8::/32")])], ["1.1.1.1"]);
        Assert.Equal([1000, 500, 1], f.Where(x => !x.Permit).Select(x => x.Ranges!.Count));
        Assert.All(f.Where(x => !x.Permit), x => Assert.Equal(@"C:\a.exe", x.AppPath));
        Assert.True(f.Single(x => x.Name == "Allowed address").Weight > f.First(x => !x.Permit).Weight);
    }

    [Fact]
    public void Kill_switch_blocks_everything_except_named_exceptions()
    {
        var ep = new IPEndPoint(IPAddress.Parse("203.0.113.5"), 51820);
        var f = FilterCompiler.KillSwitch(new KillSwitchPlan([42], [], [ep], AllowLan: false));
        foreach (var l in Enum.GetValues<FilterLayer>()) Assert.Single(f, x => x.Layer == l && !x.Permit && x is { AppPath: null, Remote: null, Protocol: null });
        Assert.Equal(4, f.Count(x => x.InterfaceLuid == 42));
        Assert.DoesNotContain(f, x => x.Name == "Local network");
        // Every permit carries a condition: an unconditional permit would disable the switch.
        Assert.All(f.Where(x => x.Permit), x => Assert.True(x.LoopbackOnly || x.InterfaceLuid is not null || x.Remote is not null || x.RemotePort is not null || x.AppPath is not null));
        Assert.Contains(FilterCompiler.KillSwitch(new KillSwitchPlan([42], [], [], true)), x => x.Name == "Local network");
    }

    [Fact]
    public void Next_change_finds_expiry_and_schedule_edges()
    {
        Assert.Null(FirewallEngine.NextChange([new() { Name = "x", RemoteCidr = "1.1.1.1" }], Now));
        Assert.Equal(Now.AddMinutes(5), FirewallEngine.NextChange([new() { Name = "x", RemoteCidr = "1.1.1.1", ExpiresAt = Now.AddMinutes(5) }], Now));
        var noon = new DateTimeOffset(DateTime.Today.AddHours(12));
        Assert.Equal(DateTime.Today.AddHours(17), FirewallEngine.NextChange([new() { Name = "x", RemoteCidr = "1.1.1.1", Schedule = new(127, new(17, 0), new(18, 0)) }], noon)!.Value.LocalDateTime);
    }
}

public class TraceTests
{
    [Fact]
    public void Only_traces_of_copies_that_are_gone_end()
    {
        string n = EtwNetworkTrace.DefaultSession;
        var pipes = new[] { "dev", IpcProtocol.PipeName };
        Assert.Equal([n + "-old", n + "-test-1"], EtwNetworkTrace.LeftBehind([n, n + "-old", n + "-dev", "NT Kernel Logger", n + "-test-1", n + "-mine", "NEXUS-Network-Tracer"], n + "-mine", pipes.Contains));
        Assert.Equal([n], EtwNetworkTrace.LeftBehind([n], n + "-mine", p => p == "dev"));
    }

    [Fact]
    public void A_trace_that_hears_nothing_is_started_again_and_then_reported()
    {
        var d = new MonitoringEngine.DeafCheck();
        var at = DateTimeOffset.UnixEpoch.AddYears(50);
        List<string> Run(int seconds, long bytes, bool heard) { var l = new List<string>(); for (int i = 0; i < seconds; i++) { at = at.AddSeconds(1); if (d.Look(at, bytes, heard) is var v and not MonitoringEngine.DeafCheck.Verdict.Fine) l.Add(v.ToString()); } return l; }
        Assert.Empty(Run(60, 1_000_000, true));
        Assert.Empty(Run(600, 100, false)); // A quiet line proves nothing.
        d = new(); Assert.Equal(["Restart", "GiveUp"], Run(40, 1_000_000, false));
        Assert.Equal(["Restart"], Run(320, 1_000_000, false)); // Later only now and then.
        Assert.Empty(Run(1, 1_000_000, true));
        Assert.Equal(["Restart"], Run(14, 1_000_000, false));
    }
}

public class VpnTests
{
    [Fact]
    public async Task An_adapter_that_is_still_going_away_is_waited_for()
    {
        int calls = 0;
        Task<int> Create(int failures, int code, int limitMs, CancellationToken ct = default) { calls = 0; return Adapters.CreateAsync(() => ++calls > failures ? 7 : throw new System.ComponentModel.Win32Exception(code), NullLogger.Instance, ct, limitMs, 10); }
        Assert.Equal((7, 4), (await Create(3, 183, 5000), calls));
        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => Create(int.MaxValue, 183, 60));
        Assert.True(calls > 1);
        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => Create(3, 5, 5000)); // No rights: waiting would not help.
        Assert.Equal(1, calls);
        using var stop = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(int.MaxValue, 183, 60_000, stop.Token));
    }

    /// <summary>Building a tunnel again cuts every connection, so only what really differs may cause it.</summary>
    [Fact]
    public void A_tunnel_is_built_again_only_for_a_change_with_an_effect()
    {
        var rule = new RoutingRule { Match = RouteMatch.Domain, Pattern = "example.com", Target = RouteTarget.Direct };
        var plan = new TunnelPlan { ProfileId = Guid.NewGuid(), Rules = [rule] };
        Assert.False(plan.SameAs(null));
        Assert.True((plan with { Rules = [rule with { Id = Guid.NewGuid() }] }).SameAs(plan));
        Assert.True((plan with { AllowLan = false }).SameAs(plan)); // Without a kill switch the local network is reachable anyway.
        var strict = plan with { KillSwitch = true };
        Assert.False((strict with { AllowLan = false }).SameAs(strict));
        Assert.All(new[] { strict, plan with { ProfileId = null }, plan with { Rules = [] }, plan with { Shape = true }, plan with { AnswerDns = false } }, p => Assert.False(p.SameAs(plan)));
    }

    sealed class CaptureDevice : IPacketDevice
    {
        public readonly System.Collections.Concurrent.BlockingCollection<byte[]> Out = [];
        public void Write(ReadOnlySpan<byte> p) => Out.Add(p.ToArray());
        public byte[] Next() => Out.TryTake(out var p, 3000) ? p : throw new TimeoutException("No packet");
    }

    static readonly IPAddress Self = IPAddress.Parse("10.255.77.1"), Peer = IPAddress.Parse("10.255.77.2");

    static byte[] Tcp(string src, int sport, string dst, int dport, byte flags)
    {
        var b = new byte[40];
        b[0] = 0x45; b[3] = 40; b[8] = 64; b[9] = 6;
        IPAddress.Parse(src).GetAddressBytes().CopyTo(b, 12); IPAddress.Parse(dst).GetAddressBytes().CopyTo(b, 16);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10), IpPacket.Checksum(b.AsSpan(0, 20)));
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(20), (ushort)sport); BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(22), (ushort)dport);
        b[32] = 0x50; b[33] = flags;
        uint pseudo = 0;
        for (int i = 12; i < 20; i += 2) pseudo += BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(i));
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(36), IpPacket.Checksum(b.AsSpan(20), pseudo + 6 + 20));
        return b;
    }

    static TunStack Stack(IPacketDevice d, Func<string?, string?, RouteDecision>? decide = null, Func<RouteDecision, CancellationToken, Task<IUdpChannel?>>? udp = null) => new(d, Self,
        decide ?? ((_, _) => new(RouteTarget.Direct, null, "")), (_, _, _) => throw new NotSupportedException(), udp ?? ((_, _) => Task.FromResult<IUdpChannel?>(new DirectUdp(_ => { }))),
        new TunnelHooks { FindProcess = (_, _) => @"C:\app.exe", FindDomain = _ => null, ResolveDns = (q, _) => Task.FromResult<byte[]>([.. q, 0xAA]) }, NullLogger.Instance);

    /// <summary>Two flows joined by a line that loses, repeats and reorders packets.</summary>
    sealed class BadLine(int seed, double loss) : IPacketDevice
    {
        readonly Random _r = new(seed);
        readonly System.Threading.Channels.Channel<byte[]> _q = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        public int Invalid;
        public long Payload;
        public void Write(ReadOnlySpan<byte> packet)
        {
            lock (_r)
            {
                if (IpPacket.TryParse(packet.ToArray(), out var sent)) Payload += sent.TcpPayload.Length;
                double x = _r.NextDouble();
                if (x < loss) return;
                _q.Writer.TryWrite(packet.ToArray());
                if (x > 1 - loss / 2) _q.Writer.TryWrite(packet.ToArray());
            }
        }
        public async Task DeliverTo(TcpFlow f, CancellationToken ct)
        {
            byte[]? held = null;
            void Give(byte[] packet) { if (!IpPacket.TryParse(packet, out var p) || !p.ChecksumsValid()) Interlocked.Increment(ref Invalid); else f.OnPacket(p); }
            await foreach (var b in _q.Reader.ReadAllAsync(ct))
            {
                if (loss > 0 && held is null && b.Length % 7 == 3) { held = b; continue; }
                Give(b);
                if (held is not null) { Give(held); held = null; }
            }
        }
    }

    [Theory]
    [InlineData(0.0, 8_000_000)]
    [InlineData(0.03, 400_000)]
    public async Task Tcp_flow_delivers_everything_in_order_on_a_bad_line(double loss, int size)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        BadLine toServer = new(1, loss), toClient = new(2, loss);
        using TcpFlow client = new(toServer, 1, 1000, 2, 443), server = new(toClient, 2, 443, 1, 1000);
        _ = toServer.DeliverTo(server, cts.Token); _ = toClient.DeliverTo(client, cts.Token);
        using var timer = new Timer(_ => { client.Tick(Environment.TickCount64); server.Tick(Environment.TickCount64); }, null, 20, 20);
        client.Connect();
        await Task.WhenAll(client.Established, server.Established).WaitAsync(cts.Token);
        byte[] a = new byte[size], b = new byte[size / 3];
        new Random(3).NextBytes(a); new Random(4).NextBytes(b);
        async Task Send(TcpFlow f, byte[] d) { await f.WriteAsync(d, cts.Token); f.CompleteWrites(); }
        async Task<byte[]> Receive(TcpFlow f) { var m = new MemoryStream(); await f.CopyToAsync(m, cts.Token); return m.ToArray(); }
        var (ra, rb) = (Receive(server), Receive(client));
        await Task.WhenAll(Send(client, a), Send(server, b), ra, rb);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(a)), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await ra)));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await rb)));
        Assert.Equal(0, toServer.Invalid + toClient.Invalid);
    }

    [Fact]
    public async Task Tcp_flow_sends_nothing_twice_on_a_good_line()
    {
        // The start number is random and the mistake this guards against showed up for half of them.
        for (int i = 0; i < 12; i++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            BadLine toServer = new(1, 0), toClient = new(2, 0);
            using TcpFlow client = new(toServer, 1, 1000, 2, 443), server = new(toClient, 2, 443, 1, 1000);
            _ = toServer.DeliverTo(server, cts.Token); _ = toClient.DeliverTo(client, cts.Token);
            client.Connect();
            await server.Established.WaitAsync(cts.Token);
            await server.WriteAsync(new byte[300_000], cts.Token);
            var buf = new byte[65536];
            for (int got = 0; got < 300_000;) got += await client.ReadAsync(buf, cts.Token);
            Assert.Equal(300_000, toClient.Payload);
        }
    }

    [Fact]
    public async Task Tcp_flow_stops_the_sender_when_the_reader_is_slow()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        BadLine toServer = new(1, 0), toClient = new(2, 0);
        using TcpFlow client = new(toServer, 1, 1000, 2, 443), server = new(toClient, 2, 443, 1, 1000);
        _ = toServer.DeliverTo(server, cts.Token); _ = toClient.DeliverTo(client, cts.Token);
        using var timer = new Timer(_ => { client.Tick(Environment.TickCount64); server.Tick(Environment.TickCount64); }, null, 20, 20);
        client.Connect();
        await server.Established.WaitAsync(cts.Token);
        var send = client.WriteAsync(new byte[3_000_000], cts.Token).AsTask();
        await Task.Delay(500);
        Assert.False(send.IsCompleted); // Memory stays bounded.
        long got = 0; var buf = new byte[65536];
        while (got < 3_000_000) got += await server.ReadAsync(buf, cts.Token);
        await send;
        client.Abort();
        await Assert.ThrowsAsync<IOException>(async () => _ = await server.ReadAsync(buf, cts.Token));
    }

    [Fact]
    public void Tcp_handshake_and_resets()
    {
        var d = new CaptureDevice();
        using var s = Stack(d);
        s.OnPacket(Tcp("10.255.77.1", 50000, "93.184.216.34", 443, 0x02));
        IpPacket.TryParse(d.Next(), out var synAck);
        Assert.Equal(("93.184.216.34", (ushort)443, (ushort)50000, (byte)0x12), (IpPacket.ToIp(synAck.Source).ToString(), synAck.SourcePort, synAck.DestinationPort, synAck.TcpFlags));
        Assert.True(synAck.ChecksumsValid());
        s.OnPacket(Tcp("192.168.1.5", 50001, "93.184.216.34", 443, 0x02)); // Foreign source address: ignored.
        Assert.False(d.Out.TryTake(out _, 200));
        s.OnPacket(Tcp("10.255.77.1", 50001, "93.184.216.34", 443, 0x10)); // Connection from before the engine started: reset.
        IpPacket.TryParse(d.Next(), out var rst);
        Assert.Equal((0x14, 50001), (rst.TcpFlags, rst.DestinationPort));
    }

    [Fact]
    public async Task Udp_flows_through_and_dns_is_answered_locally()
    {
        using var echo = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        _ = Task.Run(async () => { while (true) { var m = await echo.ReceiveAsync(); await echo.SendAsync(m.Buffer.Reverse().ToArray(), m.RemoteEndPoint); } });
        var d = new CaptureDevice();
        using var s = Stack(d);
        uint self = IpPacket.ToUInt(Self), lo = IpPacket.ToUInt(IPAddress.Loopback);
        ushort port = (ushort)((IPEndPoint)echo.Client.LocalEndPoint!).Port;
        s.OnPacket(IpPacket.BuildUdp(self, 40000, lo, port, "abc"u8));
        IpPacket.TryParse(d.Next(), out var p);
        Assert.Equal(("cba", (ushort)40000, port), (Encoding.ASCII.GetString(p.UdpPayload), p.DestinationPort, p.SourcePort));
        Assert.True(p.ChecksumsValid());
        s.OnPacket(IpPacket.BuildUdp(self, 40001, IpPacket.ToUInt(IPAddress.Parse("8.8.8.8")), 53, [1, 2]));
        IpPacket.TryParse(d.Next(), out var dns);
        Assert.Equal(new byte[] { 1, 2, 0xAA }, dns.UdpPayload.ToArray());
        await Task.CompletedTask;
    }

    [Fact]
    public void Random_bytes_do_not_crash_the_packet_engine()
    {
        var r = new Random(3);
        using var s = Stack(new CaptureDevice(), (_, _) => new(RouteTarget.Block, null, ""));
        for (int i = 0; i < 50_000; i++) { var b = new byte[r.Next(0, 80)]; r.NextBytes(b); if (b.Length > 0) b[0] = 0x45; if (b.Length > 15) Self.GetAddressBytes().CopyTo(b, 12); s.OnPacket(b); }
    }

    [Fact]
    public async Task Sni_is_read_from_a_real_client_hello()
    {
        byte[] hello = [];
        using var srv = new LocalServer(async (_, s, _, ct) => { var b = new byte[8192]; int n = await s.ReadAsync(b, ct); hello = b[..n]; });
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, srv.Port);
        await Assert.ThrowsAnyAsync<Exception>(() => new SslStream(c.GetStream()).AuthenticateAsClientAsync("www.example.com"));
        Assert.Equal("www.example.com", SniSniffer.FromClientHello(hello));
        for (int i = 0; i < hello.Length; i += 3) SniSniffer.FromClientHello(hello.AsSpan(0, i));
        Assert.Equal("example.com", SniSniffer.FromHttp("GET / HTTP/1.1\r\nHost: Example.com:80\r\n\r\n"u8));
    }

    static async Task<string> RoundTrip(Stream s) { await s.WriteAsync("ping"u8.ToArray()); var b = new byte[4]; await s.ReadExactlyAsync(b); return Encoding.ASCII.GetString(b); }

    [Theory]
    [InlineData(null, null, null, true)] [InlineData("u", "p", "p", true)] [InlineData("u", "p", "wrong", false)] [InlineData("u", "p", null, false)]
    public async Task Socks5_handshake(string? user, string? pass, string? given, bool ok)
    {
        using var echo = LocalServer.Echo();
        using var proxy = LocalServer.Socks5(user, pass);
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var t = Socks5.RequestAsync(c.GetStream(), 1, "127.0.0.1", echo.Port, new ProxyCredentials(given is null ? null : user, given), default);
        if (ok) { await t; Assert.Equal("ping", await RoundTrip(c.GetStream())); }
        else await Assert.ThrowsAsync<NexusException>(() => t);
    }

    [Theory]
    [InlineData(null, true)] [InlineData("u:p", true)] [InlineData("u:other", false)]
    public async Task Http_connect_handshake(string? required, bool ok)
    {
        using var echo = LocalServer.Echo();
        using var proxy = LocalServer.HttpProxy(required);
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var t = HttpConnect.RequestAsync(c.GetStream(), "127.0.0.1", echo.Port, new ProxyCredentials("u", "p"), default);
        if (ok) { await t; Assert.Equal("ping", await RoundTrip(c.GetStream())); }
        else await Assert.ThrowsAsync<NexusException>(() => t);
    }

    [Fact]
    public async Task Socks5_udp_relay()
    {
        using var echo = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        _ = Task.Run(async () => { var m = await echo.ReceiveAsync(); await echo.SendAsync(m.Buffer, m.RemoteEndPoint); });
        using var proxy = LocalServer.Socks5();
        var control = new TcpClient();
        await control.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var relay = await Socks5.RequestAsync(control.GetStream(), 3, "0.0.0.0", 0, new(null, null), default);
        using var u = new SocksUdp(control.GetStream(), new DirectUdp(_ => { }), relay);
        var to = (IPEndPoint)echo.Client.LocalEndPoint!;
        await u.SendAsync(to, [1, 2, 3], default);
        var (from, data) = await u.ReceiveAsync(new CancellationTokenSource(3000).Token);
        Assert.Equal((to.Port, 3), (from.Port, data.Length));
    }

    [Fact]
    public void WireGuard_binary_layout()
    {
        var c = WireGuardConfig.Parse(DomainTests.Wg());
        var b = WireGuardAdapter.Serialize(c, new IPEndPoint(IPAddress.Parse("203.0.113.5"), 51820));
        Assert.Equal(80 + 136 + 2 * 24, b.Length);
        Assert.Equal(1u, BitConverter.ToUInt32(b, 72));
        Assert.Equal(25, BitConverter.ToUInt16(b, 80 + 72));
        Assert.Equal((2, 51820), (BitConverter.ToUInt16(b, 156), BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(158))));
        Assert.Equal(new byte[] { 203, 0, 113, 5 }, b[160..164]);
        Assert.Equal(2u, BitConverter.ToUInt32(b, 80 + 128));
        Assert.Equal((23, 0), (BitConverter.ToUInt16(b, 216 + 24 + 16), b[216 + 24 + 18]));
    }

    [Fact]
    public void Driver_libraries_are_the_pinned_official_builds() { Assert.NotEqual(0, NativeLibraries.Load("wintun.dll")); Assert.NotEqual(0, NativeLibraries.Load("wireguard.dll")); }
}
