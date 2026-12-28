using System.Net;

namespace Nexus.Domain;

public enum ProfileKind { WireGuard, Socks5, HttpProxy }
public enum TunnelState { Off, Starting, Up, Degraded, Down, Stopping }
/// <summary>What the active engine really does, so the UI never calls local interception a VPN.</summary>
public enum TunnelNature { None, LocalInterception, ExternalWireGuard, ExternalProxy }

/// <summary>Profile without secrets. Secrets live encrypted in the service and never travel back to the UI.</summary>
public sealed record TunnelProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required ProfileKind Kind { get; init; }
    public required string Host { get; init; }
    public required int Port { get; init; }
    public string? UserName { get; init; }
    /// <summary>HTTPS proxies only: wrap the proxy connection itself in TLS.</summary>
    public bool UseTls { get; init; }
    public bool HasSecret { get; init; }
    /// <summary>Kept up to date by the control panel of a gateway, so it cannot be deleted by hand.</summary>
    public bool Managed { get; init; }
    public string? PublicKey { get; init; }
    public IReadOnlyList<string> Addresses { get; init; } = [];
    public IReadOnlyList<string> AllowedIps { get; init; } = [];
    public IReadOnlyList<string> DnsServers { get; init; } = [];
    public int? Mtu { get; init; }
    public int? KeepAlive { get; init; }
    public double? LastLatencyMs { get; init; }
    public bool? Healthy { get; init; }
    public DateTimeOffset? LastChecked { get; init; }
}

public enum RouteTarget { Direct, Profile, Block }
public enum RouteMatch { Application, Domain }

public sealed record RoutingRule
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required RouteMatch Match { get; init; }
    public required string Pattern { get; init; }
    public required RouteTarget Target { get; init; }
    public Guid? ProfileId { get; init; }

    public string? Validate() => Match switch
    {
        RouteMatch.Application when !Path.IsPathFullyQualified(Pattern) => "Application path must be a full path.",
        RouteMatch.Domain when !DomainPattern.IsValid(Pattern) => "Domain is not valid.",
        _ when Target == RouteTarget.Profile && ProfileId is null => "Choose a tunnel or proxy profile.",
        _ => null,
    };
}

public readonly record struct RouteDecision(RouteTarget Target, Guid? ProfileId, string Reason);

public static class RoutePolicy
{
    /// <summary>Application rules win over domain rules, the most specific domain wins, then the default applies.</summary>
    public static RouteDecision Decide(IReadOnlyList<RoutingRule> rules, Guid? defaultProfile, string? exePath, string? domain)
    {
        if (exePath is not null)
            foreach (var r in rules)
                if (r.Match == RouteMatch.Application && r.Pattern.Equals(exePath, StringComparison.OrdinalIgnoreCase))
                    return new(r.Target, r.ProfileId, "application rule");
        if (domain is not null)
        {
            RoutingRule? best = null;
            foreach (var r in rules)
                if (r.Match == RouteMatch.Domain && DomainPattern.Matches(r.Pattern, domain) && (best is null || r.Pattern.Length > best.Pattern.Length))
                    best = r;
            if (best is not null) return new(best.Target, best.ProfileId, "domain rule");
        }
        return defaultProfile is { } p ? new(RouteTarget.Profile, p, "default") : new(RouteTarget.Direct, null, "default");
    }
}

public sealed record TunnelStatus
{
    public TunnelState State { get; init; }
    public TunnelNature Nature { get; init; }
    public Guid? ProfileId { get; init; }
    public string? ProfileName { get; init; }
    public DateTimeOffset? Since { get; init; }
    public DateTimeOffset? LastHandshake { get; init; }
    public long BytesSent { get; init; }
    public long BytesReceived { get; init; }
    public bool KillSwitchArmed { get; init; }
    public string? Error { get; init; }
    public int ActiveFlows { get; init; }
}

