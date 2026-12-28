using System.Net.Sockets;
using System.Text.Json;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Security;

/// <summary>
/// Networks that criminals took over or rent, from The Spamhaus Project (DROP). The list is not part of NEXUS: it is loaded
/// from its authors after the user turned it on, at most once a day, and the file keeps their date and copyright.
/// </summary>
public static class AddressList
{
    public static readonly IReadOnlyList<(string File, string Url)> Sources = [("drop_v4.json", "https://www.spamhaus.org/drop/drop_v4.json"), ("drop_v6.json", "https://www.spamhaus.org/drop/drop_v6.json")];
    const int MaxBytes = 5_000_000, MaxEntries = 20_000;

    /// <summary>One object a line. A range that is so large that it must be a mistake, or is private, is left out.</summary>
    public static List<Cidr> Parse(string text)
    {
        var list = new List<Cidr>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var d = JsonDocument.Parse(line);
                if (d.RootElement.ValueKind != JsonValueKind.Object || !d.RootElement.TryGetProperty("cidr", out var c) || c.ValueKind != JsonValueKind.String || !Cidr.TryParse(c.GetString(), out var net)) continue;
                bool six = net.Address.AddressFamily == AddressFamily.InterNetworkV6;
                if (net.PrefixLength < (six ? 19 : 8) || Private(net)) continue;
                list.Add(net);
                if (list.Count >= MaxEntries) break;
            }
            catch (JsonException) { }
        }
        return list;
    }

    static readonly Cidr[] Never = [.. new[] { "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/3", "1.1.1.0/24", "1.0.0.0/24", "8.8.8.0/24", "8.8.4.0/24", "9.9.9.0/24", "::/8", "fc00::/7", "fe80::/10", "ff00::/8" }.Select(s => Cidr.TryParse(s, out var c) ? c : throw new ArgumentException(s))];
    static bool Private(Cidr c) => Never.Any(n => n.Address.AddressFamily == c.Address.AddressFamily && (n.Contains(c.Address) || c.Contains(n.Address)));

    /// <summary>Loads both files. The old ones stay when a new one is broken.</summary>
    public static async Task DownloadAsync(HttpClient http, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        http.MaxResponseContentBufferSize = MaxBytes;
        foreach (var (file, url) in Sources)
        {
            var text = await http.GetStringAsync(url, ct).ConfigureAwait(false);
            if (Parse(text).Count < (file.Contains("v4") ? 200 : 10)) throw new NexusException("The server did not send a usable list.");
            var temp = Path.Combine(folder, file + ".new");
            await File.WriteAllTextAsync(temp, text, ct).ConfigureAwait(false);
            File.Move(temp, Path.Combine(folder, file), true);
        }
    }

    public static List<Cidr> Load(string folder) => [.. Sources.Select(s => Path.Combine(folder, s.File)).Where(File.Exists).SelectMany(f => Parse(File.ReadAllText(f)))];
}
