using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Monitoring;

namespace Nexus.Service;

/// <summary>
/// Names, kinds and watching of devices. Only the devices that the user chose to watch are asked, with one ordinary ARP
/// question every half minute, and only while this PC is in their network.
/// </summary>
public sealed class LanModule(NexusCore core, IRepository repo, INotifier notifier, ILogger<LanModule> log) : IServiceModule
{
    const string EventKind = "device-event";
    static readonly TimeSpan Every = TimeSpan.FromSeconds(30), Patience = TimeSpan.FromMinutes(5), Gap = TimeSpan.FromMinutes(2);
    readonly Presence _presence = new(Patience);
    DateTimeOffset _next, _last;
    int _working;

    public void Register(IpcMethods m)
    {
        m.Do<EditDeviceRequest>("lan.edit", r => { core.EditDevice(r); if (!r.Watched) lock (_presence) _presence.Forget(r.Key); });
        m.Read("lan.events", () => repo.QueryRecords<DeviceEvent>(EventKind, DateTimeOffset.UtcNow.AddDays(-30), 300));
    }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now < _next || Interlocked.Exchange(ref _working, 1) == 1) return Task.CompletedTask;
        _next = now + Every;
        _ = Task.Run(() =>
        {
            try { Look(now); }
            catch (Exception e) when (e is NetworkInformationException or SocketException or Win32Exception or NexusException) { log.LogWarning("Watched devices could not be asked: {Reason}", e.Message); }
            finally { Volatile.Write(ref _working, 0); }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    void Look(DateTimeOffset now)
    {
        if (now - _last > Gap) lock (_presence) _presence.Clear();
        _last = now;
        var watched = core.Devices.Where(d => d is { Watched: true, IsThisPc: false, MacAddress: not null }).ToList();
        if (watched.Count == 0) return;
        var mine = LanScanner.Subnets().Select(s => Cidr.TryParse(s.Cidr, out var c) ? c : default).Where(c => c.Address is not null).ToList();
        var near = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4))
            .SelectMany(n => n.GetIPProperties().GetIPv4Properties() is { } p ? IpHelper.Neighbours(p.Index) : []).ToLookup(n => n.Mac, n => n.Address, StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(watched, new ParallelOptions { MaxDegreeOfParallelism = 8 }, d =>
        {
            string mac = d.MacAddress!.Replace(":", "", StringComparison.Ordinal);
            // The router can give a device another address, and Windows may know that already.
            var places = near[mac].Prepend(IPAddress.Parse(d.IpAddress)).Distinct().Where(a => mine.Any(c => c.Contains(a))).ToList();
            if (places.Count == 0) return; // This PC is in another network, so nothing can be said.
            var at = places.FirstOrDefault(a => mac.Equals(IpHelper.Arp(a), StringComparison.OrdinalIgnoreCase));
            bool? turned;
            lock (_presence) turned = _presence.Look(d.Key, at is not null, now);
            if (at is not null) core.DeviceIs(d.Key, true, at.ToString(), now);
            if (turned is not { } online) return;
            if (!online) core.DeviceIs(d.Key, false, null, now);
            repo.AddRecord(EventKind, now, new DeviceEvent(now, d.Key, online));
            string name = d.OwnName ?? d.HostName ?? d.Manufacturer ?? d.IpAddress;
            notifier.Publish(NotificationKind.Device, online ? "A watched device is in the network" : "A watched device left the network", name, d.Key);
        });
    }
}
