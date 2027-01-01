using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Nexus.Domain;

namespace Nexus.Engine.Vpn;

public sealed record PhysicalPath(uint Index, ulong Luid, IPAddress Gateway, string Name);

/// <summary>Addresses, routes and interface settings through the IP Helper API.</summary>
static unsafe partial class NetConfig
{
    static void WriteAddress(byte* p, IPAddress ip, ushort port = 0)
    {
        new Span<byte>(p, 28).Clear();
        var b = ip.GetAddressBytes();
        *(ushort*)p = (ushort)(b.Length == 4 ? 2 : 23);
        *(ushort*)(p + 2) = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(port);
        b.CopyTo(new Span<byte>(p + (b.Length == 4 ? 4 : 8), b.Length));
    }

    public static void WriteSockaddr(Span<byte> target, IPEndPoint ep) { fixed (byte* p = target) WriteAddress(p, ep.Address, (ushort)ep.Port); }

    static IPAddress ReadAddress(byte* p) => *(ushort*)p == 2 ? new IPAddress(new ReadOnlySpan<byte>(p + 4, 4)) : new IPAddress(new ReadOnlySpan<byte>(p + 8, 16));

    static void Check(uint rc, string what, uint ignore = 0) { if (rc != 0 && rc != ignore) throw new Win32Exception((int)rc, $"{what}: {new Win32Exception((int)rc).Message}"); }

    public static void AddAddress(ulong luid, IPAddress ip, int prefix)
    {
        byte* r = stackalloc byte[80];
        InitializeUnicastIpAddressEntry(r);
        WriteAddress(r, ip);
        *(ulong*)(r + 32) = luid;
        r[60] = (byte)prefix;
        *(uint*)(r + 64) = 4; // Preferred: skip duplicate address detection on a point-to-point tunnel.
        Check(CreateUnicastIpAddressEntry(r), $"Add address {ip}", 5010);
    }

    static void FillRoute(byte* r, ulong luid, Cidr dest, IPAddress nextHop, uint metric)
    {
        InitializeIpForwardEntry(r);
        *(ulong*)r = luid;
        WriteAddress(r + 12, dest.Address);
        r[40] = (byte)dest.PrefixLength;
        WriteAddress(r + 44, nextHop);
        *(uint*)(r + 84) = metric;
        *(uint*)(r + 88) = 3; // MIB_IPPROTO_NETMGMT
    }

    public static IPAddress OnLink(Cidr c) => c.Address.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any;

    public static void AddRoute(ulong luid, Cidr dest, IPAddress nextHop, uint metric)
    {
        byte* r = stackalloc byte[104];
        FillRoute(r, luid, dest, nextHop, metric);
        Check(CreateIpForwardEntry2(r), $"Add route {dest}", 5010);
    }

    public static void DeleteRoute(ulong luid, Cidr dest, IPAddress nextHop)
    {
        byte* r = stackalloc byte[104];
        FillRoute(r, luid, dest, nextHop, 0);
        Check(DeleteIpForwardEntry2(r), $"Delete route {dest}", 1168);
    }

    public static void SetInterface(ulong luid, bool v6, uint metric, uint mtu)
    {
        byte* r = stackalloc byte[168];
        InitializeIpInterfaceEntry(r);
        *(ushort*)r = (ushort)(v6 ? 23 : 2);
        *(ulong*)(r + 8) = luid;
        uint rc = 0;
        for (int i = 0; i < 50 && (rc = GetIpInterfaceEntry(r)) == 1168; i++) Thread.Sleep(50); // The IP stack binds to a new adapter shortly after creation.
        Check(rc, "Read interface");
        r[44] = 0; // Use the metric below instead of an automatic one.
        *(uint*)(r + 56) = 0;
        *(uint*)(r + 148) = metric;
        *(uint*)(r + 152) = mtu;
        if (!v6) *(uint*)(r + 144) = 0;
        rc = SetIpInterfaceEntry(r);
        if (rc != 0) throw new Win32Exception((int)rc, $"Configure interface: {new Win32Exception((int)rc).Message} [{Convert.ToHexString(new ReadOnlySpan<byte>(r, 168))}]");
    }

    static uint Metric(uint index)
    {
        byte* r = stackalloc byte[168];
        InitializeIpInterfaceEntry(r);
        *(ushort*)r = 2;
        *(uint*)(r + 16) = index;
        return GetIpInterfaceEntry(r) == 0 ? *(uint*)(r + 148) : uint.MaxValue;
    }

    public static uint IndexOf(ulong luid) { Check(ConvertInterfaceLuidToIndex(luid, out uint i), "Interface index"); return i; }

    /// <summary>Best real network path: up, has an IPv4 gateway, lowest metric, and is not one of our own tunnels.</summary>
    public static PhysicalPath? Physical(IReadOnlyCollection<ulong> exclude) => Best((_, luid) => !exclude.Contains(luid));

    public static PhysicalPath? Best(Func<uint, ulong, bool> allowed)
    {
        PhysicalPath? best = null;
        uint bestMetric = uint.MaxValue;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || !n.Supports(NetworkInterfaceComponent.IPv4)) continue;
            var p = n.GetIPProperties();
            var gw = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (gw is null) continue;
            uint index = (uint)p.GetIPv4Properties().Index;
            if (ConvertInterfaceIndexToLuid(index, out ulong luid) != 0 || !allowed(index, luid)) continue;
            uint m = Metric(index);
            if (best is null || m < bestMetric) (best, bestMetric) = (new PhysicalPath(index, luid, gw, n.Name), m);
        }
        return best;
    }

    /// <summary>The IPv4 address of an interface.</summary>
    public static IPAddress? AddressOf(uint index) => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4)).Select(n => n.GetIPProperties()).FirstOrDefault(p => p.GetIPv4Properties()?.Index == index)?
        .UnicastAddresses.Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

    /// <summary>The interface Windows would use for a destination right now.</summary>
    public static ulong? RouteTo(IPAddress dest)
    {
        byte* d = stackalloc byte[28], src = stackalloc byte[28], row = stackalloc byte[104];
        WriteAddress(d, dest);
        return GetBestRoute2(0, 0, 0, d, 0, row, src) == 0 ? *(ulong*)row : null;
    }

    [LibraryImport("iphlpapi.dll")] private static partial void InitializeUnicastIpAddressEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial uint CreateUnicastIpAddressEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial void InitializeIpForwardEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial uint CreateIpForwardEntry2(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial uint DeleteIpForwardEntry2(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial void InitializeIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial uint SetIpInterfaceEntry(byte* row);
    [LibraryImport("iphlpapi.dll")] private static partial uint ConvertInterfaceLuidToIndex(in ulong luid, out uint index);
    [LibraryImport("iphlpapi.dll")] private static partial uint ConvertInterfaceIndexToLuid(uint index, out ulong luid);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetBestRoute2(nint luid, uint index, nint source, byte* dest, uint sort, byte* row, byte* bestSource);
}
