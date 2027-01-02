namespace Nexus.Domain;

/// <summary>
/// Turns single answers of a device into "came" and "left". Phones sleep and miss questions, so a device is gone only after
/// it was silent for a while. The first look only notes how things are.
/// </summary>
public sealed class Presence(TimeSpan patience)
{
    readonly Dictionary<string, (bool Online, DateTimeOffset Heard)> _all = new(StringComparer.Ordinal);

    /// <returns>The new state when it changed, otherwise null.</returns>
    public bool? Look(string key, bool answered, DateTimeOffset now)
    {
        if (!_all.TryGetValue(key, out var was)) { _all[key] = (answered, now); return null; }
        if (answered) { _all[key] = (true, now); return was.Online ? null : true; }
        if (!was.Online || now - was.Heard < patience) return null;
        _all[key] = (false, was.Heard);
        return false;
    }

    public void Forget(string key) => _all.Remove(key);
    /// <summary>This PC slept or changed its network. What happened meanwhile is not known.</summary>
    public void Clear() => _all.Clear();
}

/// <summary>The packet that wakes a sleeping device: six bytes FF, then its MAC address sixteen times.</summary>
public static class WakePacket
{
    public static byte[]? For(string? mac)
    {
        var hex = mac?.Replace(":", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (hex is not { Length: 12 } || !hex.All(char.IsAsciiHexDigit)) return null;
        var m = Convert.FromHexString(hex);
        return [.. Enumerable.Repeat((byte)0xFF, 6), .. Enumerable.Range(0, 16).SelectMany(_ => m)];
    }
}
