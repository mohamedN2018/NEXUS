using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Nexus.Application;

namespace Nexus.Engine.Dns;

public interface ISystemDns
{
    /// <summary>DNS servers Windows is using now, on adapters that are up.</summary>
    IReadOnlyList<IPAddress> CurrentServers();
    /// <summary>The network's own DNS servers, ignoring any change made by NEXUS.</summary>
    IReadOnlyList<IPAddress> NetworkServers();
    IReadOnlyList<string> Suffixes();
    /// <summary>Points every active adapter at the local proxy. Safe to call again when adapters change.</summary>
    int UseLocalProxy(bool ipv6);
    void FlushCache();
}

/// <summary>Per-adapter DNS through the documented SetInterfaceDnsSettings API, journaled before every change.</summary>
public sealed partial class SystemDns(INetworkJournal journal) : ISystemDns, IRollbackHandler
{
    const string V4Key = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\", V6Key = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\";
    const string Loop4 = "127.0.0.1", Loop6 = "::1";
    public string Kind => "dns";

    static IEnumerable<NetworkInterface> ActiveAdapters() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback);

    public IReadOnlyList<IPAddress> CurrentServers() => ActiveAdapters().SelectMany(n => n.GetIPProperties().DnsAddresses).Where(IsReal).Distinct().ToList();

    // fec0::/10 addresses are placeholders Windows reports when no IPv6 DNS server is set.
    static bool IsReal(IPAddress a) => !a.IsIPv6SiteLocal;

    static string Reg(string root, string guid, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(root + guid);
        return k?.GetValue(name) as string ?? "";
    }

    static IEnumerable<IPAddress> ParseList(string s) => s.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(x => IPAddress.TryParse(x, out var ip) ? ip : null).OfType<IPAddress>();

    public IReadOnlyList<IPAddress> NetworkServers()
    {
        var saved = journal.Pending().Where(e => e.Kind == Kind).ToDictionary(e => e.Data["guid"], e => e.Data["v4"], StringComparer.OrdinalIgnoreCase);
        var list = new List<IPAddress>();
        foreach (var n in ActiveAdapters().OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Count))
        {
            var manual = saved.TryGetValue(n.Id, out var v) ? v : Reg(V4Key, n.Id, "NameServer");
            var servers = ParseList(manual).Where(a => !IPAddress.IsLoopback(a)).ToList();
            list.AddRange(servers.Count > 0 ? servers : ParseList(Reg(V4Key, n.Id, "DhcpNameServer")));
        }
        return list.Distinct().ToList();
    }

    public IReadOnlyList<string> Suffixes() => ActiveAdapters().Select(n => n.GetIPProperties().DnsSuffix).Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public int UseLocalProxy(bool ipv6)
    {
        int changed = 0;
        foreach (var n in ActiveAdapters())
        {
            var dns = n.GetIPProperties().DnsAddresses.Where(IsReal).ToList();
            bool has6 = dns.Any(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(a));
            bool has4 = dns.Any(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
            if (!has4 && !has6) continue;
            var guid = n.Id;
            journal.Begin(new JournalEntry($"dns:{guid}", Kind, new()
            {
                ["guid"] = guid, ["name"] = n.Name, ["v4"] = Reg(V4Key, guid, "NameServer"), ["v6"] = Reg(V6Key, guid, "NameServer"), ["v6changed"] = (ipv6 && has6).ToString(),
            }, DateTimeOffset.UtcNow));
            if (has4) Set(Guid.Parse(guid), Loop4, v6: false);
            if (has6) Set(Guid.Parse(guid), ipv6 ? Loop6 : "", v6: true);
            changed++;
        }
        if (changed > 0) FlushCache();
        return changed;
    }

    public void Undo(JournalEntry e)
    {
        var guid = Guid.Parse(e.Data["guid"]);
        // If the user changed DNS by hand in the meantime, their newer choice stays.
        if (Reg(V4Key, e.Data["guid"], "NameServer") == Loop4) Set(guid, e.Data["v4"], v6: false);
        var six = Reg(V6Key, e.Data["guid"], "NameServer");
        // Without a proxy on ::1, the servers were only taken out.
        if (six == Loop6 || (six.Length == 0 && e.Data["v6"].Length > 0)) Set(guid, e.Data["v6"], v6: true);
        FlushCache();
    }

    static unsafe void Set(Guid adapter, string servers, bool v6)
    {
        fixed (char* p = servers)
        {
            var s = new DnsInterfaceSettings { Version = 1, Flags = 0x2UL | (v6 ? 0x1UL : 0), NameServer = (nint)p };
            uint rc = SetInterfaceDnsSettings(adapter, &s);
            if (rc is not (0 or 2)) throw new Win32Exception((int)rc); // 2: the adapter no longer exists, nothing to restore.
        }
    }

    public void FlushCache() => DnsFlushResolverCache();

    [StructLayout(LayoutKind.Sequential)]
    struct DnsInterfaceSettings
    {
        public uint Version;
        public ulong Flags;
        public nint Domain, NameServer, SearchList;
        public uint RegistrationEnabled, RegisterAdapterName, EnableLlmnr, QueryAdapterName;
        public nint ProfileNameServer;
    }

    [LibraryImport("iphlpapi.dll")] private static unsafe partial uint SetInterfaceDnsSettings(Guid adapter, DnsInterfaceSettings* settings);
    [LibraryImport("dnsapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DnsFlushResolverCache();
}
