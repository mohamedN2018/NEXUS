using System.Text.Json;

namespace Nexus.App;

/// <summary>One answered question of an explanation.</summary>
public sealed record GuideItem(string Question, string Answer);

/// <summary>
/// The explanations of the interface: ten questions for every page, the effects of every disruptive change, and the texts of
/// the settings. English and Arabic stand side by side in guide.json, the other languages in their own files.
/// </summary>
public static class Guide
{
    static readonly JsonElement Root = JsonDocument.Parse(typeof(Guide).Assembly.GetManifestResourceStream("guide.json")!).RootElement;

    /// <summary>All texts under one name, in the current language. Empty answers are left out by the caller.</summary>
    public static string[] Texts(string part, string id) => Texts(part, id, Loc.Language);
    public static string[] Texts(string part, string id, Language l)
    {
        var own = Loc.Of(l);
        return [.. Root.GetProperty(part).GetProperty(id).EnumerateArray().Select((p, i) => Label.Replace(l.Code == "ar" ? p[1].GetString()! : own.Guide.GetValueOrDefault($"{part}/{id}/{i}", p[0].GetString()!), m =>
        {
            string name = own.Ui.GetValueOrDefault(m.Groups[1].Value, m.Groups[1].Value).TrimEnd('.');
            return l.Rtl ? $"«{name}»" : $"“{name}”";
        }))];
    }
    /// <summary>{Turn on} stands for the button with this name, so an explanation never names a button that is called differently.</summary>
    public static readonly System.Text.RegularExpressions.Regex Label = new(@"\{([^{}]+)\}", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    public static IEnumerable<string> Ids(string part) => Root.GetProperty(part).EnumerateObject().Select(p => p.Name);

    static IReadOnlyList<GuideItem> Pair(string questions, IEnumerable<string> answers) => [.. Texts("questions", questions).Zip(answers, (q, a) => new GuideItem(q, a)).Where(x => x.Answer.Length > 0)];
    public static IReadOnlyList<GuideItem> Page(PageVm page) => Pair("page", Texts("pages", Id(page)));
    public static string Lead(PageVm page) => Texts("pages", Id(page))[0];
    public static string Id(PageVm page) => page.GetType().Name[..^2];
    /// <summary>Title, answers, and the text of the button.</summary>
    public static (string Title, IReadOnlyList<GuideItem> Items, string Button) Impact(string id) { var t = Texts("impacts", id); return (t[0], Pair("impact", t[1..^1]), t[^1]); }
}
