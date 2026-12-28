using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Nexus.Domain;

namespace Nexus.Engine.Gaming;

/// <summary>
/// Knows which programs are games: from the libraries of Steam and Epic, from a list of file names, and from the user.
/// It reads store files and process paths only. Games themselves are never opened, changed or injected into.
/// </summary>
public sealed partial class GameCatalog
{
    /// <summary>Programs that live in a game folder but are not the game.</summary>
    [GeneratedRegex(@"crash|redist|setup|install|unins|launcher|updater|anticheat|_be\.exe$|beservice|easyanti|helper|report|benchmark|dxwebsetup|webview|cefprocess|overlay", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Extras();
    [GeneratedRegex("\"(?<k>[^\"]+)\"\\s+\"(?<v>(?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex Pair();

    static readonly Dictionary<string, (string Name, bool Cloud)> Known = LoadKnown();
    volatile IReadOnlyList<Game> _library = [];
    volatile IReadOnlyList<GameChoice> _choices = [];

    public IReadOnlyList<GameChoice> Choices { get => _choices; set => _choices = value; }
    public static bool IsCloud(string path) => Known.TryGetValue(System.IO.Path.GetFileName(path), out var k) && k.Cloud;

    /// <summary>Library games with the user's names, then the games that the user added.</summary>
    public IReadOnlyList<Game> Games
    {
        get
        {
            var c = _choices;
            return [.. _library.Where(g => !c.Any(x => x.Manual && Same(x.Path, g.Path))).Select(g => c.FirstOrDefault(x => Same(x.Path, g.Path))?.Name is { } n ? g with { Name = n } : g),
                .. c.Where(x => x.Manual).Select(x => new Game(x.Path, x.Name ?? NameOf(x.Path), GameSource.Manual))];
        }
    }

    public GameChoice? ChoiceFor(Game g) => _choices.FirstOrDefault(c => Same(c.Path, g.Path));

    /// <summary>The game a program belongs to, or null. The user's word counts first, in both directions.</summary>
    public Game? Find(string exe)
    {
        var name = System.IO.Path.GetFileName(exe);
        var c = _choices;
        if (c.Any(x => x.Ignored && AppPath.Covers(x.Path, exe))) return null;
        if (c.Where(x => x.Manual && AppPath.Covers(x.Path, exe)).MaxBy(x => x.Path.Length) is { } m && (Same(m.Path, exe) || !Extras().IsMatch(name))) return new Game(m.Path, m.Name ?? NameOf(m.Path), GameSource.Manual);
        if (Extras().IsMatch(name)) return null;
        if (_library.FirstOrDefault(g => AppPath.InFolder(g.Path, exe)) is { } lib) return c.FirstOrDefault(x => Same(x.Path, lib.Path))?.Name is { } n ? lib with { Name = n } : lib;
        return Known.TryGetValue(name, out var k) ? new Game(exe, c.FirstOrDefault(x => Same(x.Path, exe))?.Name ?? k.Name, GameSource.KnownList) : null;
    }

    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    static string NameOf(string path) => System.IO.Path.GetFileNameWithoutExtension(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;

    public void Rescan() => _library = [.. SteamRoots().SelectMany(SteamGames).Concat(EpicGames(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests"))).DistinctBy(g => g.Path, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Take(2000)];

    static Dictionary<string, (string, bool)> LoadKnown()
    {
        using var r = new StreamReader(typeof(GameCatalog).Assembly.GetManifestResourceStream("known-games.txt")!);
        return r.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('|')).ToDictionary(p => p[0], p => (p[1], p.Length > 2 && p[2] == "cloud"), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The service runs as SYSTEM, so it looks at every signed-in user. These values are written by users and only used as folder names.</summary>
    static IEnumerable<string> SteamRoots()
    {
        var found = new List<string?>();
        void Read(RegistryKey root, string key, string value) { try { using var k = root.OpenSubKey(key); found.Add(k?.GetValue(value) as string); } catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { } }
        Read(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        foreach (var sid in Registry.Users.GetSubKeyNames().Where(s => s.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !s.EndsWith("_Classes", StringComparison.Ordinal))) Read(Registry.Users, sid + @"\Software\Valve\Steam", "SteamPath");
        return found.Select(Local).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A full path on a drive of this PC. A network path would make the service sign in to a server that a user names.</summary>
    internal static string? Local(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024) return null;
        try
        {
            path = System.IO.Path.GetFullPath(path.Replace('/', '\\')).TrimEnd('\\');
            if (path.Length < 4 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return null;
            return new DriveInfo(path[..1]).DriveType is DriveType.Fixed or DriveType.Removable ? path : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    internal static string? Text(string file)
    {
        try { var f = new FileInfo(file); return f.Exists && f.Length < 2_000_000 ? File.ReadAllText(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static IEnumerable<(string Key, string Value)> Vdf(string text) => Pair().Matches(text).Select(m => (m.Groups["k"].Value, m.Groups["v"].Value.Replace(@"\\", @"\")));

    internal static IEnumerable<Game> SteamGames(string root)
    {
        var libs = Vdf(Text(System.IO.Path.Combine(root, @"steamapps\libraryfolders.vdf")) ?? "").Where(p => p.Key == "path").Select(p => Local(p.Value)).OfType<string>().Prepend(root).Distinct(StringComparer.OrdinalIgnoreCase).Take(50);
        foreach (var lib in libs)
        {
            string[] files;
            try { files = Directory.GetFiles(System.IO.Path.Combine(lib, "steamapps"), "appmanifest_*.acf"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files)
            {
                var v = Vdf(Text(f) ?? "").DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                if (!v.TryGetValue("installdir", out var dir) || dir.Length == 0 || dir.AsSpan().IndexOfAny("\\/:") >= 0 || dir.Trim('.').Length == 0) continue;
                if (v.GetValueOrDefault("appid") is "228980" or "1070560" or "1391110" or "1493710" or "1628350" or "431960") continue; // Shared runtimes, and Wallpaper Engine.
                yield return new Game(System.IO.Path.Combine(lib, "steamapps", "common", dir), v.GetValueOrDefault("name") is { Length: > 0 } n ? n : dir, GameSource.Steam);
            }
        }
    }

    internal static IEnumerable<Game> EpicGames(string manifests)
    {
        string[] files;
        try { files = Directory.GetFiles(manifests, "*.item"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var f in files)
        {
            Game? g = null;
            try
            {
                using var d = JsonDocument.Parse(Text(f) ?? "{}");
                string? S(string n) => d.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool game = !d.RootElement.TryGetProperty("AppCategories", out var cat) || cat.ValueKind != JsonValueKind.Array || cat.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "games");
                if (game && Local(S("InstallLocation")) is { } dir) g = new Game(dir, S("DisplayName") is { Length: > 0 } n ? n : NameOf(dir), GameSource.Epic);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { }
            if (g is not null) yield return g;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32EnumProcesses")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EnumProcesses([Out] int[] pids, int size, out int used);

    /// <summary>Ids of all processes. Much cheaper than opening every one of them.</summary>
    public static int[] ProcessIds()
    {
        var buf = new int[4096];
        return EnumProcesses(buf, buf.Length * 4, out int used) ? buf[..(used / 4)] : [];
    }
}
