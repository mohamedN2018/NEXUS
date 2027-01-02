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
    static List<string> Missing(IEnumerable<string> used) => [.. used.Distinct().Where(u => !Same.Contains(u) && (!char.IsLower(u[0]) || u.Contains(' ')) && !Arabic.ContainsKey(u)).Order(StringComparer.Ordinal)];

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

    /// <summary>All plain texts up to the closing bracket, so that both texts of T(x ? "On" : "Off") are found.</summary>
    static IEnumerable<string> Literals(string code, int at)
    {
        for (int depth = 1; at < code.Length && depth > 0; at++)
            if (code[at] == '(') depth++;
            else if (code[at] == ')') depth--;
            else if (code[at] == '"')
            {
                var m = new Regex(@"\G""((?:[^""\\]|\\.)*)""").Match(code, at);
                if (!m.Success) yield break;
                if (depth == 1 && code[at - 1] is not ('$' or '@') && m.Groups[1].Length > 0) yield return Regex.Unescape(m.Groups[1].Value);
                at += m.Length - 1;
            }
    }

    /// <summary>The explanations stand in both languages in one file. A name in curly brackets is a label of the interface.</summary>
    [Fact]
    public void Every_explanation_is_complete()
    {
        var guide = JsonDocument.Parse(File.ReadAllText(Path.Combine(App(), "Assets", "guide.json"))).RootElement;
        string[][] Texts(string part, string id) => [.. guide.GetProperty(part).GetProperty(id).EnumerateArray().Select(p => new[] { p[0].GetString()!, p[1].GetString()! })];
        string code = string.Join("\n", Files(App(), "*.cs").Select(File.ReadAllText));
        var wrong = new List<string>();
        foreach (var part in guide.EnumerateObject())
            foreach (var entry in part.Value.EnumerateObject())
            {
                string where = part.Name + "/" + entry.Name;
                var texts = Texts(part.Name, entry.Name);
                int expected = part.Name switch { "pages" => 10, "impacts" => 9, "settings" => 3, _ => texts.Length };
                if (texts.Length != expected) wrong.Add($"{where}: {texts.Length} texts");
                for (int i = 0; i < texts.Length; i++)
                {
                    if (texts[i][0].Length == 0 != (texts[i][1].Length == 0)) wrong.Add($"{where}: text {i} stands in one language only");
                    foreach (Match m in Regex.Matches(texts[i][0] + texts[i][1], @"\{([^{}]+)\}")) if (!Arabic.ContainsKey(m.Groups[1].Value) && !Same.Contains(m.Groups[1].Value)) wrong.Add($"{where}: no label \"{m.Groups[1].Value}\"");
                    static IEnumerable<string> Labels(string t) => Regex.Matches(t, @"\{([^{}]+)\}").Select(m => m.Value);
                    if (Labels(texts[i][0]).Except(Labels(texts[i][1])).Any()) wrong.Add($"{where}: text {i} leaves out a label in Arabic");
                    // An answer may be missing, but not the name, the description, or what a page is for.
                    if (texts[i][0].Length == 0 && (i < 2 || part.Name is "questions" or "welcome")) wrong.Add($"{where}: text {i} is empty");
                }
                if (part.Name is "impacts" or "settings" && !code.Contains($"\"{entry.Name}\"")) wrong.Add($"{where}: not used");
            }
        foreach (Match m in Regex.Matches(code, @"class (\w+)Vm(?:\([^)]*\))? : PageVm")) if (!guide.GetProperty("pages").TryGetProperty(m.Groups[1].Value, out _)) wrong.Add($"pages/{m.Groups[1].Value}: missing");
        foreach (Match m in Regex.Matches(code, @"Preview\(""([^""]+)""")) if (!guide.GetProperty("impacts").TryGetProperty(m.Groups[1].Value, out _)) wrong.Add($"impacts/{m.Groups[1].Value}: missing");
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void Every_interface_text_is_translated()
    {
        var used = new HashSet<string>();
        foreach (var f in Files(App(), "*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{l:T '((?:[^'\\]|\\.)*)'\}")) used.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\\'", "'").Replace("\\\\", "\\"));
        foreach (var f in Files(App(), "*.cs"))
        {
            string text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"PageVm\(s, ""([^""]+)""|, _\) => ""([^""]+)"",|: base\(s, ""([^""]+)""|, ""([A-Z][^""]*\.)""\);|LinkSetting\([^""]*""[^""]*"", \w+, \w+, ""([^""]+)""|NumberSetting\([^""]*""[^""]*"", \w+, \w+, [\w.]+, ""([^""]+)""")) used.Add(Regex.Unescape(m.Groups.Values.Skip(1).First(g => g.Success).Value));
            foreach (Match m in Regex.Matches(text, @"new\(""([^""]+)"", ""\\u")) used.Add(m.Groups[1].Value); // Sections of the menu
            foreach (Match m in Regex.Matches(text, @"(?:Loc\.T|\bT|Confirm|Bad)\(")) used.UnionWith(Literals(text, m.Index + m.Length));
        }
        used.UnionWith(["Basic", "Advanced", "Expert", "Open"]); // From an enum, and from a function that makes several rows.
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
        foreach (var f in new[] { @"Nexus.Domain\Intelligence.cs", @"Nexus.Service\IntelligenceModule.cs" })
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

    /// <summary>A leftover translation hides that a text was renamed.</summary>
    [Fact]
    public void Every_translation_is_still_used()
    {
        string all = string.Join("\n", Files(Path.GetFullPath(Path.Combine(App(), "..")), "*.*").Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml") || f.EndsWith("guide.json")).Select(File.ReadAllText));
        all = System.Net.WebUtility.HtmlDecode(all.Replace("\\'", "'").Replace("\\\"", "\"").Replace("\\n", "\n").Replace("\\\\", "\\"));
        string templates = Regex.Replace(all, @"\{[^{}\n]*\}", "{}");
        var names = Regex.Matches(all, @"\b[A-Z]\w+\b").Select(m => Regex.Replace(Regex.Replace(m.Value, "(?<=[a-z0-9])(?=[A-Z])", " "), "(?<= )[A-Z](?=[a-z])", m => m.Value.ToLowerInvariant())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unused = Arabic.Keys.Where(k => k != "{0}% · {1}: {2} of {3}" && // Put together from two templates.
            !all.Contains(k) && !templates.Contains(Regex.Replace(k, @"\{\d\}", "{}")) && !names.Contains(k)).ToList();
        Assert.True(unused.Count == 0, "Not used:\n" + string.Join("\n", unused));
    }

    public static TheoryData<string> Others => new(Regex.Matches(File.ReadAllText(Path.Combine(App(), "Loc.cs")), @"new\(""([a-z]{2,3}(?:-[A-Z]{2})?)"", ""[^""]+"", ""[^""]+"", ""[a-zA-Z0-9-]+""").Select(m => m.Groups[1].Value).Where(c => c is not ("en" or "ar")));

    /// <summary>The other languages hold the same texts as Arabic, with the same values and button names in them.</summary>
    [Theory, MemberData(nameof(Others))]
    public void Every_language_is_complete(string code)
    {
        static string Marks(string s) => string.Join("|", Regex.Matches(s, @"\{[^{}]*\}").Select(m => m.Value).Distinct().Order(StringComparer.Ordinal));
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(App(), "Assets", "lang", code + ".json")));
        Dictionary<string, string> Part(string name) => file.RootElement.GetProperty(name).Deserialize<Dictionary<string, string>>()!;
        var (ui, guide) = (Part("ui"), Part("guide"));
        var wrong = new List<string>();
        foreach (var key in Arabic.Keys) if (!ui.TryGetValue(key, out var v) || v.Length == 0) wrong.Add("missing: " + key); else if (Marks(key) != Marks(v)) wrong.Add($"values differ: {key} | {v}");
        wrong.AddRange(ui.Keys.Where(k => !Arabic.ContainsKey(k)).Select(k => "not used: " + k));
        var all = new HashSet<string>();
        foreach (var part in JsonDocument.Parse(File.ReadAllText(Path.Combine(App(), "Assets", "guide.json"))).RootElement.EnumerateObject())
            foreach (var entry in part.Value.EnumerateObject())
                foreach (var (text, i) in entry.Value.EnumerateArray().Select((p, i) => (p[0].GetString()!, i)))
                {
                    if (text.Length == 0) continue;
                    string id = $"{part.Name}/{entry.Name}/{i}";
                    all.Add(id);
                    if (!guide.TryGetValue(id, out var v) || v.Length == 0) wrong.Add("missing: " + id); else if (Marks(text) != Marks(v)) wrong.Add($"names differ: {id} | {v}");
                }
        wrong.AddRange(guide.Keys.Where(k => !all.Contains(k)).Select(k => "not used: " + k));
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(40)));
    }
}
