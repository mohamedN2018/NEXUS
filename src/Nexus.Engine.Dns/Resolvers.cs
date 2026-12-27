using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using Nexus.Application;

namespace Nexus.Engine.Dns;

public interface IResolver : IDisposable
{
    string Id { get; }
    string Name { get; }
    ResolverKind Kind { get; }
    string Endpoint { get; }
    /// <summary>Sends one wire-format query and returns the wire-format answer.</summary>
    Task<byte[]> QueryAsync(byte[] query, CancellationToken ct);
    /// <summary>Drops pooled connections after a route change.</summary>
    void Reset();
}

public static class ResolverCatalog
{
    /// <summary>Bootstrap addresses are the providers' published anycast addresses, so no plain DNS lookup is ever needed.</summary>
    static readonly (string Id, string Name, string Host, string Path, string[] Ips)[] Providers =
    [
        ("cloudflare", "Cloudflare", "cloudflare-dns.com", "/dns-query", ["1.1.1.1", "1.0.0.1"]),
        ("quad9", "Quad9 (malware blocking)", "dns.quad9.net", "/dns-query", ["9.9.9.9", "149.112.112.112"]),
        ("google", "Google", "dns.google", "/dns-query", ["8.8.8.8", "8.8.4.4"]),
        ("adguard", "AdGuard (ad blocking)", "dns.adguard-dns.com", "/dns-query", ["94.140.14.14", "94.140.15.15"]),
        ("mullvad", "Mullvad", "dns.mullvad.net", "/dns-query", ["194.242.2.2"]),
    ];

    public static IReadOnlyList<IResolver> Create(IReadOnlyList<CustomResolver> custom, IEgress egress)
    {
        var list = new List<IResolver>();
        foreach (var p in Providers)
        {
            var ips = p.Ips.Select(IPAddress.Parse).ToArray();
            list.Add(new DohResolver($"{p.Id}-doh", $"{p.Name} DoH", p.Host, p.Path, ips, egress));
            list.Add(new DotResolver($"{p.Id}-dot", $"{p.Name} DoT", p.Host, ips, egress));
        }
        foreach (var c in custom)
        {
            var ip = IPAddress.Parse(c.BootstrapIp);
            list.Add(c.Kind switch
            {
                ResolverKind.DnsOverHttps => new DohResolver(c.Id, c.Name, c.Host, c.Path, [ip], egress),
                ResolverKind.DnsOverTls => new DotResolver(c.Id, c.Name, c.Host, [ip], egress),
                _ => new PlainResolver(c.Id, c.Name, [new IPEndPoint(ip, 53)], egress),
            });
        }
        return list;
    }
}

static class Dial
{
    /// <summary>Tries each address in turn, so one dead anycast address does not fail the resolver.</summary>
    public static async Task<Stream> TcpAsync(IPAddress[] addresses, int port, IEgress egress, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            bool last = i == addresses.Length - 1;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!last) cts.CancelAfter(1200);
            try { return await egress.OpenAsync(addresses[i], port, cts.Token).ConfigureAwait(false); }
            catch (Exception) when (!last && !ct.IsCancellationRequested) { }
        }
    }
}

public sealed class DohResolver : IResolver
{
    static readonly MediaTypeHeaderValue DnsMessageType = new("application/dns-message");
    readonly IPAddress[] _ips;
    readonly int _port;
    readonly IEgress _egress;
    readonly Uri _uri;
    readonly RemoteCertificateValidationCallback? _validate;
    HttpClient _http;

    /// <param name="validate">Test hook for a local server with a private certificate. Production code passes null.</param>
    public DohResolver(string id, string name, string host, string path, IPAddress[] ips, IEgress egress, int port = 443, RemoteCertificateValidationCallback? validate = null)
    {
        (Id, Name, _ips, _egress, _port, _validate) = (id, name, ips, egress, port, validate);
        _uri = new UriBuilder("https", host, port, path).Uri;
        _http = NewClient();
    }

    public string Id { get; }
    public string Name { get; }
    public ResolverKind Kind => ResolverKind.DnsOverHttps;
    public string Endpoint => _uri.ToString();

    HttpClient NewClient() => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) => await Dial.TcpAsync(_ips, _port, _egress, ct).ConfigureAwait(false),
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2), PooledConnectionLifetime = TimeSpan.FromMinutes(15),
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = _validate },
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<byte[]> QueryAsync(byte[] query, CancellationToken ct)
    {
        // RFC 8484 recommends id 0 so that identical queries look identical.
        var q = (byte[])query.Clone();
        q[0] = q[1] = 0;
        using var req = new HttpRequestMessage(HttpMethod.Post, _uri) { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower, Content = new ByteArrayContent(q) };
        req.Content.Headers.ContentType = DnsMessageType;
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        if (res.Content.Headers.ContentType?.MediaType != "application/dns-message" || res.Content.Headers.ContentLength > 65535)
            throw new InvalidDataException("The server did not return a DNS message.");
        var body = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (body.Length is < 12 or > 65535) throw new InvalidDataException("DNS answer has an invalid size.");
        (body[0], body[1]) = (query[0], query[1]);
        return body;
    }

    public void Reset() => Interlocked.Exchange(ref _http, NewClient()).Dispose();
    public void Dispose() => _http.Dispose();
}

