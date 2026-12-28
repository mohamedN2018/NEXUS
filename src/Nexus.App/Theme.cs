using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nexus.App;

/// <summary>
/// Every colour of the window, by its job. Pages use these names only, so a theme is one column here. The values and the
/// rules for using them are explained in docs/DESIGN_SYSTEM.md, and the interface test checks their contrast.
/// </summary>
public static class Theme
{
    public sealed record Token(string Key, string Dark, string Light, Func<Color> Contrast);

    public static readonly IReadOnlyList<Token> Tokens =
    [
        // Surfaces, from back to front.
        new("NxPage", "#1b1b1e", "#f3f3f5", () => SystemColors.WindowColor), new("NxNav", "#1b1b1e", "#f3f3f5", () => SystemColors.WindowColor),
        new("NxCard", "#26262a", "#ffffff", () => SystemColors.WindowColor), new("NxRaised", "#303036", "#f0f0f3", () => SystemColors.ControlColor),
        new("NxLine", "#38383f", "#e2e2e8", () => SystemColors.WindowTextColor), new("NxSel", "#34343b", "#e3e3e9", () => SystemColors.HighlightColor),
        // Text.
        new("NxInk", "#f2f2f4", "#19191d", () => SystemColors.WindowTextColor), new("NxMuted", "#b2b2bc", "#5a5a65", () => SystemColors.WindowTextColor),
        // The one main button of a card: the strongest neutral colour. A red button would look like a danger.
        new("NxAccent", "#f0f0f3", "#2a2a31", () => SystemColors.HighlightColor), new("NxAccentHover", "#d6d6dc", "#474751", () => SystemColors.HighlightColor), new("NxOnAccent", "#1b1b1e", "#ffffff", () => SystemColors.HighlightTextColor),
        // The red of the logo marks the open place. Never a state.
        new("NxMark", "#ff4b54", "#c8101a", () => SystemColors.HighlightColor),
        // Switched on: the silver of the logo. On is not the same as good, so it is not green.
        new("NxOn", "#d6d6dc", "#3c3c46", () => SystemColors.HighlightColor),
        // Two series of a chart.
        new("NxDown", "#338ced", "#257de0", () => SystemColors.HotTrackColor), new("NxUp", "#e76624", "#f47230", () => SystemColors.WindowTextColor),
        // States. Always together with a symbol and a word.
        new("NxGood", "#2fbf4a", "#007a15", () => SystemColors.WindowTextColor), new("NxWarn", "#fbb315", "#8f5e00", () => SystemColors.WindowTextColor), new("NxBad", "#ff7a7b", "#b3261e", () => SystemColors.WindowTextColor),
    ];

    /// <summary>Names inside the Windows theme of WPF that would otherwise show the accent colour of Windows.</summary>
    static readonly (string Token, string[] Keys)[] Windows =
    [
        ("NxAccent", ["AccentButtonBackground", "AccentFillColorDefaultBrush", "ProgressBarForeground", "ProgressBarIndeterminateForeground"]),
        ("NxAccentHover", ["AccentButtonBackgroundPointerOver", "AccentButtonBackgroundPressed", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush"]),
        ("NxOnAccent", ["AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed"]),
        ("NxOn", ["CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeChecked", "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPressed",
            "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "RadioButtonOuterEllipseCheckedStrokePointerOver", "RadioButtonCheckOuterEllipseCheckedFillPointerOver", "RadioButtonCheckOuterEllipseCheckedFillPressed", "RadioButtonCheckOuterEllipseCheckedStrokePressed",
            "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed", "TextControlFocusedBorderBrush", "ComboBoxBorderBrushFocused"]),
        ("NxInk", ["AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush", "ListBoxItemSelectedForegroundThemeBrush"]),
        ("NxSel", ["ListBoxItemSelectedBackgroundThemeBrush", "ListBoxItemSelectedBackgroundPointerOverThemeBrush", "ListBoxItemSelectedBackgroundPressedThemeBrush", "ListBoxItemBackgroundSelectedPressedThemeBrush"]),
        ("NxPage", ["CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed", "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPressed"]),
    ];

    /// <summary>The wallpaper shines softly through the window (Mica). Off with a contrast theme, or when Windows shows no transparency. Tests switch it off to compare colours.</summary>
    public static bool Mica { get; set; } = true;
    static bool ShowsMica => Mica && !SystemParameters.HighContrast && Environment.OSVersion.Version.Build >= 22621 && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1) is not 0;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr window, int[] margins);
    [DllImport("uxtheme.dll")] static extern int SetWindowThemeAttribute(IntPtr window, int kind, uint[] options, uint size);

    /// <summary>The frame of the window and its title bar belong to the page: same colour, or Mica behind both. Without support Windows ignores it.</summary>
    public static void Frame(Window w, bool light)
    {
        if (PresentationSource.FromVisual(w) is not HwndSource { CompositionTarget: { } target } source) return;
        bool mica = ShowsMica;
        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(source.Handle, attribute, ref value, 4);
        int margin = mica ? -1 : 0;
        var page = SystemParameters.HighContrast ? SystemColors.WindowColor : Of(Tokens[0], light);
        if (mica) w.Background = Brushes.Transparent; else w.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "NxPage");
        target.BackgroundColor = mica ? Colors.Transparent : page;
        _ = DwmExtendFrameIntoClientArea(source.Handle, [margin, margin, margin, margin]);
        Set(20, light ? 0 : 1); // DWMWA_USE_IMMERSIVE_DARK_MODE
        Set(38, mica ? 2 : 1); // DWMWA_SYSTEMBACKDROP_TYPE: Mica or none
        Set(35, mica || SystemParameters.HighContrast ? -1 : page.R | page.G << 8 | page.B << 16); // DWMWA_CAPTION_COLOR
        _ = SetWindowThemeAttribute(source.Handle, 1, [3, 3], 8); // The menu shows the name and the logo already: WTNCA_NODRAWCAPTION and WTNCA_NODRAWICON.
    }

    public static bool SystemLight => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;

    /// <summary>What the window shows now.</summary>
    public static bool IsLight { get; private set; }

    public static Color Of(Token t, bool light) => (Color)ColorConverter.ConvertFromString(light ? t.Light : t.Dark);

    public static void Apply(System.Windows.Application app, bool light)
    {
        IsLight = light;
        app.ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark;
        // Whoever uses a contrast theme of Windows needs exactly its colours.
        bool contrast = SystemParameters.HighContrast;
        foreach (var t in Tokens) Set(t.Key, contrast ? t.Contrast() : Of(t, light));
        foreach (var (token, keys) in Windows)
            foreach (var k in keys)
                if (contrast) app.Resources.Remove(k); else app.Resources[k] = app.Resources[token];
        void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); app.Resources[key] = b; }
    }
}
