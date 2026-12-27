using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexus.Tests;

/// <summary>Every text of the interface must have an Arabic version with the same placeholders.</summary>
public class TranslationTests
{
    static string App([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "Nexus.App"));
    static readonly Dictionary<string, string> Arabic = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(App(), "Assets", "ar.json")))!;
    // Technical terms that are the same in both languages.
    static readonly HashSet<string> Same = ["DNS", "NEXUS", "العربية (Arabic)"];

    [Fact]
    public void Every_interface_text_is_translated()
    {
        var used = new HashSet<string>();
        foreach (var f in Directory.GetFiles(App(), "*.xaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{l:T '((?:[^'\\]|\\.)*)'\}")) used.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\\'", "'").Replace("\\\\", "\\"));
        foreach (var f in Directory.GetFiles(App(), "*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"(?:Loc\.T|\bT|Confirm|Bad)\(""((?:[^""\\]|\\.)*)""\)|PageVm\(s, ""([^""]+)""|: base\(s, ""([^""]+)""|, ""([A-Z][^""]*\.)""\);")) used.Add(Regex.Unescape(m.Groups.Values.Skip(1).First(g => g.Success).Value));
        Assert.True(used.Count > 150);
        var missing = used.Where(u => !Same.Contains(u) && !Arabic.ContainsKey(u)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Placeholders_match()
    {
        static string Marks(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order());
        var wrong = Arabic.Where(p => Marks(p.Key) != Marks(p.Value)).Select(p => p.Key).ToList();
        Assert.Empty(wrong);
    }
}
