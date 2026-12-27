using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Monitoring;

public sealed record LanSubnet(string Cidr, string InterfaceName, string LocalAddress, string? Gateway);

/// <summary>
/// Discovers devices on directly attached private subnets with ordinary ARP requests and name lookups.
/// It never intercepts traffic of other devices and never scans ports.
/// </summary>
public sealed class LanScanner(TimeProvider time)
{
    const int MinPrefix = 22; // At most 1022 hosts per scan.

    public static IReadOnlyList<LanSubnet> Subnets() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)
            .SelectMany(n =>
            {
                var p = n.GetIPProperties();
                var gw = p.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))?.Address.ToString();
                return p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address) && n.OperationalStatus == OperationalStatus.Up)
                    .Select(a => (Ok: Cidr.TryParse($"{a.Address}/{a.PrefixLength}", out var c), C: c, a.Address))
                    .Where(x => x.Ok).Select(x => new LanSubnet(x.C.ToString(), n.Name, x.Address.ToString(), gw));
            }).OrderByDescending(s => s.Gateway is not null).ToList();

    public static bool IsPrivate(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168));
    }

    public async Task<IReadOnlyList<LanDevice>> ScanAsync(string? cidr, CancellationToken ct)
    {
        var subnets = Subnets();
        var subnet = (cidr is null ? subnets.FirstOrDefault() : subnets.FirstOrDefault(s => s.Cidr == cidr))
            ?? throw new NexusException("This subnet is not directly attached to this PC, so it cannot be scanned.");
        Cidr.TryParse(subnet.Cidr, out var range);
        if (range.PrefixLength < MinPrefix) throw new NexusException($"The network {subnet.Cidr} is too large to scan (limit: /{MinPrefix}).");
        var found = new ConcurrentBag<LanDevice>();
        // SendARP blocks for up to ~3 s on silent addresses, so it runs on its own bounded set of threads.
        await Parallel.ForEachAsync(Hosts(range), new ParallelOptions { MaxDegreeOfParallelism = 96, CancellationToken = ct }, async (ip, token) =>
        {
            bool self = ip.ToString() == subnet.LocalAddress;
            var mac = await Task.Factory.StartNew(() => IpHelper.Arp(ip), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            if (mac is null && !self) return;
            var now = time.GetUtcNow();
            found.Add(new LanDevice
            {
                IpAddress = ip.ToString(), MacAddress = mac is null ? null : string.Join(':', Enumerable.Range(0, 6).Select(i => mac.Substring(i * 2, 2))),
                HostName = self ? Environment.MachineName : await NameAsync(ip, token), Manufacturer = mac is null ? null : Oui.Lookup(mac),
                RandomizedMac = mac is not null && Oui.IsLocallyAdministered(mac),
                IsOnline = true, IsGateway = ip.ToString() == subnet.Gateway, IsThisPc = self, FirstSeen = now, LastSeen = now,
            });
        });
        return found.OrderBy(d => FlowKey.FromAddress(IPAddress.Parse(d.IpAddress))).ToList();
    }

    public static IEnumerable<IPAddress> Hosts(Cidr c)
    {
        uint start = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(c.Address.GetAddressBytes());
        uint count = 1u << (32 - c.PrefixLength);
        for (uint i = 1; i + 1 < count; i++)
        {
            var b = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b, start + i);
            yield return new IPAddress(b);
        }
    }

    static async Task<string?> NameAsync(IPAddress ip, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1500);
            var e = await Dns.GetHostEntryAsync(ip.ToString(), AddressFamily.InterNetwork, cts.Token);
            if (e.HostName != ip.ToString()) return e.HostName;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { }
        return await NetBiosAsync(ip, ct);
    }

    /// <summary>NetBIOS node status request (RFC 1002), the same query that "nbtstat -A" sends.</summary>
    static async Task<string?> NetBiosAsync(IPAddress ip, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(700);
            byte[] q = [0x4E, 0x58, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20, .. "CKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"u8, 0, 0, 0x21, 0, 1];
            await udp.SendAsync(q, new IPEndPoint(ip, 137), cts.Token);
            return ParseNetBios((await udp.ReceiveAsync(cts.Token)).Buffer);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    public static string? ParseNetBios(byte[] r)
    {
        if (r.Length < 57) return null;
        int count = r[56];
        for (int i = 0; i < count && 57 + (i + 1) * 18 <= r.Length; i++)
        {
            int o = 57 + i * 18;
            if (r[o + 15] == 0 && (r[o + 16] & 0x80) == 0) // Unique workstation name
                return Encoding.ASCII.GetString(r, o, 15).Trim();
        }
        return null;
    }
}

/// <summary>Vendor lookup in the embedded IEEE registry (24, 28 and 36-bit blocks). Loaded on first use.</summary>
public static class Oui
{
    static readonly Lazy<Dictionary<string, string>> Table = new(() =>
    {
        using var s = typeof(Oui).Assembly.GetManifestResourceStream("oui.txt.gz")!;
        using var r = new StreamReader(new GZipStream(s, CompressionMode.Decompress), Encoding.UTF8);
        var d = new Dictionary<string, string>(60_000);
        while (r.ReadLine() is { } line) { int t = line.IndexOf('\t'); d[line[..t]] = string.Intern(line[(t + 1)..]); }
        return d;
    });

    public static bool IsLocallyAdministered(string mac) => (Convert.ToByte(mac[..2], 16) & 2) != 0;

    public static string? Lookup(string mac)
    {
        if (IsLocallyAdministered(mac)) return null;
        foreach (var n in new[] { 9, 7, 6 }) if (Table.Value.TryGetValue(mac[..n], out var v)) return v;
        return null;
    }
}
