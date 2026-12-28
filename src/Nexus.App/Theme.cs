using System.Windows;
using System.Windows.Media;

namespace Nexus.App;

public static class Theme
{
    public static void Apply(System.Windows.Application app, bool light)
    {
        app.ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark;
        void Set(string key, string dark, string bright) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark)); b.Freeze(); app.Resources[key] = b; }
        Set("NxPage", "#0b0b0b", "#f9f9f9"); Set("NxCard", "#191919", "#ffffff"); Set("NxLine", "#303030", "#e7e7e7");
        Set("NxInk", "#efefef", "#191919"); Set("NxMuted", "#9c9c9c", "#666666");
        Set("NxSel", "#1f3a57", "#d5e6fa"); Set("NxDown", "#338ced", "#257de0"); Set("NxUp", "#e76624", "#f47230");
        Set("NxGood", "#0aac23", "#008a17"); Set("NxWarn", "#fbb315", "#a86f00"); Set("NxBad", "#eb6263", "#dc3c3d");
    }
}
