using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Nexus.Application;

namespace Nexus.Engine.Vpn;

public sealed record ProxyCredentials(string? User, string? Password);

public static class Socks5
{
    /// <summary>Runs the RFC 1928/1929 handshake on an open stream and requests one command.</summary>
    public static async Task<IPEndPoint> RequestAsync(Stream s, byte command, string host, int port, ProxyCredentials cred, CancellationToken ct)
    {
        bool auth = !string.IsNullOrEmpty(cred.User);
        await s.WriteAsync(auth ? new byte[] { 5, 2, 0, 2 } : [5, 1, 0], ct).ConfigureAwait(false);
        var r = new byte[2];
        await s.ReadExactlyAsync(r, ct).ConfigureAwait(false);
        if (r[0] != 5) throw new NexusException("The server is not a SOCKS5 proxy.");
        if (r[1] == 2 && auth)
        {
            byte[] u = Encoding.UTF8.GetBytes(cred.User!), p = Encoding.UTF8.GetBytes(cred.Password ?? "");
            if (u.Length > 255 || p.Length > 255) throw new NexusException("Proxy user name or password is too long.");
            await s.WriteAsync((byte[])[1, (byte)u.Length, .. u, (byte)p.Length, .. p], ct).ConfigureAwait(false);
            await s.ReadExactlyAsync(r, ct).ConfigureAwait(false);
            if (r[1] != 0) throw new NexusException("The proxy rejected the user name or password.");
        }
        else if (r[1] != 0) throw new NexusException("The proxy requires a sign-in method that is not supported or not configured.");

        byte[] addr = IPAddress.TryParse(host, out var ip)
            ? [(byte)(ip.AddressFamily == AddressFamily.InterNetwork ? 1 : 4), .. ip.GetAddressBytes()]
            : [3, (byte)Encoding.ASCII.GetByteCount(host), .. Encoding.ASCII.GetBytes(host)];
        await s.WriteAsync((byte[])[5, command, 0, .. addr, (byte)(port >> 8), (byte)port], ct).ConfigureAwait(false);
        var h = new byte[4];
        await s.ReadExactlyAsync(h, ct).ConfigureAwait(false);
        if (h[1] != 0) throw new NexusException(h[1] switch
        {
            2 => "The proxy does not allow this connection.", 3 => "The proxy cannot reach the network.", 4 => "The proxy cannot reach the host.",
            5 => "The destination refused the connection.", 7 => "The proxy does not support this command.", _ => $"The proxy reported error {h[1]}.",
        });
        int len = h[3] switch { 1 => 4, 4 => 16, 3 => -1, _ => throw new NexusException("The proxy sent an invalid answer.") };
        if (len < 0) { await s.ReadExactlyAsync(r.AsMemory(0, 1), ct).ConfigureAwait(false); len = r[0]; }
        var rest = new byte[len + 2];
        await s.ReadExactlyAsync(rest, ct).ConfigureAwait(false);
        int bound = BinaryPrimitives.ReadUInt16BigEndian(rest.AsSpan(len));
        return new IPEndPoint(h[3] == 3 ? IPAddress.Any : new IPAddress(rest.AsSpan(0, len)), bound);
    }
}

public static class HttpConnect
{
    public static async Task RequestAsync(Stream s, string host, int port, ProxyCredentials cred, CancellationToken ct)
    {
        var target = host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";
        var sb = new StringBuilder($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n");
        if (!string.IsNullOrEmpty(cred.User)) sb.Append("Proxy-Authorization: Basic ").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{cred.User}:{cred.Password}"))).Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(sb.Append("\r\n").ToString()), ct).ConfigureAwait(false);
        // Read byte by byte up to the blank line: anything beyond it already belongs to the tunnelled connection.
        var head = new List<byte>(256);
        var one = new byte[1];
        while (head.Count < 16 * 1024)
        {
            await s.ReadExactlyAsync(one, ct).ConfigureAwait(false);
            head.Add(one[0]);
            if (head.Count >= 4 && head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n' && head[^4] == '\r') break;
        }
        var status = Encoding.ASCII.GetString([.. head]).Split("\r\n")[0].Split(' ');
        if (status.Length < 2 || !status[0].StartsWith("HTTP/", StringComparison.Ordinal)) throw new NexusException("The server is not an HTTP proxy.");
        if (status[1] != "200") throw new NexusException(status[1] == "407" ? "The proxy rejected the user name or password." : $"The proxy refused the connection (HTTP {status[1]}).");
    }

    public static async Task<Stream> WrapTlsAsync(Stream s, string host, CancellationToken ct)
    {
        var tls = new SslStream(s, leaveInnerStreamOpen: false);
        try { await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).ConfigureAwait(false); return tls; }
        catch { tls.Dispose(); throw; }
    }
}
