using System.Globalization;
using Nexus.App;

namespace Nexus.UiTests;

/// <summary>The choice of the language, and that Windows knows the culture of each one.</summary>
static class LanguageTest
{
    public static IEnumerable<string> Broken()
    {
        foreach (var (windows, code) in new[] { ("ar-EG", "ar"), ("en-GB", "en"), ("de-AT", "de"), ("pt-BR", "pt"), ("pt-PT", "pt-PT"), ("pt-AO", "pt-PT"), ("zh-CN", "zh"), ("zh-Hans-SG", "zh"), ("zh-TW", "zh-TW"), ("zh-HK", "zh-TW"), ("zh-Hant-MO", "zh-TW"),
            ("nb-NO", "nb"), ("nn-NO", "nb"), ("ku-Arab-IQ", "ckb"), ("ku-TR", "ku"), ("fil-PH", "fil"), ("sr-Latn-RS", "sr"), ("quz-PE", "en"), ("", "en") })
            if (Language.OfCulture(windows).Code != code) yield return $"Windows in {windows} gives {Language.OfCulture(windows).Code}, not {code}";
        var day = new DateTime(2027, 1, 2, 15, 4, 0);
        var before = Loc.Language;
        try
        {
            foreach (var l in Language.All)
            {
                Loc.Language = l;
                string? bad = null;
                try
                {
                    var text = day.ToString("d MMMM yyyy", Loc.Culture);
                    if (!text.Contains("2027", StringComparison.Ordinal)) bad = $"writes this day as {text}";
                    else if (Loc.Country("EG").Length < 2) bad = "has no name for Egypt";
                    else if (l.Code != "en" && Loc.T("Save") == "Save") bad = "is not loaded";
                }
                catch (Exception e) when (e is CultureNotFoundException or ArgumentException) { bad = e.Message; }
                if (bad is not null) yield return $"{l.Code}: {bad}";
            }
        }
        finally { Loc.Language = before; }
    }
}
