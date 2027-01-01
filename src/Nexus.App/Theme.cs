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
        // Surfaces, from back to front: the black of the logo, without a tint, so that its red is the only colour.
        new("NxNav", "#0b0b0c", "#e9e9eb", () => SystemColors.WindowColor), new("NxPage", "#121214", "#f4f4f5", () => SystemColors.WindowColor),
        new("NxCard", "#1b1b1e", "#ffffff", () => SystemColors.WindowColor), new("NxRaised", "#2a2a2e", "#eeeef0", () => SystemColors.ControlColor),
        new("NxLine", "#37373c", "#d8d8dc", () => SystemColors.WindowTextColor), new("NxSel", "#4a171b", "#fadadc", () => SystemColors.HighlightColor),
        // Text: the silver of the logo. A link is silver too and underlined, because red text is a problem.
        new("NxInk", "#f5f5f6", "#18181b", () => SystemColors.WindowTextColor), new("NxMuted", "#b6b6bd", "#55555d", () => SystemColors.WindowTextColor), new("NxLink", "#e6e6ea", "#2b2b30", () => SystemColors.HotTrackColor),
        // The red of the logo: the one main button of a card, and everything that is switched on. A state never has a red surface.
        new("NxAccent", "#d0131d", "#c8101a", () => SystemColors.HighlightColor), new("NxAccentHover", "#ad0e17", "#a30c15", () => SystemColors.HighlightColor), new("NxOnAccent", "#ffffff", "#ffffff", () => SystemColors.HighlightTextColor),
        new("NxOn", "#e3202b", "#c8101a", () => SystemColors.HighlightColor),
        // The open place in the menu.
        new("NxMark", "#ff4b54", "#c8101a", () => SystemColors.HighlightColor),
        // Two series of a chart: red and silver, far apart in brightness too, for people who do not see red.
        new("NxDown", "#f5323d", "#d3121b", () => SystemColors.HotTrackColor), new("NxUp", "#c9cad0", "#8b8e97", () => SystemColors.WindowTextColor),
        // States. Always together with a symbol and a word.
        new("NxGood", "#3ccb74", "#0b7434", () => SystemColors.WindowTextColor), new("NxWarn", "#fbbd45", "#875800", () => SystemColors.WindowTextColor), new("NxBad", "#ff8385", "#b3261e", () => SystemColors.WindowTextColor),
        // Ground of a symbol, and of the letter of a program without a picture. The open section has the metal red of the logo instead (NxBrand).
        new("NxTile", "#34343a", "#3b3b42", () => SystemColors.HighlightColor), new("NxTile2", "#9c121b", "#9c121b", () => SystemColors.HighlightColor), new("NxTile3", "#5d5d67", "#5d5d67", () => SystemColors.HighlightColor), new("NxTile4", "#6b1a20", "#6b1a20", () => SystemColors.HighlightColor), new("NxTile5", "#85272e", "#85272e", () => SystemColors.HighlightColor),
        new("NxOnTile", "#ffffff", "#ffffff", () => SystemColors.HighlightTextColor),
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
        ("NxRaised", ["ButtonBackground", "ComboBoxBackground", "TextControlBackground", "TextControlBackgroundPointerOver", "ToggleButtonBackground", "ComboBoxDropDownBackground", "ContextMenuBackground", "FlyoutBackground", "ToolTipBackground", "ToolTipBackgroundBrush"]),
        ("NxSel", ["ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "ComboBoxDropDownBackgroundPointerOver", "ComboBoxItemBackgroundSelected", "ToggleButtonBackgroundPointerOver"]),
        ("NxLine", ["ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed", "ComboBoxDropDownBorderBrush", "ContextMenuBorderBrush", "FlyoutBorderBrush", "ToolTipBorderBrush",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlElevationBorderBrush", "ProgressBarBackground"]),
        ("NxCard", ["TextControlBackgroundFocused", "ExpanderHeaderBackground", "ExpanderContentBackground"]),
        ("NxOn", ["ComboBoxItemPillFillBrush", "TextControlBorderBrushFocused", "TextControlElevationBorderFocusedBrush"]),
        ("NxInk", ["AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush", "ListBoxItemSelectedForegroundThemeBrush"]),
        ("NxSel", ["ListBoxItemSelectedBackgroundThemeBrush", "ListBoxItemSelectedBackgroundPointerOverThemeBrush", "ListBoxItemSelectedBackgroundPressedThemeBrush", "ListBoxItemBackgroundSelectedPressedThemeBrush"]),
        ("NxOnAccent", ["CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed", "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPressed"]),
    ];

    /// <summary>A page comes in softly. Tests switch it off to compare colours.</summary>
    public static bool Motion { get; set; } = true;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("uxtheme.dll")] static extern int SetWindowThemeAttribute(IntPtr window, int kind, uint[] options, uint size);

    /// <summary>The title bar has the colour of the menu. Without support Windows ignores it.</summary>
    public static void Frame(Window w, bool light)
    {
        if (PresentationSource.FromVisual(w) is not HwndSource { CompositionTarget: { } target } source) return;
        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(source.Handle, attribute, ref value, 4);
        Color Colour(string key) => SystemParameters.HighContrast ? SystemColors.WindowColor : Of(Tokens.Single(t => t.Key == key), light);
        w.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "NxPage");
        target.BackgroundColor = Colour("NxPage");
        var bar = Colour("NxNav");
        Set(20, light ? 0 : 1); // DWMWA_USE_IMMERSIVE_DARK_MODE
        Set(38, 1); // DWMWA_SYSTEMBACKDROP_TYPE: none
        Set(35, SystemParameters.HighContrast ? -1 : bar.R | bar.G << 8 | bar.B << 16); // DWMWA_CAPTION_COLOR
        _ = SetWindowThemeAttribute(source.Handle, 1, [3, 3], 8); // The menu shows the name and the logo already: WTNCA_NODRAWCAPTION and WTNCA_NODRAWICON.
    }

    public static bool SystemLight => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is not 0;

    /// <summary>What the window shows now.</summary>
    public static bool IsLight { get; private set; }

    public static Color Of(Token t, bool light) => (Color)ColorConverter.ConvertFromString(light ? t.Light : t.Dark);

    /// <summary>It belongs to the program and not to Styles.xaml, because a style of a page does not reach links inside its templates.</summary>
    static readonly Lazy<Style> Link = new(() =>
    {
        var s = new Style(typeof(System.Windows.Documents.Hyperlink));
        s.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty, new DynamicResourceExtension("NxLink")));
        s.Setters.Add(new Setter(System.Windows.Documents.Inline.TextDecorationsProperty, TextDecorations.Underline));
        foreach (var state in new[] { ContentElement.IsMouseOverProperty, ContentElement.IsKeyboardFocusedProperty })
        {
            var t = new Trigger { Property = state, Value = true };
            t.Setters.Add(new Setter(System.Windows.Documents.TextElement.ForegroundProperty, new DynamicResourceExtension("NxMark")));
            s.Triggers.Add(t);
        }
        return s;
    });

    public static void Apply(System.Windows.Application app, bool light)
    {
        IsLight = light;
        app.ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark;
        // Whoever uses a contrast theme of Windows needs exactly its colours.
        bool contrast = SystemParameters.HighContrast;
        foreach (var t in Tokens) Set(t.Key, contrast ? t.Contrast() : Of(t, light));
        var brand = contrast ? new LinearGradientBrush(SystemColors.HighlightColor, SystemColors.HighlightColor, 45) : new LinearGradientBrush(Color.FromRgb(0xee, 0x22, 0x2d), Color.FromRgb(0x96, 0x0b, 0x13), 55);
        brand.Freeze();
        app.Resources["NxBrand"] = brand;
        (app.Resources["ControlCornerRadius"], app.Resources["PopupCornerRadius"]) = (new CornerRadius(8), new CornerRadius(8));
        app.Resources[typeof(System.Windows.Documents.Hyperlink)] = Link.Value;
        foreach (var (token, keys) in Windows)
            foreach (var k in keys)
                if (contrast) app.Resources.Remove(k); else app.Resources[k] = app.Resources[token];
        void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); app.Resources[key] = b; }
    }
}
