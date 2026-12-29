using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Nexus.Domain;

namespace Nexus.Engine.Monitoring;

/// <summary>Flow identity without heap allocation; IPv4 addresses are stored IPv4-mapped.</summary>
public readonly record struct FlowKey(TransportProtocol Protocol, int Pid, UInt128 Local, ushort LocalPort, UInt128 Remote, ushort RemotePort)
{
    public static UInt128 V4(ReadOnlySpan<byte> b) => ((UInt128)0xFFFF << 32) | BinaryPrimitives.ReadUInt32BigEndian(b);
    public static UInt128 V6(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt128BigEndian(b);
    public static IPAddress ToAddress(UInt128 v)
    {
        Span<byte> b = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(b, v);
        return (v >> 32) == 0xFFFF ? new IPAddress(b[12..]) : new IPAddress(b);
    }
    public static UInt128 FromAddress(IPAddress ip)
    {
        Span<byte> b = stackalloc byte[16];
        ip.TryWriteBytes(b, out int n);
        return n == 4 ? V4(b) : V6(b);
    }
}

public readonly record struct SocketRow(FlowKey Key, string State);

public readonly record struct InterfaceCounters(uint Index, ulong Luid, string Alias, bool Hardware, bool Up, ulong InOctets, ulong OutOctets);

public static unsafe partial class IpHelper
{
    const int AfInet = 2, AfInet6 = 23, TcpTableOwnerPidAll = 5, UdpTableOwnerPid = 1;

    [LibraryImport("iphlpapi.dll")] private static partial uint GetExtendedTcpTable(byte* table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int cls, uint reserved);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetExtendedUdpTable(byte* table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int cls, uint reserved);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetIfTable2(out byte* table);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetIfEntry2(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial void FreeMibTable(void* table);
    [LibraryImport("iphlpapi.dll")] private static partial uint SendARP(uint dest, uint src, byte* mac, ref uint len);

    static readonly string[] States = ["Unknown", "Closed", "Listening", "SynSent", "SynReceived", "Established", "FinWait1", "FinWait2", "CloseWait", "Closing", "LastAck", "TimeWait", "DeleteTcb"];

    delegate uint TableCall(byte* buffer, ref int size);

    static byte[] Fetch(TableCall call)
    {
        int size = 32 * 1024;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            var buf = new byte[size];
            uint rc;
            fixed (byte* p = buf) rc = call(p, ref size);
            if (rc == 0) return buf;
            if (rc != 122) throw new Win32Exception((int)rc);
            size += 8 * 1024; // The table can grow between the two calls.
        }
        throw new Win32Exception(122);
    }

    public static List<SocketRow> TcpSockets()
    {
        var rows = new List<SocketRow>(256);
        var t4 = Fetch((byte* p, ref int s) => GetExtendedTcpTable(p, ref s, false, AfInet, TcpTableOwnerPidAll, 0));
        int n = BitConverter.ToInt32(t4);
        for (int i = 0; i < n; i++)
        {
            var r = t4.AsSpan(4 + i * 24, 24);
            rows.Add(new(new(TransportProtocol.Tcp, BinaryPrimitives.ReadInt32LittleEndian(r[20..]), FlowKey.V4(r[4..]), Port(r[8..]), FlowKey.V4(r[12..]), Port(r[16..])), State(BinaryPrimitives.ReadInt32LittleEndian(r))));
        }
        var t6 = Fetch((byte* p, ref int s) => GetExtendedTcpTable(p, ref s, false, AfInet6, TcpTableOwnerPidAll, 0));
        n = BitConverter.ToInt32(t6);
        for (int i = 0; i < n; i++)
        {
            var r = t6.AsSpan(4 + i * 56, 56);
            rows.Add(new(new(TransportProtocol.Tcp, BinaryPrimitives.ReadInt32LittleEndian(r[52..]), FlowKey.V6(r), Port(r[20..]), FlowKey.V6(r[24..]), Port(r[44..])), State(BinaryPrimitives.ReadInt32LittleEndian(r[48..]))));
        }
        return rows;
    }

    /// <summary>UDP endpoints. Windows keeps no remote address for UDP; remotes come from ETW instead.</summary>
    public static List<SocketRow> UdpSockets()
    {
        var rows = new List<SocketRow>(128);
        var t4 = Fetch((byte* p, ref int s) => GetExtendedUdpTable(p, ref s, false, AfInet, UdpTableOwnerPid, 0));
        int n = BitConverter.ToInt32(t4);
        for (int i = 0; i < n; i++)
        {
            var r = t4.AsSpan(4 + i * 12, 12);
            rows.Add(new(new(TransportProtocol.Udp, BinaryPrimitives.ReadInt32LittleEndian(r[8..]), FlowKey.V4(r), Port(r[4..]), 0, 0), "Bound"));
        }
        var t6 = Fetch((byte* p, ref int s) => GetExtendedUdpTable(p, ref s, false, AfInet6, UdpTableOwnerPid, 0));
        n = BitConverter.ToInt32(t6);
        for (int i = 0; i < n; i++)
        {
            var r = t6.AsSpan(4 + i * 28, 28);
            rows.Add(new(new(TransportProtocol.Udp, BinaryPrimitives.ReadInt32LittleEndian(r[24..]), FlowKey.V6(r), Port(r[20..]), 0, 0), "Bound"));
        }
        return rows;
    }

    static ushort Port(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);
    static string State(int s) => s > 0 && s < States.Length ? States[s] : States[0];

    const int IfRowSize = 1352;

    static InterfaceCounters ParseIfRow(byte* r) => new(
        *(uint*)(r + 8), *(ulong*)r, new string((char*)(r + 28)),
        (r[1152] & 1) != 0, *(int*)(r + 1156) == 1, *(ulong*)(r + 1208), *(ulong*)(r + 1280));

    public static List<InterfaceCounters> Interfaces()
    {
        uint rc = GetIfTable2(out var table);
        if (rc != 0) throw new Win32Exception((int)rc);
        try
        {
            var list = new List<InterfaceCounters>();
            uint n = *(uint*)table;
            for (uint i = 0; i < n; i++) list.Add(ParseIfRow(table + 8 + i * IfRowSize));
            return list;
        }
        finally { FreeMibTable(table); }
    }

    public static InterfaceCounters? Interface(uint index)
    {
        byte* row = stackalloc byte[IfRowSize];
        new Span<byte>(row, IfRowSize).Clear();
        *(uint*)(row + 8) = index;
        return GetIfEntry2(row) == 0 ? ParseIfRow(row) : null;
    }

    [LibraryImport("iphlpapi.dll")] private static partial uint GetIpNetTable2(ushort family, out byte* table);

    /// <summary>The devices that Windows talked to lately on one adapter, from its own table. Nothing is sent.</summary>
    public static List<(IPAddress Address, string Mac)> Neighbours(int interfaceIndex)
    {
        var list = new List<(IPAddress, string)>();
        if (GetIpNetTable2(AfInet, out var table) != 0) return list;
        try
        {
            const int size = 88; // MIB_IPNET_ROW2
            uint n = *(uint*)table;
            for (uint i = 0; i < n; i++)
            {
                byte* r = table + 8 + i * size;
                // Address 0..28, index 28, LUID 32, MAC 40..72, its length 72, state 76.
                int state = *(int*)(r + 76);
                if (*(uint*)(r + 28) != interfaceIndex || *(uint*)(r + 72) != 6 || state is 0 or 1) continue; // Unreachable or incomplete.
                var mac = new ReadOnlySpan<byte>(r + 40, 6);
                if ((mac[0] & 1) != 0 || mac.IndexOfAnyExcept((byte)0) < 0) continue; // Groups are no devices.
                list.Add((new IPAddress(new ReadOnlySpan<byte>(r + 4, 4)), Convert.ToHexString(mac)));
            }
            return list;
        }
        finally { FreeMibTable(table); }
    }

    /// <summary>Standard ARP request for one address on a directly attached subnet. Null when nobody answers.</summary>
    public static string? Arp(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return null;
        byte* mac = stackalloc byte[8];
        uint len = 6;
        if (SendARP(BitConverter.ToUInt32(ip.GetAddressBytes()), 0, mac, ref len) != 0 || len != 6) return null;
        return Convert.ToHexString(new ReadOnlySpan<byte>(mac, 6));
    }
}
