using System.Net;
using System.Net.Sockets;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Firewall;

public enum FilterLayer { OutboundV4, OutboundV6, InboundV4, InboundV6 }
public enum FilterGroup { Rules, KillSwitch, DnsGuard, Ipv6Block, AppIpv6Block, Quota, VpnOnly }

/// <summary>One WFP filter in a form that can be tested without administrator rights.</summary>
public sealed record FilterSpec
{
    public required string Name { get; init; }
    public required FilterLayer Layer { get; init; }
    public required bool Permit { get; init; }
    /// <summary>0-15; higher is evaluated first inside a sublayer.</summary>
    public required byte Weight { get; init; }
    public string? AppPath { get; init; }
    public Cidr? Remote { get; init; }
    public (ushort From, ushort To)? RemotePort { get; init; }
    public byte? Protocol { get; init; }
    public ulong? InterfaceLuid { get; init; }
    public bool LoopbackOnly { get; init; }
    public Guid? RuleId { get; init; }

    public bool IsV6 => Layer is FilterLayer.OutboundV6 or FilterLayer.InboundV6;
}

/// <summary>
/// Translates user intent to WFP filters. Each group has its own sublayer and a block in any sublayer wins, so an
/// "allow" rule can never open a hole in the kill switch.
/// </summary>
public static class FilterCompiler
{
    const byte Udp = 17, Tcp = 6, IcmpV6 = 58;
    static readonly FilterLayer[] Out = [FilterLayer.OutboundV4, FilterLayer.OutboundV6], In = [FilterLayer.InboundV4, FilterLayer.InboundV6], All = [.. Out, .. In];
    static readonly string[] LanRanges = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "224.0.0.0/4", "255.255.255.255/32", "fc00::/7", "fe80::/10", "ff00::/8"];

    static IEnumerable<FilterSpec> Loopback(IEnumerable<FilterLayer> layers) => layers.Select(l => new FilterSpec { Name = "Loopback", Layer = l, Permit = true, Weight = 15, LoopbackOnly = true });
    static IEnumerable<FilterSpec> BlockAll(IEnumerable<FilterLayer> layers, string name) => layers.Select(l => new FilterSpec { Name = name, Layer = l, Permit = false, Weight = 0 });

    static Cidr C(string s) => Cidr.TryParse(s, out var c) ? c : throw new ArgumentException(s);
    static bool Fits(Cidr c, FilterLayer l) => c.Address.AddressFamily == (l is FilterLayer.OutboundV6 or FilterLayer.InboundV6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);

    public static List<FilterSpec> Rules(IReadOnlyList<FirewallRule> rules, FirewallPolicy policy, IReadOnlyList<string> allowedApps, string serviceExe, DateTimeOffset now)
    {
        var list = new List<FilterSpec>();
        foreach (var r in rules)
        {
            // Domain rules are applied by the DNS proxy.
            if (r.Domain is not null || !r.IsEffective(now)) continue;
            Cidr? cidr = r.RemoteCidr is null ? null : C(r.RemoteCidr);
            foreach (var layer in r.Direction switch { RuleDirection.Outbound => Out, RuleDirection.Inbound => In, _ => All })
            {
                if (cidr is { } c && !Fits(c, layer)) continue;
                list.Add(new FilterSpec
                {
                    Name = r.Name, Layer = layer, Permit = r.Action == RuleAction.Allow, Weight = (byte)(r.Action == RuleAction.Block ? 12 : 10), RuleId = r.Id,
                    AppPath = r.ApplicationPath, Remote = cidr, Protocol = (byte?)r.Protocol,
                    RemotePort = r.PortFrom is { } f ? ((ushort)f, (ushort)(r.PortTo ?? f)) : null,
                });
            }
        }
        if (policy == FirewallPolicy.AllowlistOnly)
        {
            var svchost = Path.Combine(Environment.SystemDirectory, "svchost.exe");
            foreach (var l in Out)
            {
                foreach (var app in allowedApps.Append(serviceExe)) list.Add(new FilterSpec { Name = "Allowlist", Layer = l, Permit = true, Weight = 8, AppPath = app });
                // Name resolution and DHCP belong to Windows itself; without them allowed applications could not connect.
                foreach (ushort port in new ushort[] { 53, 67, 547 }) list.Add(new FilterSpec { Name = "Windows network services", Layer = l, Permit = true, Weight = 8, AppPath = svchost, RemotePort = (port, port) });
            }
            list.AddRange(NeighborDiscovery());
            list.AddRange(BlockAll(Out, "Not on the allowlist"));
        }
        if (list.Count > 0) list.AddRange(Loopback(All));
        return list;
    }

    static IEnumerable<FilterSpec> NeighborDiscovery() =>
        from l in new[] { FilterLayer.OutboundV6, FilterLayer.InboundV6 }
        from r in new[] { "fe80::/10", "ff02::/16" }
        select new FilterSpec { Name = "IPv6 neighbor discovery", Layer = l, Permit = true, Weight = 14, Protocol = IcmpV6, Remote = C(r) };

    public static List<FilterSpec> KillSwitch(KillSwitchPlan plan)
    {
        var list = new List<FilterSpec>(Loopback(All));
        foreach (var l in All)
        {
            foreach (var luid in plan.AllowedInterfaceLuids) list.Add(new FilterSpec { Name = "Tunnel", Layer = l, Permit = true, Weight = 14, InterfaceLuid = luid });
            foreach (var app in plan.AllowedApps) list.Add(new FilterSpec { Name = "NEXUS service", Layer = l, Permit = true, Weight = 14, AppPath = app });
            foreach (var ep in plan.AllowedEndpoints)
            {
                var c = new Cidr(ep.Address, ep.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
                if (Fits(c, l)) list.Add(new FilterSpec { Name = "Tunnel endpoint", Layer = l, Permit = true, Weight = 14, Remote = c, RemotePort = ((ushort)ep.Port, (ushort)ep.Port) });
            }
            if (plan.AllowLan) foreach (var c in LanRanges.Select(C).Where(c => Fits(c, l))) list.Add(new FilterSpec { Name = "Local network", Layer = l, Permit = true, Weight = 13, Remote = c });
            ushort dhcp = l is FilterLayer.OutboundV4 or FilterLayer.InboundV4 ? (ushort)67 : (ushort)547;
            list.Add(new FilterSpec { Name = "DHCP", Layer = l, Permit = true, Weight = 14, Protocol = Udp, RemotePort = (dhcp, dhcp) });
        }
        if (plan.Panel is { } panel)
            list.Add(new FilterSpec { Name = "Control panel", Layer = panel.Endpoint.AddressFamily == AddressFamily.InterNetwork ? FilterLayer.OutboundV4 : FilterLayer.OutboundV6, Permit = true, Weight = 14, AppPath = panel.App, Protocol = Tcp,
                Remote = new Cidr(panel.Endpoint.Address, panel.Endpoint.AddressFamily == AddressFamily.InterNetwork ? 32 : 128), RemotePort = ((ushort)panel.Endpoint.Port, (ushort)panel.Endpoint.Port) });
        list.AddRange(NeighborDiscovery());
        list.AddRange(BlockAll(All, "Kill switch"));
        return list;
    }

    public static List<FilterSpec> DnsGuard(string allowedApp) =>
    [
        .. Loopback(Out),
        .. from l in Out from p in new[] { Udp, Tcp } select new FilterSpec { Name = "NEXUS DNS", Layer = l, Permit = true, Weight = 14, Protocol = p, RemotePort = (53, 53), AppPath = allowedApp },
        .. from l in Out from p in new[] { Udp, Tcp } select new FilterSpec { Name = "Unencrypted DNS", Layer = l, Permit = false, Weight = 5, Protocol = p, RemotePort = (53, 53) },
    ];

    static IEnumerable<FilterSpec> LocalNetwork(IEnumerable<FilterLayer> layers) =>
        from l in layers from c in LanRanges.Select(C) where Fits(c, l) select new FilterSpec { Name = "Local network", Layer = l, Permit = true, Weight = 13, Remote = c };

    /// <summary>The local network stays usable, because its traffic does not count towards an allowance.</summary>
    public static List<FilterSpec> QuotaBlock(IReadOnlyList<string>? apps)
    {
        const string name = "Data allowance used up";
        if (apps is { Count: 0 }) return [];
        var list = new List<FilterSpec>([.. Loopback(All), .. LocalNetwork(All)]);
        if (apps is not null) list.AddRange(from a in apps from l in All select new FilterSpec { Name = name, Layer = l, Permit = false, Weight = 5, AppPath = a });
        else
        {
            list.AddRange(NeighborDiscovery());
            foreach (var l in All) { ushort dhcp = l is FilterLayer.OutboundV4 or FilterLayer.InboundV4 ? (ushort)67 : (ushort)547; list.Add(new FilterSpec { Name = "DHCP", Layer = l, Permit = true, Weight = 14, Protocol = Udp, RemotePort = (dhcp, dhcp) }); }
            list.AddRange(BlockAll(All, name));
        }
        return list;
    }

    public static List<FilterSpec> VpnOnly(IReadOnlyList<VpnOnlyRule> rules) => rules.Count == 0 ? [] :
    [
        .. Loopback(All),
        .. from r in rules from l in All from i in r.InterfaceLuids select new FilterSpec { Name = "Tunnel", Layer = l, Permit = true, Weight = 14, AppPath = r.ApplicationPath, InterfaceLuid = i },
        .. from r in rules from l in All select new FilterSpec { Name = "VPN-only program", Layer = l, Permit = false, Weight = 5, AppPath = r.ApplicationPath },
    ];

    public static List<FilterSpec> Ipv6BlockFor(IReadOnlyList<string>? apps) => apps is null ? Ipv6Block() : apps.Count == 0 ? [] :
    [
        .. Loopback([FilterLayer.OutboundV6]),
        .. LocalNetwork([FilterLayer.OutboundV6]),
        .. apps.Select(a => new FilterSpec { Name = "IPv6 of a speed-limited program", Layer = FilterLayer.OutboundV6, Permit = false, Weight = 5, AppPath = a }),
    ];

    /// <summary>Applications then fall back to IPv4, which goes through the tunnel. Link-local and private IPv6 keep working.</summary>
    public static List<FilterSpec> Ipv6Block() =>
    [
        .. Loopback([FilterLayer.OutboundV6]),
        .. new[] { "fe80::/10", "fc00::/7", "ff00::/8" }.Select(r => new FilterSpec { Name = "Local IPv6", Layer = FilterLayer.OutboundV6, Permit = true, Weight = 14, Remote = C(r) }),
        .. BlockAll([FilterLayer.OutboundV6], "IPv6 outside the tunnel"),
    ];
}