/// <summary>Parsed wg-quick style configuration, including secrets. Only the service holds this type.</summary>
public sealed record WireGuardConfig
{
    public required string PrivateKey { get; init; }
    public required IReadOnlyList<Cidr> Addresses { get; init; }
    public IReadOnlyList<IPAddress> Dns { get; init; } = [];
    public int? Mtu { get; init; }
    public int? ListenPort { get; init; }
    public required string PeerPublicKey { get; init; }
    public string? PresharedKey { get; init; }
    public required string EndpointHost { get; init; }
    public required int EndpointPort { get; init; }
    public required IReadOnlyList<Cidr> AllowedIps { get; init; }
    public int? KeepAlive { get; init; }

    public static WireGuardConfig Parse(string text)
    {
        if (text.Length > 64 * 1024) throw new FormatException("Configuration is too large.");
        var iface = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var peer = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<string>>? cur = null;
        int peers = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            if (line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase)) { cur = iface; continue; }
            if (line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase)) { cur = peer; if (++peers > 1) throw new FormatException("Only one [Peer] is supported."); continue; }
            int eq = line.IndexOf('=');
            if (cur is null || eq < 1) throw new FormatException($"Unexpected line: {line.Split('=')[0].Trim()}");
            var key = line[..eq].Trim();
            // Script hooks would run arbitrary commands as SYSTEM.
            if (key is "PreUp" or "PostUp" or "PreDown" or "PostDown") throw new FormatException($"{key} commands are not supported for security reasons. Remove the line and import again.");
            if (!cur.TryGetValue(key, out var list)) cur[key] = list = [];
            list.AddRange(line[(eq + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
        string One(Dictionary<string, List<string>> d, string k) => d.TryGetValue(k, out var v) && v.Count == 1 ? v[0] : throw new FormatException($"{k} is missing or repeated.");
        string? Opt(Dictionary<string, List<string>> d, string k) => d.TryGetValue(k, out var v) ? v[0] : null;
        int? Num(Dictionary<string, List<string>> d, string k, int min, int max) => Opt(d, k) is not { } s || s == "off" ? null
            : int.TryParse(s, out var n) && n >= min && n <= max ? n : throw new FormatException($"{k} is not valid.");
        string Key(string s, string name) { try { if (Convert.FromBase64String(s).Length == 32) return s; } catch (FormatException) { } throw new FormatException($"{name} is not a valid WireGuard key."); }
        List<Cidr> Cidrs(Dictionary<string, List<string>> d, string k, bool keepHost)
        {
            if (!d.TryGetValue(k, out var v) || v.Count == 0) throw new FormatException($"{k} is missing.");
            return v.Select(s => Cidr.TryParse(s, out var c) ? keepHost ? new Cidr(IPAddress.Parse(s.Split('/')[0]), c.PrefixLength) : c : throw new FormatException($"{k} contains an invalid address.")).ToList();
        }
        var ep = One(peer, "Endpoint");
        int colon = ep.LastIndexOf(':');
        if (colon < 1 || !int.TryParse(ep[(colon + 1)..], out var port) || port is < 1 or > 65535) throw new FormatException("Endpoint must be host:port.");
        var host = ep[..colon].Trim('[', ']');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new FormatException("Endpoint host is not valid.");
        return new WireGuardConfig
        {
            PrivateKey = Key(One(iface, "PrivateKey"), "PrivateKey"),
            Addresses = Cidrs(iface, "Address", keepHost: true),
            Dns = iface.TryGetValue("DNS", out var dns) ? dns.Where(s => IPAddress.TryParse(s, out _)).Select(IPAddress.Parse).ToList() : [],
            Mtu = Num(iface, "MTU", 576, 9000),
            ListenPort = Num(iface, "ListenPort", 0, 65535),
            PeerPublicKey = Key(One(peer, "PublicKey"), "PublicKey"),
            PresharedKey = Opt(peer, "PresharedKey") is { } psk ? Key(psk, "PresharedKey") : null,
            EndpointHost = host,
            EndpointPort = port,
            AllowedIps = Cidrs(peer, "AllowedIPs", keepHost: false),
            KeepAlive = Num(peer, "PersistentKeepalive", 0, 65535),
        };
    }
}
