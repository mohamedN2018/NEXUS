using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Dns;

namespace Nexus.Tests;

sealed class Clock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now = start;
    public override DateTimeOffset GetUtcNow() => Now;
}

sealed class PlainEgress : IEgress
{
    public void Bind(Socket s, Guid? id = null) { }
    public async Task<Stream> OpenAsync(IPAddress a, int port, CancellationToken ct)
    {
        var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try { await s.ConnectAsync(a, port, ct); return new NetworkStream(s, true); } catch { s.Dispose(); throw; }
    }
}

sealed class FakeSystemDns : ISystemDns
{
    public List<IPAddress> Current = [IPAddress.Parse("192.168.1.1")], Network = [];
    public int Calls;
    public IReadOnlyList<IPAddress> CurrentServers() => Current;
    public IReadOnlyList<IPAddress> NetworkServers() => Network;
    public IReadOnlyList<string> Suffixes() => ["office.example"];
    public int UseLocalProxy(bool v6) { Calls++; Current = [IPAddress.Loopback]; return 1; }
    public void FlushCache() { }
}

sealed class FakeResolver(string id, Func<DnsMessage, byte[], byte[]> answer, ResolverKind kind = ResolverKind.DnsOverHttps) : IResolver
{
    public int Calls;
    public TimeSpan Delay;
    public Exception? Fail;
    public string Id => id;
    public string Name => id;
    public ResolverKind Kind => kind;
    public string Endpoint => "fake";
    public async Task<byte[]> QueryAsync(byte[] q, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        if (Fail is not null) throw Fail;
        return answer(DnsMessage.Parse(q), q);
    }
    public void Reset() { }
    public void Dispose() { }

    public static FakeResolver Address(string id, string ip, uint ttl = 300) => new(id, (m, q) => Wire.Answer(q, ip, ttl));
}

static class Wire
{
    public static byte[] Answer(byte[] query, string ip, uint ttl)
    {
        var r = DnsMessage.BuildReply(query, DnsRcode.NoError);
        if (DnsMessage.Parse(query).Question.Type != (ushort)DnsType.A) return r;
        r[7] = 1;
        return [.. r, 0xC0, 12, 0, 1, 0, 1, (byte)(ttl >> 24), (byte)(ttl >> 16), (byte)(ttl >> 8), (byte)ttl, 0, 4, .. IPAddress.Parse(ip).GetAddressBytes()];
    }
}

static class Certs
{
    static readonly ConcurrentDictionary<string, X509Certificate2> Cache = new();
    public static X509Certificate2 For(string host) => Cache.GetOrAdd(host, h =>
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest($"CN={h}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(h);
        req.CertificateExtensions.Add(san.Build());
        using var c = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
    });
}

/// <summary>Accepts TCP connections on loopback and runs a handler for each.</summary>
sealed class LocalServer : IDisposable
{
    readonly TcpListener _l;
    readonly CancellationTokenSource _cts = new();
    public int Port { get; }
    public int Connections;
    public ConcurrentQueue<string> Log { get; } = new();