/// <summary>DNS over TLS (RFC 7858) with a small pool of reusable connections.</summary>
public sealed class DotResolver(string id, string name, string host, IPAddress[] ips, IEgress egress, int port = 853, RemoteCertificateValidationCallback? validate = null) : IResolver
{
    const int MaxIdle = 4;
    static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(8); // Public resolvers close idle connections quickly.
    readonly Stack<(SslStream Stream, long Since)> _idle = new();

    public string Id => id;
    public string Name => name;
    public ResolverKind Kind => ResolverKind.DnsOverTls;
    public string Endpoint => $"tls://{host}:{port}";

    public async Task<byte[]> QueryAsync(byte[] query, CancellationToken ct)
    {
        while (TryTake(out var pooled))
        {
            try { return await ExchangeAsync(pooled, query, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or EndOfStreamException) { pooled.Dispose(); } // Closed by the server while idle.
            catch { pooled.Dispose(); throw; }
        }
        var tls = new SslStream(await Dial.TcpAsync(ips, port, egress, ct).ConfigureAwait(false), false, validate);
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).ConfigureAwait(false);
            return await ExchangeAsync(tls, query, ct).ConfigureAwait(false);
        }
        catch { tls.Dispose(); throw; }
    }

    async Task<byte[]> ExchangeAsync(SslStream s, byte[] query, CancellationToken ct)
    {
        var answer = await DnsStream.ExchangeAsync(s, query, ct).ConfigureAwait(false);
        lock (_idle) { if (_idle.Count < MaxIdle) { _idle.Push((s, Environment.TickCount64)); return answer; } }
        s.Dispose();
        return answer;
    }

    bool TryTake(out SslStream s)
    {
        lock (_idle)
            while (_idle.TryPop(out var e))
            {
                if (Environment.TickCount64 - e.Since < IdleLimit.TotalMilliseconds) { s = e.Stream; return true; }
                e.Stream.Dispose();
            }
        s = null!;
        return false;
    }

    public void Reset() { lock (_idle) while (_idle.TryPop(out var e)) e.Stream.Dispose(); }
    public void Dispose() => Reset();
}

static class DnsStream
{
    public static async Task<byte[]> ExchangeAsync(Stream s, byte[] query, CancellationToken ct)
    {
        await s.WriteAsync(Frame(query), ct).ConfigureAwait(false);
        await s.FlushAsync(ct).ConfigureAwait(false);
        var answer = await ReadAsync(s, ct).ConfigureAwait(false) ?? throw new EndOfStreamException();
        if (answer.Length < 12 || answer[0] != query[0] || answer[1] != query[1]) throw new InvalidDataException("DNS answer does not match the query.");
        return answer;
    }

    public static byte[] Frame(byte[] m)
    {
        var f = new byte[m.Length + 2];
        BinaryPrimitives.WriteUInt16BigEndian(f, (ushort)m.Length);
        m.CopyTo(f, 2);
        return f;
    }

    public static async Task<byte[]?> ReadAsync(Stream s, CancellationToken ct)
    {
        var h = new byte[2];
        if (await s.ReadAtLeastAsync(h, 2, false, ct).ConfigureAwait(false) < 2) return null;
        var b = new byte[BinaryPrimitives.ReadUInt16BigEndian(h)];
        await s.ReadExactlyAsync(b, ct).ConfigureAwait(false);
        return b;
    }
}

/// <summary>Classic unencrypted DNS, used for the router's local names and as an explicit last resort.</summary>
public sealed class PlainResolver(string id, string name, IPEndPoint[] servers, IEgress egress) : IResolver
{
    public string Id => id;
    public string Name => name;
    public ResolverKind Kind => ResolverKind.Plain;
    public string Endpoint => string.Join(", ", servers.Select(s => s.Port == 53 ? s.Address.ToString() : s.ToString()));

    public async Task<byte[]> QueryAsync(byte[] query, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var server in servers)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (server != servers[^1]) cts.CancelAfter(1500);
                return await OneAsync(server, query, cts.Token).ConfigureAwait(false);
            }
            catch (Exception e) { last = e; ct.ThrowIfCancellationRequested(); }
        }
        throw last ?? new InvalidOperationException("No DNS server is configured.");
    }

    async Task<byte[]> OneAsync(IPEndPoint server, byte[] query, CancellationToken ct)
    {
        // A random id and a fresh source port per query make forged answers hard to land.
        var q = (byte[])query.Clone();
        RandomNumberGenerator.Fill(q.AsSpan(0, 2));
        using var udp = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        // The network's own DNS server is on the LAN and must be reached directly, whatever tunnel is active.
        egress.Bind(udp, IEgress.Direct);
        await udp.ConnectAsync(server, ct).ConfigureAwait(false);
        await udp.SendAsync(q, ct).ConfigureAwait(false);
        var buf = new byte[4096];
        while (true)
        {
            int n = await udp.ReceiveAsync(buf, ct).ConfigureAwait(false);
            if (n < 12 || buf[0] != q[0] || buf[1] != q[1] || (buf[2] & 0x80) == 0) continue;
            var answer = buf[..n];
            if ((answer[2] & 2) != 0)
            {
                using var tcp = new Socket(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                egress.Bind(tcp, IEgress.Direct);
                await tcp.ConnectAsync(server, ct).ConfigureAwait(false);
                using var s = new NetworkStream(tcp);
                answer = await DnsStream.ExchangeAsync(s, q, ct).ConfigureAwait(false);
            }
            (answer[0], answer[1]) = (query[0], query[1]);
            return answer;
        }
    }

    public void Reset() { }
    public void Dispose() { }
}
