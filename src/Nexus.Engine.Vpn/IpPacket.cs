using System.Buffers.Binary;
using System.Net;

namespace Nexus.Engine.Vpn;

/// <summary>Bounds-checked IPv4 header access and packet building.</summary>
readonly ref struct IpPacket
{
    readonly Span<byte> _b;
    readonly int _ihl;

    IpPacket(Span<byte> b, int ihl) { _b = b; _ihl = ihl; }

    public static bool TryParse(Span<byte> b, out IpPacket p)
    {
        p = default;
        if (b.Length < 20 || b[0] >> 4 != 4) return false;
        int ihl = (b[0] & 15) * 4, total = BinaryPrimitives.ReadUInt16BigEndian(b[2..]);
        if (ihl < 20 || total < ihl || total > b.Length) return false;
        if ((BinaryPrimitives.ReadUInt16BigEndian(b[6..]) & 0x3FFF) != 0) return false; // Fragments carry no usable port information.
        int min = b[9] switch { 6 => 20, 17 => 8, _ => 0 };
        if (total - ihl < min) return false;
        p = new IpPacket(b[..total], ihl);
        return true;
    }

    public ReadOnlySpan<byte> Bytes => _b;
    public byte Protocol => _b[9];
    public uint Source => BinaryPrimitives.ReadUInt32BigEndian(_b[12..]);
    public uint Destination => BinaryPrimitives.ReadUInt32BigEndian(_b[16..]);
    public ushort SourcePort => BinaryPrimitives.ReadUInt16BigEndian(_b[_ihl..]);
    public ushort DestinationPort => BinaryPrimitives.ReadUInt16BigEndian(_b[(_ihl + 2)..]);
    public byte TcpFlags => _b[_ihl + 13];
    public ReadOnlySpan<byte> UdpPayload => _b[(_ihl + 8)..Math.Min(_b.Length, _ihl + Math.Max(8, (int)BinaryPrimitives.ReadUInt16BigEndian(_b[(_ihl + 4)..])))];

    public uint TcpSeq => BinaryPrimitives.ReadUInt32BigEndian(_b[(_ihl + 4)..]);
    public uint TcpAck => BinaryPrimitives.ReadUInt32BigEndian(_b[(_ihl + 8)..]);
    public ushort TcpWindow => BinaryPrimitives.ReadUInt16BigEndian(_b[(_ihl + 14)..]);
    int TcpHeader => Math.Clamp((_b[_ihl + 12] >> 4) * 4, 20, _b.Length - _ihl);
    public ReadOnlySpan<byte> TcpOptions => _b[(_ihl + 20)..(_ihl + TcpHeader)];
    public ReadOnlySpan<byte> TcpPayload => _b[(_ihl + TcpHeader)..];

    public static byte[] BuildTcp(uint src, ushort sport, uint dst, ushort dport, uint seq, uint ack, byte flags, ushort window, ReadOnlySpan<byte> options, ReadOnlySpan<byte> payload)
    {
        int header = 20 + options.Length;
        var b = new byte[20 + header + payload.Length];
        b[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), (ushort)b.Length);
        b[6] = 0x40; // Do not fragment.
        b[8] = 64;
        b[9] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(12), src);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), dst);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10), Checksum(b.AsSpan(0, 20)));
        var t = b.AsSpan(20);
        BinaryPrimitives.WriteUInt16BigEndian(t, sport);
        BinaryPrimitives.WriteUInt16BigEndian(t[2..], dport);
        BinaryPrimitives.WriteUInt32BigEndian(t[4..], seq);
        BinaryPrimitives.WriteUInt32BigEndian(t[8..], ack);
        t[12] = (byte)(header / 4 << 4);
        t[13] = flags;
        BinaryPrimitives.WriteUInt16BigEndian(t[14..], window);
        options.CopyTo(t[20..]);
        payload.CopyTo(t[header..]);
        BinaryPrimitives.WriteUInt16BigEndian(t[16..], Checksum(t, PseudoHeader(src, dst, 6, t.Length)));
        return b;
    }

    public static ushort Checksum(ReadOnlySpan<byte> b, uint seed = 0)
    {
        uint s = seed;
        for (; b.Length > 1; b = b[2..]) s += BinaryPrimitives.ReadUInt16BigEndian(b);
        if (b.Length == 1) s += (uint)b[0] << 8;
        while (s >> 16 != 0) s = (s & 0xFFFF) + (s >> 16);
        return (ushort)~s;
    }

    static uint PseudoHeader(uint src, uint dst, byte proto, int length) => (src >> 16) + (src & 0xFFFF) + (dst >> 16) + (dst & 0xFFFF) + proto + (uint)length;

    public static byte[] BuildUdp(uint src, ushort sport, uint dst, ushort dport, ReadOnlySpan<byte> payload)
    {
        var b = new byte[28 + payload.Length];
        b[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2), (ushort)b.Length);
        b[8] = 64;
        b[9] = 17;
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(12), src);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), dst);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(10), Checksum(b.AsSpan(0, 20)));
        var u = b.AsSpan(20);
        BinaryPrimitives.WriteUInt16BigEndian(u, sport);
        BinaryPrimitives.WriteUInt16BigEndian(u[2..], dport);
        BinaryPrimitives.WriteUInt16BigEndian(u[4..], (ushort)u.Length);
        payload.CopyTo(u[8..]);
        ushort c = Checksum(u, PseudoHeader(src, dst, 17, u.Length));
        BinaryPrimitives.WriteUInt16BigEndian(u[6..], c == 0 ? (ushort)0xFFFF : c);
        return b;
    }

    /// <summary>True when both checksums are correct. Used by tests.</summary>
    public bool ChecksumsValid()
    {
        var l4 = _b[_ihl..];
        return Checksum(_b[.._ihl]) == 0 && Checksum(l4, PseudoHeader(Source, Destination, Protocol, l4.Length)) == 0;
    }

    public static uint ToUInt(IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
    public static IPAddress ToIp(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return new IPAddress(b); }
}
