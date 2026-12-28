using System.Net;

namespace Nexus.Engine.Browser;

public enum SiteCategory { Unclassified, Search, Social, Messaging, Video, Music, News, Shopping, Banking, Email, CloudStorage, Developer, ArtificialIntelligence, Gaming, Education, Government, Reference, Work, Travel, Advertising, Analytics, Infrastructure, Security, System }

/// <summary>Groups host names by site and by kind of site. The kind comes from a short built-in list, never from an online service.</summary>
public static class Sites
{
    static readonly Lazy<Dictionary<string, SiteCategory>> Known = new(() =>
    {
        var d = new Dictionary<string, SiteCategory>(StringComparer.OrdinalIgnoreCase);
        using var r = new StreamReader(typeof(Sites).Assembly.GetManifestResourceStream("categories.txt")!);
        while (r.ReadLine() is { } l)
        {
            if (l.Length == 0 || l[0] == '#') continue;
            int i = l.IndexOf(':');
            var c = Enum.Parse<SiteCategory>(l[..i]);
            foreach (var h in l[(i + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)) d.Add(h, c);
        }
        return d;
    });
    internal static IReadOnlyDictionary<string, SiteCategory> List => Known.Value;

    // Second-level names that registries sell below, such as example.com.eg. Enough to group requests; not a full public suffix list.
    static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase) { "com", "co", "net", "org", "gov", "edu", "ac", "sch", "mil", "or", "ne", "go", "gob", "gouv", "nom", "info", "biz", "web", "eun", "sci", "med", "nhs" };

    /// <summary>"cdn.example.com.eg" becomes "example.com.eg". Addresses stay as they are.</summary>
    public static string Of(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(host.Trim('[', ']'), out _)) return host;
        var p = host.Split('.');
        if (p.Length <= 2) return host;
        int keep = p[^1].Length == 2 && Shared.Contains(p[^2]) ? 3 : 2;
        return string.Join('.', p[^Math.Min(keep, p.Length)..]);
    }

    public static SiteCategory Category(string host)
    {
        // The most specific entry wins: analytics.google.com before google.com.
        for (var h = host.TrimEnd('.'); ;)
        {
            if (Known.Value.TryGetValue(h, out var c)) return c;
            int i = h.IndexOf('.');
            if (i < 0) break;
            h = h[(i + 1)..];
        }
        var p = host.ToLowerInvariant().TrimEnd('.').Split('.');
        string last = p[^1], second = p.Length > 2 && last.Length == 2 ? p[^2] : "";
        if (last is "gov" or "mil" || second is "gov" or "gob" or "gouv" or "mil") return SiteCategory.Government;
        if (last is "edu" || second is "edu" or "ac" or "sch") return SiteCategory.Education;
        return SiteCategory.Unclassified;
    }
}
