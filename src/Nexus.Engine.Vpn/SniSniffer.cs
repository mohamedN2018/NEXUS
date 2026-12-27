using System.Buffers.Binary;
using System.Text;

namespace Nexus.Engine.Vpn;

/// <summary>Reads the site name a client sends in clear text. Encrypted Client Hello hides it, and then the result is not used for security decisions.</summary>
public static class SniSniffer
{
    public static string? FromClientHello(ReadOnlySpan<byte> d)
    {
        try
        {
            if (d.Length < 43 || d[0] != 22 || d[5] != 1) return null;
            int o = 9 + 2 + 32;
            o += 1 + d[o];
            o += 2 + U16(d, o);
            o += 1 + d[o];
            int end = Math.Min(d.Length, o + 2 + U16(d, o));
            o += 2;
            while (o + 4 <= end)
            {
                int type = U16(d, o), len = U16(d, o + 2);
                if (type == 0)
                {
                    if (d[o + 6] != 0) return null;
                    var name = Encoding.ASCII.GetString(d.Slice(o + 9, U16(d, o + 7))).ToLowerInvariant();
                    return Domain.DomainPattern.IsValid(name) ? name : null;
                }
                o += 4 + len;
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException) { }
        return null;
    }

    public static string? FromHttp(ReadOnlySpan<byte> d)
    {
        var text = Encoding.ASCII.GetString(d);
        int i = text.IndexOf("\r\nHost:", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        int e = text.IndexOf("\r\n", i + 7, StringComparison.Ordinal);
        if (e < 0) return null;
        var host = text[(i + 7)..e].Trim().Split(':')[0].ToLowerInvariant();
        return Domain.DomainPattern.IsValid(host) ? host : null;
    }

    static int U16(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadUInt16BigEndian(d.Slice(o, 2));
}
