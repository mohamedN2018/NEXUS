using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Nexus.Engine.Dns;

public enum DnsType : ushort { A = 1, NS = 2, CNAME = 5, SOA = 6, PTR = 12, TXT = 16, AAAA = 28, OPT = 41, HTTPS = 65 }
public enum DnsRcode { NoError = 0, FormErr = 1, ServFail = 2, NxDomain = 3, NotImp = 4, Refused = 5 }

public sealed record DnsQuestion(string Name, ushort Type, ushort Class, int EndOffset)
{
    public string TypeName => Enum.IsDefined((DnsType)Type) ? ((DnsType)Type).ToString() : $"TYPE{Type}";
}

public sealed record DnsRecord(string Name, ushort Type, uint Ttl, int TtlOffset, IPAddress? Address, string? Text);

public sealed class DnsMessage
{
    public required ushort Id { get; init; }
    public required bool IsResponse { get; init; }
    public required bool Truncated { get; init; }
    public required DnsRcode Rcode { get; init; }
    public required DnsQuestion Question { get; init; }
    public required IReadOnlyList<DnsRecord> Answers { get; init; }
    public required IReadOnlyList<DnsRecord> Authority { get; init; }
    /// <summary>All records with a real TTL (OPT excluded), for cache ageing.</summary>
    public required IReadOnlyList<DnsRecord> WithTtl { get; init; }
    public int UdpPayloadSize { get; init; } = 512;

    public IReadOnlyList<IPAddress> Addresses => Answers.Select(a => a.Address).OfType<IPAddress>().ToList();

    /// <summary>Throws <see cref="FormatException"/> for any malformed input; never reads out of bounds.</summary>
    public static DnsMessage Parse(ReadOnlySpan<byte> m)
    {
        try
        {
            if (m.Length < 12) throw new FormatException("DNS message too short.");
            ushort flags = U16(m, 2);
            if (U16(m, 4) != 1) throw new FormatException("Exactly one question is required.");
            int o = 12;
            var qname = ReadName(m, ref o);
            var q = new DnsQuestion(qname, U16(m, o), U16(m, o + 2), o + 4);
            o += 4;
            var answers = new List<DnsRecord>();
            var authority = new List<DnsRecord>();
            var ttl = new List<DnsRecord>();
            int udp = 512;
            int an = U16(m, 6), ns = U16(m, 8), ar = U16(m, 10);
            for (int i = 0; i < an + ns + ar; i++)
            {
                var name = ReadName(m, ref o);
                ushort type = U16(m, o), cls = U16(m, o + 2);
                uint t = BinaryPrimitives.ReadUInt32BigEndian(m.Slice(o + 4, 4));
                int ttlOffset = o + 4, len = U16(m, o + 8);
                o += 10;
                var data = m.Slice(o, len);
                if (type == (ushort)DnsType.OPT) udp = Math.Max((int)cls, 512);
                else
                {
                    IPAddress? ip = type switch
                    {
                        (ushort)DnsType.A when len == 4 => new IPAddress(data),
                        (ushort)DnsType.AAAA when len == 16 => new IPAddress(data),
                        _ => null,
                    };
                    string? text = null;
                    int p = o;
                    if (type is (ushort)DnsType.CNAME or (ushort)DnsType.PTR or (ushort)DnsType.NS) text = ReadName(m, ref p);
                    else if (type == (ushort)DnsType.TXT) text = ReadText(data);
                    else if (type == (ushort)DnsType.SOA && len >= 20) text = BinaryPrimitives.ReadUInt32BigEndian(data[^4..]).ToString();
                    var r = new DnsRecord(name, type, t, ttlOffset, ip, text);
                    ttl.Add(r);
                    if (i < an) answers.Add(r); else if (i < an + ns) authority.Add(r);
                }
                o += len;
            }
            return new DnsMessage
            {
                Id = U16(m, 0), IsResponse = (flags & 0x8000) != 0, Truncated = (flags & 0x0200) != 0, Rcode = (DnsRcode)(flags & 0xF),
                Question = q, Answers = answers, Authority = authority, WithTtl = ttl, UdpPayloadSize = Math.Min(udp, 4096),
            };
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException) { throw new FormatException("Malformed DNS message."); }
    }

    static ushort U16(ReadOnlySpan<byte> m, int o) => BinaryPrimitives.ReadUInt16BigEndian(m.Slice(o, 2));

    static string ReadName(ReadOnlySpan<byte> m, ref int o)
    {
        var sb = new StringBuilder();
        int p = o, jumps = 0;
        bool jumped = false;
        while (true)
        {
            byte len = m[p];
            if ((len & 0xC0) == 0xC0)
            {
                if (++jumps > 32) throw new FormatException("DNS name compression loop.");
                int target = ((len & 0x3F) << 8) | m[p + 1];
                if (!jumped) o = p + 2;
                jumped = true;
                p = target;
                continue;
            }
            if ((len & 0xC0) != 0) throw new FormatException("Unsupported DNS label.");
            p++;
            if (len == 0) { if (!jumped) o = p; break; }
            if (sb.Length > 0) sb.Append('.');
            foreach (var b in m.Slice(p, len)) sb.Append(b is > 0x20 and < 0x7F ? char.ToLowerInvariant((char)b) : '?');
            if (sb.Length > 255) throw new FormatException("DNS name too long.");
            p += len;
        }
        return sb.ToString();
    }

    static string ReadText(ReadOnlySpan<byte> d)
    {
        var sb = new StringBuilder();
        while (d.Length > 0) { int n = d[0]; sb.Append(Encoding.ASCII.GetString(d.Slice(1, n))); d = d[(1 + n)..]; }
        return sb.ToString();
    }

    public static byte[] BuildQuery(string name, DnsType type, ushort id = 0)
    {
        var b = new List<byte>(64) { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 1 };
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var l = Encoding.ASCII.GetBytes(label);
            if (l.Length is 0 or > 63) throw new FormatException("Domain name is not valid.");
            b.Add((byte)l.Length);
            b.AddRange(l);
        }
        b.AddRange([0, (byte)((ushort)type >> 8), (byte)type, 0, 1]);
        b.AddRange([0, 0, (byte)DnsType.OPT, 0x04, 0xD0, 0, 0, 0, 0, 0, 0]); // EDNS0, 1232-byte payload
        return [.. b];
    }

    /// <summary>Empty response that echoes the question.</summary>
    public static byte[] BuildReply(ReadOnlySpan<byte> query, DnsRcode rcode, bool truncated = false)
    {
        int end = 12;
        ushort qd = 0;
        try { end = Parse(query).Question.EndOffset; qd = 1; } catch (FormatException) { }
        var r = new byte[end];
        query[..Math.Min(end, query.Length)].CopyTo(r);
        r[2] = (byte)(0x80 | (r[2] & 0x79) | (truncated ? 2 : 0));
        r[3] = (byte)(0x80 | (int)rcode);
        BinaryPrimitives.WriteUInt16BigEndian(r.AsSpan(4), qd);
        r.AsSpan(6, 6).Clear();
        return r;
    }

    /// <summary>Copies a response for another client: new id, TTLs reduced by age but never below one second.</summary>
    public static byte[] Reissue(byte[] response, IReadOnlyList<int> ttlOffsets, ushort id, uint ageSeconds, uint? fixedTtl = null)
    {
        var r = (byte[])response.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(r, id);
        foreach (var o in ttlOffsets)
        {
            uint t = BinaryPrimitives.ReadUInt32BigEndian(r.AsSpan(o));
            BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(o), fixedTtl ?? (t > ageSeconds ? t - ageSeconds : 1));
        }
        return r;
    }
}