    public LocalServer(Func<LocalServer, Stream, Socket, CancellationToken, Task> handler, int port = 0)
    {
        _l = new TcpListener(IPAddress.Loopback, port);
        _l.Start();
        Port = ((IPEndPoint)_l.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            while (!_cts.IsCancellationRequested)
            {
                var s = await _l.AcceptSocketAsync(_cts.Token);
                Interlocked.Increment(ref Connections);
                _ = Task.Run(async () => { using var ns = new NetworkStream(s, true); try { await handler(this, ns, s, _cts.Token); } catch (Exception) { } });
            }
        });
    }

    public static LocalServer Echo() => new(async (_, s, _, ct) => { var b = new byte[4096]; int n; while ((n = await s.ReadAsync(b, ct)) > 0) await s.WriteAsync(b.AsMemory(0, n), ct); });

    /// <summary>HTTPS server. A null status means: accept TLS but never answer.</summary>
    public static LocalServer Https(string certHost, int? status, int delayMs = 0, Func<string?, bool>? cutOnName = null) => new(async (srv, s, sock, ct) =>
    {
        bool cut = false;
        var tls = new SslStream(s);
        await tls.AuthenticateAsServerAsync((_, hello, _, _) =>
        {
            srv.Log.Enqueue($"sni:{hello.ServerName}");
            if (cutOnName?.Invoke(hello.ServerName) == true) { cut = true; sock.LingerState = new LingerOption(true, 0); sock.Close(); }
            return ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificate = Certs.For(certHost) });
        }, null, ct);
        if (cut) return;
        var b = new byte[4096];
        int n = await tls.ReadAsync(b, ct);
        srv.Log.Enqueue(Encoding.ASCII.GetString(b, 0, n));
        if (status is null) { await Task.Delay(30_000, ct); return; }
        await Task.Delay(delayMs, ct);
        await tls.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), ct);
        await tls.ShutdownAsync();
    });

    /// <summary>Real SOCKS5 server (CONNECT and UDP ASSOCIATE), optionally with a password.</summary>
    /// <param name="map">Sends connections for a made-up test address to a server on this PC.</param>
    public static LocalServer Socks5(string? user = null, string? pass = null, int listenPort = 0, Func<string, int, (string Host, int Port)>? map = null) => new(async (srv, s, _, ct) =>
    {
        var h = new byte[2];
        await s.ReadExactlyAsync(h, ct);
        var methods = new byte[h[1]];
        await s.ReadExactlyAsync(methods, ct);
        if (user is not null)
        {
            if (!methods.Contains((byte)2)) { await s.WriteAsync(new byte[] { 5, 0xFF }, ct); return; }
            await s.WriteAsync(new byte[] { 5, 2 }, ct);
            await s.ReadExactlyAsync(h, ct);
            var u = new byte[h[1]]; await s.ReadExactlyAsync(u, ct);
            var l = new byte[1]; await s.ReadExactlyAsync(l, ct);
            var p = new byte[l[0]]; await s.ReadExactlyAsync(p, ct);
            bool ok = Encoding.UTF8.GetString(u) == user && Encoding.UTF8.GetString(p) == pass;
            await s.WriteAsync(new byte[] { 1, (byte)(ok ? 0 : 1) }, ct);
            if (!ok) return;
        }
        else await s.WriteAsync(new byte[] { 5, 0 }, ct);
        var r = new byte[4];
        await s.ReadExactlyAsync(r, ct);
        string host;
        if (r[3] == 3) { var l = new byte[1]; await s.ReadExactlyAsync(l, ct); var n = new byte[l[0]]; await s.ReadExactlyAsync(n, ct); host = Encoding.ASCII.GetString(n); }
        else { var a = new byte[r[3] == 1 ? 4 : 16]; await s.ReadExactlyAsync(a, ct); host = new IPAddress(a).ToString(); }
        var pb = new byte[2];
        await s.ReadExactlyAsync(pb, ct);
        int port = (pb[0] << 8) | pb[1];
        srv.Log.Enqueue($"{r[1]} {host}:{port}");
        if (r[1] == 3)
        {
            using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var outside = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int rp = ((IPEndPoint)relay.Client.LocalEndPoint!).Port;
            await s.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, (byte)(rp >> 8), (byte)rp }, ct);
            UdpReceiveResult? last = null;
            var answers = Task.Run(async () => { while (true) { var back = await outside.ReceiveAsync(ct); if (last is { } to) await relay.SendAsync((byte[])[.. to.Buffer.AsSpan(0, 10), .. back.Buffer], to.RemoteEndPoint, ct); } }, ct);
            while (true)
            {
                var d = await relay.ReceiveAsync(ct);
                last = d;
                (string Host, int Port) to = (new IPAddress(d.Buffer.AsSpan(4, 4)).ToString(), (d.Buffer[8] << 8) | d.Buffer[9]);
                if (map is not null) to = map(to.Host, to.Port);
                await outside.SendAsync(d.Buffer.AsMemory(10), new IPEndPoint(IPAddress.Parse(to.Host), to.Port), ct);
            }
        }
        if (map is not null) (host, port) = map(host, port);
        using var up = new TcpClient { NoDelay = true };
        ((NetworkStream)s).Socket.NoDelay = true;
        try { await up.ConnectAsync(host, port, ct); } catch (SocketException) { await s.WriteAsync(new byte[] { 5, 5, 0, 1, 0, 0, 0, 0, 0, 0 }, ct); return; }
        await s.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, ct);
        await Task.WhenAny(s.CopyToAsync(up.GetStream(), ct), up.GetStream().CopyToAsync(s, ct));
    }, listenPort);

    public static LocalServer HttpProxy(string? basic = null) => new(async (srv, s, _, ct) =>
    {
        var head = new StringBuilder();
        var b = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) { await s.ReadExactlyAsync(b, ct); head.Append((char)b[0]); }
        var text = head.ToString();
        srv.Log.Enqueue(text.Split("\r\n")[0]);
        if (basic is not null && !text.Contains($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes(basic))}", StringComparison.Ordinal)) { await s.WriteAsync("HTTP/1.1 407 Auth\r\n\r\n"u8.ToArray(), ct); return; }
        var target = text.Split(' ')[1].Split(':');
        using var up = new TcpClient();
        await up.ConnectAsync(target[0], int.Parse(target[1]), ct);
        await s.WriteAsync("HTTP/1.1 200 OK\r\nX: y\r\n\r\n"u8.ToArray(), ct);
        await Task.WhenAny(s.CopyToAsync(up.GetStream(), ct), up.GetStream().CopyToAsync(s, ct));
    });

    public void Dispose() { _cts.Cancel(); _l.Stop(); }
}

sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("nexus-test-").FullName;
    public string File(string n) => System.IO.Path.Combine(Path, n);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}
