using System.Text;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Security;

public sealed record BlocklistSource(string Id, string Name, string Url, string Homepage, bool Threats, int MinEntries = 1000);

/// <summary>Domains of one public list as sorted 64-bit hashes: 100,000 names need less than one megabyte.</summary>
public sealed class Blocklist
{
    /// <summary>The lists are not part of NEXUS. They are downloaded from their authors after the user turned them on.</summary>
    public static readonly IReadOnlyList<BlocklistSource> Sources =
    [
        new(PrivacyLevels.Threats, "Phishing and malware sites", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/tif.mini-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", true),
        new(PrivacyLevels.MoreThreats, "Phishing and malware sites, long list", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/tif.medium-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", true),
        new(PrivacyLevels.Ads, "Ads and tracking", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/light-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", false),
        new(PrivacyLevels.MoreAds, "Ads and tracking, long list", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/pro-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", false),
        new(PrivacyLevels.AllAds, "Ads and tracking, the most complete list", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/ultimate-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", false),
        new(PrivacyLevels.Popups, "Popup windows with ads", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/popupads-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", false),
        new(PrivacyLevels.Windows, "Usage data of Windows and Office", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/native.winoffice-onlydomains.txt", "https://github.com/hagezi/dns-blocklists", false, 100),
    ];
    public const int MaxEntries = 1_500_000;
    public const long MaxBytes = 60_000_000;

    /// <summary>A mistake in a list must not cut the PC off from its updates or from most of the web.</summary>
    static readonly HashSet<string> Essential = new(["microsoft.com", "windows.com", "windowsupdate.com", "live.com", "office.com", "google.com", "googleapis.com", "gstatic.com", "github.com", "githubusercontent.com", "cloudflare.com", "cloudflare-dns.com", "quad9.net", "dns.google", "apple.com", "icloud.com", "amazonaws.com", "cloudfront.net", "akamaized.net", "digicert.com", "letsencrypt.org"], StringComparer.OrdinalIgnoreCase);

    readonly ulong[] _hashes;
    Blocklist(ulong[] h) => _hashes = h;
    public int Count => _hashes.Length;

    static ulong Hash(ReadOnlySpan<char> s)
    {
        ulong h = 14695981039346656037;
        foreach (char c in s) { h ^= char.ToLowerInvariant(c); h *= 1099511628211; }
        return h;
    }

    /// <summary>Accepts plain domains, hosts files and simple "||domain^" lines. Other lines are ignored.</summary>
    public static Blocklist Parse(TextReader reader)
    {
        var set = new HashSet<ulong>();
        while (reader.ReadLine() is { } line && set.Count < MaxEntries)
        {
            var s = line.AsSpan().Trim();
            if (s.Length == 0 || s[0] is '#' or '!' or '[') continue;
            int comment = s.IndexOf('#');
            if (comment > 0) s = s[..comment].Trim();
            if (s.StartsWith("0.0.0.0 ") || s.StartsWith("127.0.0.1 ")) s = s[(s.IndexOf(' ') + 1)..].Trim();
            else if (s.StartsWith("||")) { if (s[^1] != '^') continue; s = s[2..^1]; }
            if (s.StartsWith("*.")) s = s[2..];
            if (s.Length > 253 || s.IndexOf('.') <= 0 || s.IndexOfAny(" /*:$,") >= 0) continue;
            var name = s.ToString();
            if (!DomainPattern.IsValid(name) || Essential.Contains(name) || System.Net.IPAddress.TryParse(name, out _)) continue;
            set.Add(Hash(name));
        }
        var sorted = set.ToArray();
        Array.Sort(sorted);
        return new Blocklist(sorted);
    }

    /// <summary>True for a listed domain and everything below it.</summary>
    public bool Contains(string host) => Entry(host) is not null;

    /// <summary>The listed domain that covers this host.</summary>
    public string? Entry(string host)
    {
        var s = host.AsSpan().TrimEnd('.');
        while (true)
        {
            int dot = s.IndexOf('.');
            if (dot < 0) return null;
            if (Array.BinarySearch(_hashes, Hash(s)) >= 0) return s.ToString();
            s = s[(dot + 1)..];
        }
    }

    /// <summary>Downloads a list into a file. The old file stays when the new one is broken or incomplete.</summary>
    public static async Task<Blocklist> DownloadAsync(HttpClient http, BlocklistSource source, string file, CancellationToken ct)
    {
        var temp = file + ".new";
        try
        {
            using (var r = await http.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                r.EnsureSuccessStatusCode();
                using var body = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var to = File.Create(temp);
                var buf = new byte[64 * 1024];
                long total = 0;
                int n;
                while ((n = await body.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    if ((total += n) > MaxBytes) throw new NexusException("The list is too large.");
                    await to.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                }
                if (r.Content.Headers.ContentLength is { } expected && expected != total) throw new NexusException("The list arrived incomplete.");
            }
            var list = Load(temp);
            if (list.Count < source.MinEntries) throw new NexusException("The server did not send a usable list.");
            File.Move(temp, file, true);
            return list;
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    public static Blocklist Load(string file) { using var r = new StreamReader(file, Encoding.UTF8); return Parse(r); }
}
