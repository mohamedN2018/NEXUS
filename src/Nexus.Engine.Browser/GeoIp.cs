using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Nexus.Engine.Browser;

/// <summary>Where a server probably is and who runs its network. Both are null when the data does not say.</summary>
public sealed record GeoInfo(string? Country, string? Owner, bool Local = false);

/// <summary>
/// Country and network owner of an address from data that ships with NEXUS, so no address is ever sent to a lookup
/// service. The country is an estimate: large networks answer from the nearest of many places under one address.
/// </summary>
public sealed class GeoIp
{
    static readonly Lazy<GeoIp> Shared = new(Load);
    /// <summary>A copy of its own, for somebody who needs the data once and not all the time.</summary>
    public static GeoIp Load()
    {
        using var s = typeof(GeoIp).Assembly.GetManifestResourceStream("geo.nxg")!;
        return new GeoIp(s);
    }
    public static GeoIp Default => Shared.Value;

    readonly string[] _countries, _owners;
    readonly Table _c4, _c6, _o4, _o6;
    /// <summary>Month of the data, for example 2026-12.</summary>
    public string Month { get; }

    sealed record Table(ulong[] Starts, int[] Values)
    {
        public int Find(ulong key) { int i = Array.BinarySearch(Starts, key); if (i < 0) i = ~i - 1; return i < 0 ? 0 : Values[i]; }
    }

    GeoIp(Stream packed)
    {
        using var b = new BrotliStream(packed, CompressionMode.Decompress);
        using var m = new MemoryStream(9_000_000);
        b.CopyTo(m);
        ReadOnlySpan<byte> d = m.GetBuffer().AsSpan(0, (int)m.Length);
        if (!d.StartsWith("NXG1"u8)) throw new InvalidDataException("The country data is damaged.");
        Month = Encoding.ASCII.GetString(d.Slice(4, 7));
        int p = 11;
        _countries = Names(d, ref p); _owners = Names(d, ref p);
        _c4 = Read(d, ref p); _c6 = Read(d, ref p); _o4 = Read(d, ref p); _o6 = Read(d, ref p);
    }

    static string[] Names(ReadOnlySpan<byte> d, ref int p) { int n = (int)Var(d, ref p); var s = Encoding.UTF8.GetString(d.Slice(p, n)); p += n; return s.Split('\n'); }
    static ulong Var(ReadOnlySpan<byte> d, ref int p) { ulong v = 0; for (int shift = 0; ; shift += 7) { byte x = d[p++]; v |= (ulong)(x & 127) << shift; if (x < 128) return v; } }
    static Table Read(ReadOnlySpan<byte> d, ref int p)
    {
        int n = (int)Var(d, ref p);
        var t = new Table(new ulong[n], new int[n]);
        ulong last = 0;
        for (int i = 0; i < n; i++) t.Starts[i] = last += Var(d, ref p);
        for (int i = 0; i < n; i++) t.Values[i] = (int)Var(d, ref p);
        return t;
    }

    public GeoInfo? Find(string? address) => IPAddress.TryParse(address?.Trim('[', ']'), out var ip) ? Find(ip) : null;

    public GeoInfo Find(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IsLocal(ip)) return new(null, null, true);
        Span<byte> b = stackalloc byte[16];
        ip.TryWriteBytes(b, out _);
        bool six = ip.AddressFamily == AddressFamily.InterNetworkV6;
        ulong key = six ? BinaryPrimitives.ReadUInt64BigEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
        int c = (six ? _c6 : _c4).Find(key), o = (six ? _o6 : _o4).Find(key);
        return new(c == 0 ? null : _countries[c - 1], o == 0 ? null : _owners[o - 1]);
    }

    /// <summary>All countries with their codes, for a list to choose from.</summary>
    public static IEnumerable<string> Codes => CountryNames.Value.Keys;

    /// <summary>All addresses that probably belong to one of the countries. Neighbouring ranges are joined.</summary>
    public List<Nexus.Domain.AddressRange> Ranges(IReadOnlyCollection<string> codes)
    {
        var wanted = codes.Select(c => Array.IndexOf(_countries, c) + 1).Where(i => i > 0).ToHashSet();
        var list = new List<Nexus.Domain.AddressRange>();
        foreach (var (t, six) in new[] { (_c4, false), (_c6, true) })
            for (int i = 0; i < t.Starts.Length; i++)
            {
                if (!wanted.Contains(t.Values[i])) continue;
                int end = i;
                while (end + 1 < t.Starts.Length && wanted.Contains(t.Values[end + 1])) end++;
                ulong from = t.Starts[i], to = end + 1 < t.Starts.Length ? t.Starts[end + 1] - 1 : six ? ulong.MaxValue : uint.MaxValue;
                list.Add(new(Address(from, six, false), Address(to, six, true)));
                i = end;
            }
        return list;
    }

    static IPAddress Address(ulong key, bool six, bool last)
    {
        Span<byte> b = stackalloc byte[six ? 16 : 4];
        if (!six) { BinaryPrimitives.WriteUInt32BigEndian(b, (uint)key); return new(b); }
        b.Fill(last ? (byte)255 : (byte)0);
        BinaryPrimitives.WriteUInt64BigEndian(b, key);
        return new(b);
    }

    static readonly Lazy<Dictionary<string, (string English, string Arabic)>> CountryNames = new(() =>
    {
        using var r = new StreamReader(typeof(GeoIp).Assembly.GetManifestResourceStream("countries.txt")!);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split('|')).ToDictionary(p => p[0], p => (p[1], p[2]));
    });
    /// <summary>Country name in the language of the window.</summary>
    public static string Name(string code, bool arabic) => CountryNames.Value.TryGetValue(code, out var n) ? arabic ? n.Arabic : n.English : code;

    public static bool IsLocal(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast || ip.Equals(IPAddress.IPv6Any)) return true;
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] is 0 or 10 or >= 224 || b is [172, >= 16 and < 32, ..] or [192, 168, ..] or [169, 254, ..] or [100, >= 64 and < 128, ..];
    }
}
