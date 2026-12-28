using System.Windows;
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
        new("NxPage", "#0c0c0e", "#f5f5f7", () => SystemColors.WindowColor), new("NxNav", "#121215", "#ffffff", () => SystemColors.WindowColor),
        new("NxCard", "#19191d", "#ffffff", () => SystemColors.WindowColor), new("NxRaised", "#242429", "#efeff2", () => SystemColors.ControlColor),
        new("NxLine", "#303036", "#dcdce2", () => SystemColors.WindowTextColor), new("NxSel", "#2e2e36", "#e6e6ec", () => SystemColors.HighlightColor),
        // Text.
        new("NxInk", "#f2f2f4", "#19191d", () => SystemColors.WindowTextColor), new("NxMuted", "#a3a3ad", "#5c5c68", () => SystemColors.WindowTextColor),
        // The red of the logo: the selected place and the one main button of a card. Never for a state.
        new("NxAccent", "#d3121c", "#c8101a", () => SystemColors.HighlightColor), new("NxAccentHover", "#e3202a", "#ad0d16", () => SystemColors.HighlightColor), new("NxOnAccent", "#ffffff", "#ffffff", () => SystemColors.HighlightTextColor),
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

    public static bool SystemLight => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;

    public static Color Of(Token t, bool light) => (Color)ColorConverter.ConvertFromString(light ? t.Light : t.Dark);

    public static void Apply(System.Windows.Application app, bool light)
    {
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
