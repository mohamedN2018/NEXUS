using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Security;

namespace Nexus.Service;

/// <summary>
/// Notices changes around this PC: a new device, another router behind the same address, another DNS server, a newly opened
/// port. It reads tables of Windows only. It sends nothing and it changes nothing.
/// </summary>
public sealed class WatchModule(NexusCore core, SecurityModule security, IRepository repo, INotifier notifier, ILogger<WatchModule> log) : IServiceModule
{
    const string NetworkKindName = "network", PortKind = "open-port";
    static readonly TimeSpan Every = TimeSpan.FromSeconds(30), Learning = TimeSpan.FromHours(1);

    public sealed record KnownNetwork(string Router, DateTimeOffset FirstSeen);
    public sealed record KnownPort(int Port, string Path);

    readonly Dictionary<string, NetworkFacts> _before = [];
    readonly Dictionary<string, KnownNetwork> _networks = [];
    readonly Dictionary<string, string> _suspect = [];
    HashSet<string>? _ports;
    bool _portsLearned;
    volatile bool _interrupted;
    volatile bool _public;
    DateTimeOffset _next;
    int _working;

    public void Register(IpcMethods m) { }

    public Task StartAsync(CancellationToken ct)
    {
        foreach (var n in repo.LoadAll<KnownNetwork>(NetworkKindName)) _networks[n.Router] = n;
        var ports = repo.LoadAll<KnownPort>(PortKind);
        _ports = [.. ports.Select(Key)];
        _portsLearned = ports.Count > 0;
        NetworkChange.NetworkAddressChanged += (_, _) => _interrupted = true;
        security.Scanned += OnScanned;
        return Task.CompletedTask;
    }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now < _next || Interlocked.Exchange(ref _working, 1) == 1) return Task.CompletedTask;
        _next = now + Every;
        _ = Task.Run(() => { try { Look(now); } catch (Exception e) when (e is NetworkInformationException or SocketException or System.ComponentModel.Win32Exception or NexusException) { log.LogWarning("The local network could not be read: {Reason}", e.Message); } finally { Volatile.Write(ref _working, 0); } }, CancellationToken.None);
        return Task.CompletedTask;
    }

    void Look(DateTimeOffset now)
    {
        if (_interrupted) { _interrupted = false; _before.Clear(); _suspect.Clear(); } // Another network, or the same one again: nothing to compare with.
        foreach (var facts in Read()) Judge(facts, now);
    }

    static IEnumerable<NetworkFacts> Read()
    {
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)) continue;
            var p = n.GetIPProperties();
            if (p.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && LanScanner.IsPrivate(g.Address))?.Address is not { } router) continue;
            if (p.GetIPv4Properties() is not { } v4) continue;
            var near = IpHelper.Neighbours(v4.Index).Where(x => LanScanner.IsPrivate(x.Address)).Select(x => new Neighbour(x.Address.ToString(), string.Join(':', Enumerable.Range(0, 6).Select(i => x.Mac.Substring(i * 2, 2))))).ToList();
            if (near.FirstOrDefault(x => x.Address == router.ToString()) is not { } gate) continue; // Windows has not talked to it lately.
            yield return new NetworkFacts(n.Id, gate.Address, gate.Mac, WindowsReader.FixedDns(n.Id), near);
        }
    }

    internal void Judge(NetworkFacts facts, DateTimeOffset now)
    {
        _before.TryGetValue(facts.Adapter, out var before);
        if (NetworkWatch.RouterChanged(before, facts))
        {
            // Seen twice before it is told: some networks answer with two devices for a moment.
            if (_suspect.GetValueOrDefault(facts.Adapter) != facts.GatewayMac) { _suspect[facts.Adapter] = facts.GatewayMac; return; }
            security.Raise(AlertKind.RouterChanged, facts.Gateway, $"{before!.GatewayMac} → {facts.GatewayMac}", TimeSpan.FromHours(1));
        }
        _suspect.Remove(facts.Adapter);
        // While NEXUS answers for Windows, or did a moment ago, the entry is its own.
        bool own = core.DnsEngine.Status.SystemUsesProxy || facts.FixedDns.Concat(before?.FixedDns ?? []).Any(d => d.StartsWith("127.", StringComparison.Ordinal) || d == "::1");
        if (!own && NetworkWatch.DnsChanged(before, facts)) security.Raise(AlertKind.DnsChanged, string.Join(", ", facts.FixedDns), before!.FixedDns.Count > 0 ? string.Join(", ", before.FixedDns) : "", TimeSpan.FromMinutes(5));
        _before[facts.Adapter] = facts;

        if (_public) return; // Strangers come and go there.
        bool learning = !_networks.TryGetValue(facts.GatewayMac, out var net);
        if (net is null) { _networks[facts.GatewayMac] = net = new(facts.GatewayMac, now); repo.Upsert(NetworkKindName, facts.GatewayMac, net); }
        learning |= now - net.FirstSeen < Learning;
        var fresh = core.See([.. facts.Neighbours.DistinctBy(n => n.Mac).Select(n =>
        {
            var hex = n.Mac.Replace(":", "", StringComparison.Ordinal);
            return new LanDevice { IpAddress = n.Address, MacAddress = n.Mac, Manufacturer = Oui.Lookup(hex), RandomizedMac = Oui.IsLocallyAdministered(hex), IsOnline = true, IsGateway = n.Address == facts.Gateway, FirstSeen = now, LastSeen = now };
        })]);
        if (learning) return;
        foreach (var d in fresh)
        {
            security.Raise(AlertKind.NewDevice, d.MacAddress!, $"{d.IpAddress} · {d.Manufacturer ?? "?"}", TimeSpan.FromDays(1));
            if (core.Settings.NotifyNewDevices) notifier.Publish(NotificationKind.SecurityAlert, "A new device is in your network", d.Manufacturer is { } m ? $"{d.IpAddress} · {m}" : d.IpAddress, d.MacAddress);
        }
    }

    static string Key(KnownPort p) => $"{p.Port}|{p.Path.ToLowerInvariant()}";

    /// <summary>Ports from 49152 on are given out by Windows at random, so a new one there says nothing.</summary>
    internal void OnScanned(SystemState state, IReadOnlyList<Listener> listeners)
    {
        _public = state.Networks.Any(n => n.Kind == NetworkKind.Public);
        if (_ports is null) return;
        foreach (var l in listeners)
        {
            if (l.Path is not { } path || l.Port >= 49152 && !l.Sensitive) continue;
            var p = new KnownPort(l.Port, path);
            if (!_ports.Add(Key(p))) continue;
            repo.Upsert(PortKind, Key(p), p);
            if (_portsLearned && _public && !SignatureCheck.IsWindows(path)) security.Raise(AlertKind.NewPort, path, l.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromDays(1));
        }
        _portsLearned = true;
    }
}
