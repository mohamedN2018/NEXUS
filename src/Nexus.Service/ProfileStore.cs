using System.Collections.Concurrent;
using System.Text.Json;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Vpn;

namespace Nexus.Service;

/// <summary>Tunnel profiles. Keys and passwords are stored with DPAPI and are never sent to the UI.</summary>
public sealed class ProfileStore(IRepository repo, ISecretProtector protector) : IProfileSource
{
    readonly ConcurrentDictionary<Guid, TunnelProfile> _items = new(repo.LoadAll<TunnelProfile>("profile").ToDictionary(p => p.Id));

    public IReadOnlyList<TunnelProfile> All => _items.Values.OrderBy(p => p.Name).ToList();
    public TunnelProfile? Find(Guid id) => _items.GetValueOrDefault(id);

    public TunnelProfile ImportWireGuard(string name, string text) => SaveWireGuard(Guid.NewGuid(), name, text, managed: false);

    /// <summary>Returns false when nothing has changed.</summary>
    public bool SaveManaged(Guid id, string name, string text)
    {
        if (name.Length > 64) name = name[..64];
        if (Find(id) is { } old && old.Name == name.Trim() && repo.LoadSecret(id.ToString()) is not null && Secret(id) == text) return false;
        SaveWireGuard(id, name, text, managed: true);
        return true;
    }

    TunnelProfile SaveWireGuard(Guid id, string name, string text, bool managed)
    {
        WireGuardConfig c;
        try { c = WireGuardConfig.Parse(text); } catch (FormatException e) { throw new NexusException(e.Message, e); }
        var p = new TunnelProfile
        {
            Id = id, Managed = managed, Name = CheckName(name), Kind = ProfileKind.WireGuard, Host = c.EndpointHost, Port = c.EndpointPort, HasSecret = true, PublicKey = c.PeerPublicKey,
            Addresses = c.Addresses.Select(a => a.ToString()).ToList(), AllowedIps = c.AllowedIps.Select(a => a.ToString()).ToList(), DnsServers = c.Dns.Select(d => d.ToString()).ToList(), Mtu = c.Mtu, KeepAlive = c.KeepAlive,
        };
        repo.SaveSecret(p.Id.ToString(), protector.Protect(text));
        return Save(p);
    }

    public TunnelProfile SaveProxy(SaveProxyRequest r)
    {
        if (r.Kind == ProfileKind.WireGuard) throw new NexusException("WireGuard profiles are added by importing a configuration file.");
        var host = r.Host.Trim();
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || r.Port is < 1 or > 65535) throw new NexusException("Enter a valid proxy host and port.");
        var old = r.Id is { } id ? Find(id) ?? throw new NexusException("The profile no longer exists.") : null;
        if (old?.Kind == ProfileKind.WireGuard) throw new NexusException("This profile is not a proxy.");
        var p = new TunnelProfile
        {
            Id = old?.Id ?? Guid.NewGuid(), Name = CheckName(r.Name), Kind = r.Kind, Host = host, Port = r.Port, UserName = string.IsNullOrWhiteSpace(r.UserName) ? null : r.UserName.Trim(),
            UseTls = r.Kind == ProfileKind.HttpProxy && r.UseTls, HasSecret = !string.IsNullOrEmpty(r.Password) || (r.Password is null && old?.HasSecret == true),
        };
        if (!string.IsNullOrEmpty(r.Password)) repo.SaveSecret(p.Id.ToString(), protector.Protect(r.Password));
        else if (!p.HasSecret) repo.DeleteSecret(p.Id.ToString());
        return Save(p);
    }

    static string CheckName(string n) => string.IsNullOrWhiteSpace(n) || n.Length > 64 ? throw new NexusException("Profile name must be 1-64 characters.") : n.Trim();

    TunnelProfile Save(TunnelProfile p) { _items[p.Id] = p; repo.Upsert("profile", p.Id.ToString(), p); return p; }

    public void SetHealth(Guid id, bool ok, double? ms, DateTimeOffset at) { if (Find(id) is { } p) Save(p with { Healthy = ok, LastLatencyMs = ms, LastChecked = at }); }
    public void Delete(Guid id) { _items.TryRemove(id, out _); repo.Delete("profile", id.ToString()); repo.DeleteSecret(id.ToString()); }

    string Secret(Guid id) => protector.Unprotect(repo.LoadSecret(id.ToString()) ?? throw new NexusException("The saved keys for this profile are missing. Import it again."));
    public WireGuardConfig WireGuard(Guid id) => WireGuardConfig.Parse(Secret(id));
    public ProxyCredentials Credentials(Guid id) { var p = Find(id); return new ProxyCredentials(p?.UserName, p?.HasSecret == true ? Secret(id) : null); }
}
