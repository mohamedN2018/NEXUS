using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexus.Domain;

/// <summary>An IPv4 network in numbers. Broadcast is null where a network has none (/31 and /32).</summary>
public sealed record SubnetFacts(string Network, int Prefix, string Mask, string First, string Last, string? Broadcast, long Devices);

public static class SubnetMath
{
    /// <summary>Reads "192.168.1.20/24", "192.168.1.20 255.255.255.0" or one address alone. Null when it is none of these.</summary>
    public static SubnetFacts? Of(string? text)
    {
        var parts = (text ?? "").Split(['/', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || !Address(parts[0], out uint address)) return null;
        int prefix = 32;
        if (parts.Length == 2)
        {
            if (Address(parts[1], out uint typed)) { prefix = 32 - BitCount(~typed); if (Mask(prefix) != typed) return null; } // A mask with holes is none.
            else if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > 32) return null;
        }
        uint mask = Mask(prefix), first = address & mask, last = first | ~mask;
        bool plain = prefix < 31;
        return new(Text(first), prefix, Text(mask), Text(plain ? first + 1 : first), Text(plain ? last - 1 : last), plain ? Text(last) : null, plain ? (1L << (32 - prefix)) - 2 : 1L << (32 - prefix));
    }

    /// <summary>Four numbers are required: "10.1" would otherwise be read as 10.0.0.1.</summary>
    static bool Address(string text, out uint value)
    {
        value = 0;
        if (text.Count(c => c == '.') != 3 || !IPAddress.TryParse(text, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
        value = BitConverter.ToUInt32([.. ip.GetAddressBytes().Reverse()]);
        return true;
    }
    static uint Mask(int prefix) => prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
    static int BitCount(uint v) => System.Numerics.BitOperations.PopCount(v);
    static string Text(uint v) => new IPAddress([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]).ToString();
}

/// <summary>What a row of pings says. Jitter is the average step from one answer to the next.</summary>
public sealed record PingSummary(int Sent, int Lost, double? Least, double? Average, double? Most, double? Jitter)
{
    public double LostPercent => Sent == 0 ? 0 : Lost * 100.0 / Sent;
    /// <param name="times">Milliseconds in the order in which they were sent. Null: no answer.</param>
    public static PingSummary Of(IReadOnlyCollection<double?> times)
    {
        var got = times.OfType<double>().ToList();
        if (got.Count == 0) return new(times.Count, times.Count, null, null, null, null);
        return new(times.Count, times.Count - got.Count, got.Min(), got.Average(), got.Max(), got.Count < 2 ? null : got.Zip(got.Skip(1), (a, b) => Math.Abs(a - b)).Average());
    }
}

/// <summary>How much a period will have used at its end, if it goes on like this.</summary>
public static class UsageForecast
{
    /// <param name="since">When counting began. A period that was not counted from its start is judged by the counted part.</param>
    /// <returns>Null when too little of the period was counted to say anything, or the period is over.</returns>
    public static long? Total(long used, DateTimeOffset from, DateTimeOffset to, DateTimeOffset? since, DateTimeOffset now)
    {
        if (since is not { } began || now >= to || used <= 0) return null;
        var start = began > from ? began : from;
        var counted = now - start;
        if (counted < (to - from) * 0.15 || counted < TimeSpan.FromDays(1)) return null;
        return (long)Math.Min(used + used * ((to - now) / counted), long.MaxValue / 2);
    }
}

/// <summary>
/// Whether a browser asks an encrypted DNS server of its own, so that lists and DNS rules of NEXUS do not reach it. Only the
/// setting is read. "automatic" is no problem: it uses the DNS of Windows unless that belongs to a provider the browser knows.
/// </summary>
public static partial class BrowserDns
{
    /// <summary>The file "Local State" of Chrome, Edge and Brave.</summary>
    public static bool ChromiumBypasses(string localState)
    {
        try
        {
            using var x = JsonDocument.Parse(localState);
            return x.RootElement.ValueKind == JsonValueKind.Object && x.RootElement.TryGetProperty("dns_over_https", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String && m.GetString() == "secure";
        }
        catch (JsonException) { return false; }
    }

    /// <summary>The file "prefs.js" of Firefox: 2 asks the own server first, 3 asks nobody else.</summary>
    public static bool FirefoxBypasses(string prefs) => FirefoxMode().IsMatch(prefs);
    [GeneratedRegex("""^\s*user_pref\("network\.trr\.mode",\s*[23]\);""", RegexOptions.Multiline | RegexOptions.CultureInvariant)] private static partial Regex FirefoxMode();
}
