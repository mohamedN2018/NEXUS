using System.Net;
using System.Net.Sockets;

namespace Nexus.Domain;

public enum RuleAction { Block, Allow }
public enum RuleDirection { Outbound, Inbound, Both }
/// <summary>Ask: like the allowlist, but a program that is not on it leads to a question, and the local network stays open.</summary>
public enum FirewallPolicy { AllowByDefault, AllowlistOnly, Ask }

/// <summary>Neighbouring addresses of one family, both ends included.</summary>
public readonly record struct AddressRange(IPAddress From, IPAddress To);

/// <summary>Days use bit 0 = Sunday, matching <see cref="DayOfWeek"/>. A window whose end is before its start crosses midnight.</summary>
public sealed record RuleSchedule(int DaysMask, TimeOnly From, TimeOnly To)
{
    public bool IsActive(DateTime localNow)
    {
        var t = TimeOnly.FromDateTime(localNow);
        bool Day(DayOfWeek d) => (DaysMask & (1 << (int)d)) != 0;
        if (From == To) return Day(localNow.DayOfWeek);
        if (From < To) return Day(localNow.DayOfWeek) && t >= From && t < To;
        return (Day(localNow.DayOfWeek) && t >= From) || (Day(localNow.AddDays(-1).DayOfWeek) && t < To);
    }
}

public sealed record FirewallRule
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public RuleAction Action { get; init; } = RuleAction.Block;
    public RuleDirection Direction { get; init; } = RuleDirection.Outbound;
    public string? ApplicationPath { get; init; }
    /// <summary>Exact domain or "*.example.com". Enforced by the NEXUS DNS proxy, because WFP cannot match names.</summary>
    public string? Domain { get; init; }
    public string? RemoteCidr { get; init; }
    public int? PortFrom { get; init; }
    public int? PortTo { get; init; }
    public TransportProtocol? Protocol { get; init; }
    public bool Enabled { get; init; } = true;
    public DateTimeOffset? ExpiresAt { get; init; }
    public RuleSchedule? Schedule { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public bool IsEffective(DateTimeOffset now) =>
        Enabled && (ExpiresAt is null || ExpiresAt > now) && (Schedule is null || Schedule.IsActive(now.LocalDateTime));

    /// <summary>Returns null when valid, otherwise a user-readable reason.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 200) return "Rule name must be 1-200 characters.";
        if (Domain is not null)
        {
            if (!DomainPattern.IsValid(Domain)) return "Domain is not valid.";
            if (ApplicationPath is not null || RemoteCidr is not null || PortFrom is not null || Protocol is not null)
                return "Domain rules are enforced at DNS level and cannot be combined with app, IP, port or protocol conditions.";
            return null;
        }
        if (ApplicationPath is null && RemoteCidr is null && PortFrom is null && Protocol is null)
            return "A rule needs at least one condition.";
        if (ApplicationPath is not null && !AppPath.IsLocal(ApplicationPath))
            return "Application path must be a full path.";
        if (RemoteCidr is not null && !Cidr.TryParse(RemoteCidr, out _)) return "IP address or range is not valid.";
        if (PortTo is not null && PortFrom is null) return "Port range needs a start.";
        if (PortFrom is < 0 or > 65535 || PortTo is < 0 or > 65535 || PortTo < PortFrom) return "Port range is not valid.";
        return null;
    }
}

public readonly record struct Cidr(IPAddress Address, int PrefixLength)
{
    public static bool TryParse(string? text, out Cidr cidr)
    {
        cidr = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var ip)) return false;
        // IPAddress.TryParse accepts "1" as 0.0.0.1, which is never what the user meant.
        if (ip.AddressFamily == AddressFamily.InterNetwork && parts[0].Count(c => c == '.') != 3) return false;
        int max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128, len = max;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out len) || len < 0 || len > max)) return false;
        cidr = new Cidr(Mask(ip, len), len);
        return true;
    }

    public bool Contains(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.AddressFamily == Address.AddressFamily && Mask(ip, PrefixLength).Equals(Address);
    }

    static IPAddress Mask(IPAddress ip, int len)
    {
        var b = ip.GetAddressBytes();
        for (int i = 0; i < b.Length; i++)
        {
            int bits = Math.Clamp(len - i * 8, 0, 8);
            b[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPAddress(b);
    }

    public AddressRange Range
    {
        get
        {
            var b = Address.GetAddressBytes();
            for (int i = 0; i < b.Length; i++) b[i] |= (byte)(0xFF >> Math.Clamp(PrefixLength - i * 8, 0, 8));
            return new(Address, new IPAddress(b));
        }
    }

    public override string ToString() => $"{Address}/{PrefixLength}";
}

public static class DomainPattern
{
    public static bool IsValid(string? pattern)
    {
        if (pattern is null) return false;
        var d = pattern.StartsWith("*.", StringComparison.Ordinal) ? pattern[2..] : pattern;
        return d.Length is > 0 and <= 253 && d.Contains('.') &&
               d.Split('.').All(l => l.Length is > 0 and <= 63 && l[0] != '-' && l[^1] != '-' && l.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
    }

    /// <summary>"example.com" matches itself and its subdomains; "*.example.com" matches subdomains only.</summary>
    public static bool Matches(string pattern, string name)
    {
        name = name.TrimEnd('.');
        if (pattern.StartsWith("*.", StringComparison.Ordinal))
            return name.Length > pattern.Length - 1 && name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase);
        return name.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
               (name.Length > pattern.Length && name[^(pattern.Length + 1)] == '.' && name.EndsWith(pattern, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Extracts a lower-case ASCII host from user input such as "https://Example.com/path".</summary>
    public static bool TryNormalizeHost(string? input, out string host)
    {
        host = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048) return false;
        var text = input.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        return IsValid(host);
    }
}
