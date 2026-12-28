using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexus.Tests;

/// <summary>Every text of the interface must have an Arabic version with the same placeholders.</summary>
public class TranslationTests
{
    internal static string App([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Nexus.App"));
    static readonly Dictionary<string, string> Arabic = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(App(), "Assets", "ar.json")))!;
    // Technical terms that are the same in both languages.
    static readonly HashSet<string> Same = ["DNS", "NEXUS", "WireGuard", "العربية (Arabic)"];

    static IEnumerable<string> Files(string folder, string pattern) => Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"));
    static List<string> Missing(IEnumerable<string> used) => [.. used.Distinct().Where(u => !Same.Contains(u) && !char.IsLower(u[0]) && !Arabic.ContainsKey(u)).Order(StringComparer.Ordinal)];

    /// <summary>Messages that the service sends as they are. Texts with values in them are matched by template and checked by hand.</summary>
    [Fact]
    public void Every_service_message_is_translated()
    {
        var used = new HashSet<string>();
        foreach (var f in Files(Path.GetFullPath(Path.Combine(App(), "..")), "*.cs").Where(f => !f.Contains(@"\Nexus.App\")))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"NexusException\(""((?:[^""\\]|\\.)*)""|return ""([A-Z][^""\\]*\.)"";|Reason = ""((?:[^""\\]|\\.)*)""|Publish\([^""]*""((?:[^""\\]|\\.)*)""|FeatureState\.\w+, ""([^""]+)""")) used.Add(Regex.Unescape(m.Groups.Values.Skip(1).First(g => g.Success).Value));
        used.RemoveWhere(u => u.Length == 0 || u.Contains('{'));
        Assert.True(used.Count > 60, used.Count.ToString());
        { var m = Missing(used); Assert.True(m.Count == 0, "Not translated:\n" + string.Join("\n", m)); }
    }

    [Fact]
    public void Every_interface_text_is_translated()
    {
        var used = new HashSet<string>();
        foreach (var f in Files(App(), "*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{l:T '((?:[^'\\]|\\.)*)'\}")) used.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\\'", "'").Replace("\\\\", "\\"));
        foreach (var f in Files(App(), "*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"(?:Loc\.T|\bT|Confirm|Bad)\(""((?:[^""\\]|\\.)*)""\)|PageVm\(s, ""([^""]+)""|SectionVm\(""([^""]+)""|, _\) => ""([^""]+)"",|: base\(s, ""([^""]+)""|, ""([A-Z][^""]*\.)""\);")) used.Add(Regex.Unescape(m.Groups.Values.Skip(1).First(g => g.Success).Value));
        Assert.True(used.Count > 150);
        { var m = Missing(used); Assert.True(m.Count == 0, "Not translated:\n" + string.Join("\n", m)); }
    }

    /// <summary>These names are made from the enum, so the search in the source text does not find them.</summary>
    [Fact]
    public void Every_kind_of_site_and_request_is_translated()
    {
        static string Name(Enum e) => Regex.Replace(Regex.Replace(e.ToString(), "(?<=[a-z])(?=[A-Z])", " "), "(?<= )[A-Z](?=[a-z])", m => m.Value.ToLowerInvariant());
        Assert.Empty(Missing(Enum.GetValues<Nexus.Engine.Browser.SiteCategory>().Select(c => Name(c)).Concat(Enum.GetValues<Nexus.Engine.Browser.RequestKind>().Select(k => Name(k)))));
    }

    /// <summary>Recommendations carry values, so their texts are compared as templates.</summary>
    [Fact]
    public void Every_recommendation_is_translated()
    {
        var root = Path.GetFullPath(Path.Combine(App(), ".."));
        var used = new HashSet<string>();
        foreach (var f in new[] { @"Nexus.Domain\Intelligence.cs", @"Nexus.Service\IntelligenceModule.cs", @"Nexus.Service\ControlModule.cs", @"Nexus.Domain\ControlPlane.cs", @"Nexus.App\GatewayVm.cs" })
            foreach (Match m in Regex.Matches(Regex.Replace(File.ReadAllText(Path.Combine(root, f)), @"(?m)///?.*$|Log\w+\(.*$|AddAudit\(.*$", ""), @"\$?""((?:[A-Z]|\{)[^""]* [^""]*)"""))
            {
                int n = 0;
                if (m.Groups[1].Value.StartsWith('{')) continue; // Only values, such as "3 / 5".
                used.Add(Regex.Replace(m.Groups[1].Value, @"\{[^}]*\}", _ => $"{{{n++}}}"));
            }
        Assert.True(used.Count > 60, used.Count.ToString());
        { var m = Missing(used); Assert.True(m.Count == 0, "Not translated:\n" + string.Join("\n", m)); }
    }

    [Fact]
    public void Placeholders_match()
    {
        static string Marks(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order());
        var wrong = Arabic.Where(p => Marks(p.Key) != Marks(p.Value)).Select(p => p.Key).ToList();
        Assert.Empty(wrong);
    }
}
