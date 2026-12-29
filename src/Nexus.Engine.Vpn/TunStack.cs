using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Vpn;

/// <summary>Callbacks the packet engine needs from the rest of the service.</summary>
public sealed record TunnelHooks
{
    /// <summary>Executable that owns a local port, or null when unknown.</summary>
    public required Func<TransportProtocol, IPEndPoint, string?> FindProcess { get; init; }
    public required Func<IPAddress, string?> FindDomain { get; init; }
    /// <summary>Answers a raw DNS query, so that DNS sent to any server stays inside NEXUS.</summary>
    public required Func<byte[], CancellationToken, Task<byte[]>> ResolveDns { get; init; }
}

/// <summary>
/// Turns IP packets from a TUN adapter into ordinary sockets: TCP connections and UDP flows of programs end here, and
/// NEXUS opens the matching connection on the chosen path.
/// </summary>
sealed class TunStack(IPacketDevice device, IPAddress address, Func<string?, string?, RouteDecision> decide,
    Func<RouteDecision, IPEndPoint, CancellationToken, Task<Stream>> connect, Func<RouteDecision, CancellationToken, Task<IUdpChannel?>> openUdp,
    TunnelHooks hooks, ILogger log, BandwidthShaper? shaper = null, bool answerDns = true) : IDisposable
{
    const int MaxTcp = 8192, MaxUdp = 4096;
    static readonly TimeSpan UdpIdle = TimeSpan.FromSeconds(60);

    sealed class UdpFlow { public required Channel Queue; public long Touched; }
    sealed class Channel { public readonly System.Threading.Channels.Channel<byte[]> C = System.Threading.Channels.Channel.CreateBounded<byte[]>(new System.Threading.Channels.BoundedChannelOptions(256) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest }); }

    readonly uint _self = IpPacket.ToUInt(address);
    readonly ConcurrentDictionary<(ushort Port, uint Ip, ushort DstPort), TcpFlow> _tcp = new();
    readonly ConcurrentDictionary<(ushort Port, uint Ip, ushort DstPort), UdpFlow> _udp = new();
    readonly CancellationTokenSource _stop = new();
    Timer? _sweep, _retransmit, _balance;
    long _up, _down;

    public int ActiveFlows => _tcp.Count + _udp.Count;
    public long BytesUp => Interlocked.Read(ref _up);
    public long BytesDown => Interlocked.Read(ref _down);

    public void Start()
    {
        _sweep = new Timer(_ => Sweep(), null, 10_000, 10_000);
        if (shaper is not null) _balance = new Timer(_ => shaper.Tick(), null, 200, 200);
        _retransmit = new Timer(_ => { long now = Environment.TickCount64; foreach (var f in _tcp.Values) f.Tick(now); }, null, 100, 100);
    }

    public void OnPacket(Span<byte> raw)
    {
        if (!IpPacket.TryParse(raw, out var p) || p.Source != _self) return;
        uint dst = p.Destination;
        if (dst >> 28 >= 14 || dst == 0) return; // Multicast, reserved and broadcast do not cross a tunnel.
        if (p.Protocol == 6) OnTcp(p);
        else if (p.Protocol == 17) OnUdp(p);
    }

    void OnTcp(IpPacket p)
    {
        var key = (p.SourcePort, p.Destination, p.DestinationPort);
        if (_tcp.TryGetValue(key, out var f))
        {
            if (f.OnPacket(p)) return;
            f.Abort();
            _tcp.TryRemove(key, out _);
        }
        if ((p.TcpFlags & 0x12) != 0x02)
        {
            // Left over from before the engine started. A reset makes the program reconnect at once.
            if ((p.TcpFlags & 0x04) == 0) device.Write(IpPacket.BuildTcp(p.Destination, p.DestinationPort, _self, p.SourcePort, p.TcpAck, p.TcpSeq + (uint)p.TcpPayload.Length, 0x14, 0, [], []));
            return;
        }
        if (_tcp.Count >= MaxTcp) return;
        _tcp[key] = f = new TcpFlow(device, p.Destination, p.DestinationPort, _self, p.SourcePort);
        f.OnPacket(p);
        _ = Task.Run(() => RelayAsync(f, key));
    }

    void Sweep()
    {
        long now = Environment.TickCount64;
        foreach (var (k, f) in _tcp) if (f.Finished) _tcp.TryRemove(new(k, f));
        foreach (var (k, f) in _udp) if (now - f.Touched > UdpIdle.TotalMilliseconds && _udp.TryRemove(k, out _)) f.Queue.C.Writer.TryComplete();
    }

    async Task RelayAsync(TcpFlow local, (ushort Port, uint Ip, ushort DstPort) key)
    {
        var dest = new IPEndPoint(IpPacket.ToIp(key.Ip), key.DstPort);
        try
        {
            await local.Established.ConfigureAwait(false);
            var app = hooks.FindProcess(TransportProtocol.Tcp, new IPEndPoint(address, key.Port));
            byte[] first = [];
            string? domain = null;
            if (dest.Port is 443 or 80 or 8443 or 8080)
            {
                first = await FirstBytesAsync(local, _stop.Token).ConfigureAwait(false);
                domain = dest.Port is 80 or 8080 ? SniSniffer.FromHttp(first) : SniSniffer.FromClientHello(first);
            }
            var decision = decide(app, domain ?? hooks.FindDomain(dest.Address));
            log.LogDebug("TCP {Destination} from {App} ({Domain}): {Target}, {Reason}", dest, app, domain, decision.Target, decision.Reason);
            if (decision.Target == RouteTarget.Block) { local.Abort(); return; }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var remote = await connect(decision, dest, cts.Token).ConfigureAwait(false);
            var shape = shaper?.For(new TrafficFlow(app, dest.Address, dest.Port, TransportProtocol.Tcp, domain ?? hooks.FindDomain(dest.Address)));
            if (first.Length > 0) { if (shape is not null) await shape.PassAsync(FlowDirection.Up, first.Length, _stop.Token).ConfigureAwait(false); await remote.WriteAsync(first, _stop.Token).ConfigureAwait(false); Interlocked.Add(ref _up, first.Length); }
            // When one direction fails, the other must not wait forever.
            using var both = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var up = PumpAsync(local, remote, n => Interlocked.Add(ref _up, n), both, shape, FlowDirection.Up);
            var down = PumpAsync(remote, local, n => Interlocked.Add(ref _down, n), both, shape, FlowDirection.Down);
            await Task.WhenAll(up, down).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or NexusException or ObjectDisposedException or System.Security.Authentication.AuthenticationException)
        {
            // A reset tells the application at once that the connection failed, instead of letting it wait.
            local.Abort();
            if (ex is NexusException) log.LogInformation("Connection to {Destination} failed: {Reason}", dest, ex.Message);
            else log.LogDebug("TCP {Destination} ended: {Reason}", dest, ex.Message);
        }
        catch (Exception ex) { log.LogError(ex, "Relay failed"); local.Abort(); }
    }

    static async Task<byte[]> FirstBytesAsync(Stream s, CancellationToken ct)
    {
        // Protocols where the server speaks first send nothing here, hence the short limit.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(300);
        var buf = new byte[4096];
        int n = 0;
        try
        {
            while (n < buf.Length)
            {
                int r = await s.ReadAsync(buf.AsMemory(n), cts.Token).ConfigureAwait(false);
                if (r == 0) break;
                n += r;
                // Post-quantum key shares split the ClientHello over several segments; read until the record is whole.
                if (buf[0] != 22 || (n >= 5 && n >= 5 + ((buf[3] << 8) | buf[4]))) break;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return buf[..n];
    }

    static async Task PumpAsync(Stream from, Stream to, Action<int> count, CancellationTokenSource both, BandwidthShaper.FlowShaper? shape, FlowDirection direction)
    {
        var ct = both.Token;
        var buf = ArrayPool<byte>.Shared.Rent(32 * 1024);
        try
        {
            int n;
            while ((n = await from.ReadAsync(shape is null ? buf : buf.AsMemory(0, shape.Piece(direction, buf.Length)), ct).ConfigureAwait(false)) > 0)
            {
                if (shape is not null) await shape.PassAsync(direction, n, ct).ConfigureAwait(false);
                await to.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                count(n);
            }
            // Pass the half-close on, so that request/response protocols finish cleanly.
            if (to is TcpFlow flow) flow.CompleteWrites();
            else if (to is NetworkStream ns) ns.Socket.Shutdown(SocketShutdown.Send);
            else if (to is System.Net.Security.SslStream tls) await tls.ShutdownAsync().ConfigureAwait(false);
        }
        catch { both.Cancel(); throw; }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    void OnUdp(IpPacket p)
    {
        var key = (p.SourcePort, p.Destination, p.DestinationPort);
        var data = p.UdpPayload.ToArray();
        if (answerDns && key.DestinationPort == 53) { _ = AnswerDnsAsync(key, data); return; }
        if (!_udp.TryGetValue(key, out var f))
        {
            if (_udp.Count >= MaxUdp) return;
            _udp[key] = f = new UdpFlow { Queue = new Channel() };
            _ = RunUdpAsync(key, f);
        }
        f.Touched = Environment.TickCount64;
        f.Queue.C.Writer.TryWrite(data);
    }

    async Task AnswerDnsAsync((ushort Port, uint Ip, ushort DstPort) k, byte[] query)
    {
        try { device.Write(IpPacket.BuildUdp(k.Ip, k.DstPort, _self, k.Port, await hooks.ResolveDns(query, _stop.Token).ConfigureAwait(false))); }
        catch (OperationCanceledException) { }
    }

    async Task RunUdpAsync((ushort Port, uint Ip, ushort DstPort) k, UdpFlow f)
    {
        var dest = new IPEndPoint(IpPacket.ToIp(k.Ip), k.DstPort);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            var app = hooks.FindProcess(TransportProtocol.Udp, new IPEndPoint(address, k.Port));
            var decision = decide(app, hooks.FindDomain(dest.Address));
            var shape = shaper?.For(new TrafficFlow(app, dest.Address, dest.Port, TransportProtocol.Udp, hooks.FindDomain(dest.Address)));
            // A null channel means that the route has no UDP. Browsers then fall back from QUIC to TCP.
            using var channel = decision.Target == RouteTarget.Block ? null : await openUdp(decision, cts.Token).ConfigureAwait(false);
            if (channel is null) { await foreach (var _ in f.Queue.C.Reader.ReadAllAsync(cts.Token).ConfigureAwait(false)) { } return; }
            var receive = Task.Run(async () =>
            {
                while (true)
                {
                    var (from, data) = await channel.ReceiveAsync(cts.Token).ConfigureAwait(false);
                    if (!from.Address.Equals(dest.Address)) continue;
                    f.Touched = Environment.TickCount64;
                    // While this waits, the socket buffer fills and drops: UDP senders take that as the sign to slow down.
                    if (shape is not null) await shape.PassAsync(FlowDirection.Down, data.Length, cts.Token).ConfigureAwait(false);
                    Interlocked.Add(ref _down, data.Length);
                    device.Write(IpPacket.BuildUdp(k.Ip, (ushort)from.Port, _self, k.Port, data));
                }
            }, cts.Token);
            await foreach (var data in f.Queue.C.Reader.ReadAllAsync(cts.Token).ConfigureAwait(false))
            {
                if (shape is not null) await shape.PassAsync(FlowDirection.Up, data.Length, cts.Token).ConfigureAwait(false);
                await channel.SendAsync(dest, data, cts.Token).ConfigureAwait(false);
                Interlocked.Add(ref _up, data.Length);
            }
            cts.Cancel();
            await receive.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or NexusException or IOException or ObjectDisposedException) { }
        finally { _udp.TryRemove(k, out _); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _sweep?.Dispose();
        _retransmit?.Dispose();
        _balance?.Dispose();
        foreach (var f in _tcp.Values) f.Abort();
    }
}

interface IUdpChannel : IDisposable
{
    ValueTask SendAsync(IPEndPoint to, byte[] data, CancellationToken ct);
    ValueTask<(IPEndPoint From, byte[] Data)> ReceiveAsync(CancellationToken ct);
}

sealed class DirectUdp : IUdpChannel
{
    readonly Socket _s = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    readonly byte[] _buf = new byte[65535];
    public DirectUdp(Action<Socket> bind)
    {
        bind(_s);
        _s.IOControl(unchecked((int)0x9800000C), [0], null);
        _s.Bind(new IPEndPoint(IPAddress.Any, 0));
    }
    public async ValueTask SendAsync(IPEndPoint to, byte[] data, CancellationToken ct) => await _s.SendToAsync(data, SocketFlags.None, to, ct).ConfigureAwait(false);
    public async ValueTask<(IPEndPoint, byte[])> ReceiveAsync(CancellationToken ct)
    {
        var r = await _s.ReceiveFromAsync(_buf, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct).ConfigureAwait(false);
        return ((IPEndPoint)r.RemoteEndPoint, _buf[..r.ReceivedBytes]);
    }
    public void Dispose() => _s.Dispose();
}

/// <summary>SOCKS5 UDP ASSOCIATE. The control connection must stay open for as long as the relay is used.</summary>
sealed class SocksUdp(Stream control, DirectUdp socket, IPEndPoint relay) : IUdpChannel
{
    public ValueTask SendAsync(IPEndPoint to, byte[] data, CancellationToken ct) =>
        socket.SendAsync(relay, [0, 0, 0, 1, .. to.Address.GetAddressBytes(), (byte)(to.Port >> 8), (byte)to.Port, .. data], ct);

    public async ValueTask<(IPEndPoint, byte[])> ReceiveAsync(CancellationToken ct)
    {
        while (true)
        {
            var (from, d) = await socket.ReceiveAsync(ct).ConfigureAwait(false);
            if (!from.Equals(relay) || d.Length < 10 || d[2] != 0 || d[3] != 1) continue;
            return (new IPEndPoint(new IPAddress(d.AsSpan(4, 4)), (d[8] << 8) | d[9]), d[10..]);
        }
    }

    public void Dispose() { control.Dispose(); socket.Dispose(); }
}
