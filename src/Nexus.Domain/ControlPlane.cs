using System.Net;
using System.Text.RegularExpressions;

namespace Nexus.Domain;

// What a control panel says about this PC. It is written in the words of docs/API_REFERENCE.md.

public enum ManagedStatus { Pending, Active, Suspended, Revoked }

public sealed record ManagedAllowance(long Used, long? Limit, QuotaAction Action, bool UsedUp, DateOnly Start, DateOnly End);

public sealed record ManagedTunnel
{
    public required Guid Gateway { get; init; }
    public required string GatewayName { get; init; }
    public required string Endpoint { get; init; }
    public required string PublicKey { get; init; }
    public required IReadOnlyList<string> Addresses { get; init; }
    public required string Dns { get; init; }
    public int Mtu { get; init; } = 1420;
    public bool Online { get; init; }

    /// <summary>The WireGuard settings for this PC. Everything is checked, because it becomes part of the network setup.</summary>
    public string ToConfig(string privateKey)
    {
        if (GatewayName.Length is 0 or > 200 || !Regex.IsMatch(Endpoint, @"^([A-Za-z0-9.-]{1,253}|\[[0-9A-Fa-f:]+\]):\d{1,5}\z") || !IPAddress.TryParse(Dns, out var dns) || Mtu is < 1280 or > 1500 || Addresses.Count is 0 or > 4)
            throw new FormatException("The panel sent settings that are not valid.");
        // Only addresses of this PC itself, never a whole network.
        var own = Addresses.Select(a => a is not null && Cidr.TryParse(a, out var c) && c.PrefixLength == (c.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128) ? c.ToString() : throw new FormatException("The panel sent settings that are not valid.")).ToList();
        var text = $"[Interface]\nPrivateKey = {privateKey}\nAddress = {string.Join(", ", own)}\nDNS = {dns}\nMTU = {Mtu}\n\n[Peer]\nPublicKey = {PublicKey}\nAllowedIPs = 0.0.0.0/0, ::/0\nEndpoint = {Endpoint}\nPersistentKeepalive = 25\n";
        return PublicKey.Contains('\n', StringComparison.Ordinal) ? throw new FormatException("The panel sent settings that are not valid.") : text;
    }
}

public sealed record ManagedDevice
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required ManagedStatus Status { get; init; }
    public required string Account { get; init; }
    public required string WgPublicKey { get; init; }
    public double? DownMbit { get; init; }
    public double? UpMbit { get; init; }
    public required ManagedAllowance Allowance { get; init; }
    public ManagedTunnel? Tunnel { get; init; }
}

public sealed record ManagedGateway
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string Region { get; init; } = "";
    public required string Endpoint { get; init; }
    public bool Online { get; init; }
    /// <summary>Share of the speed that the gateway may use, 0 to 1.</summary>
    public double? LineUse { get; init; }
    /// <summary>Round trip from this PC, measured here outside of any tunnel.</summary>
    public double? DelayMs { get; init; }
}

// ---- What an administrator sees ----------------------------------------------------------------------------------------

public sealed record PanelDevice
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required string AccountName { get; init; }
    public required ManagedStatus Status { get; init; }
    public string? Gateway { get; init; }
    public string? Address { get; init; }
    public string? Version { get; init; }
    public DateTimeOffset? LastSeen { get; init; }
    public DateTimeOffset? LastHandshake { get; init; }
    public long MonthDown { get; init; }
    public long MonthUp { get; init; }
}

public sealed record PanelAccount(int Id, string Name, int MaxDevices, long Used, long? Limit, bool UsedUp, DateOnly End);
public sealed record PanelGateway(Guid Id, string Name, string Region, string Endpoint, bool Enabled, bool Online, DateTimeOffset? LastSeen);
public sealed record PanelCode(string Code, DateTimeOffset Expires);

public sealed record PanelOverview
{
    /// <summary>"change" or "view".</summary>
    public required string Role { get; init; }
    public required IReadOnlyList<PanelDevice> Devices { get; init; }
    public required IReadOnlyList<PanelAccount> Accounts { get; init; }
    public required IReadOnlyList<PanelGateway> Gateways { get; init; }
}
