using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexus.App;

/// <summary>
/// The picture of a program from its own file. Until it is read, and for a program without one, a tile with its first letter:
/// the same program always gets the same colour. A file on another computer is never opened for its picture.
/// </summary>
public sealed class AppIcon : FrameworkElement
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(AppIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (o, _) => ((AppIcon)o).Find()));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(AppIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    /// <summary>The name of the program, for the letter.</summary>
    public string? Label { get => (string?)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    static readonly ConcurrentDictionary<string, Task<ImageSource?>> Known = new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] Hues = ["NxTile", "NxTile2", "NxTile3", "NxTile4", "NxTile5"];
    ImageSource? _image;

    // As a standard value, so that a template can choose another size. A value set in the constructor would win over it.
    static AppIcon() { WidthProperty.OverrideMetadata(typeof(AppIcon), new FrameworkPropertyMetadata(22.0)); HeightProperty.OverrideMetadata(typeof(AppIcon), new FrameworkPropertyMetadata(22.0)); }
    public AppIcon() { FlowDirection = FlowDirection.LeftToRight; IsHitTestVisible = false; }

    /// <summary>A plain path on a drive of this PC. Anything else could make Windows sign in somewhere.</summary>
    public static bool Readable(string? p) => p is { Length: > 3 } && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\' && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && new DriveInfo(p[..1]).DriveType != DriveType.Network;

    async void Find()
    {
        string? p = Path;
        _image = null;
        if (!Readable(p)) return;
        var image = await Known.GetOrAdd(p!, x => Task.Run(() => Read(x)));
        if (p != Path) return; // The row shows another program by now.
        _image = image;
        InvalidateVisual();
    }

    static ImageSource? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 48);
            if (icon is null) return null;
            var s = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            s.Freeze();
            return s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        if (_image is not null) { RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); dc.DrawImage(_image, new Rect(0, 0, size, size)); return; }
        string name = (Label ?? System.IO.Path.GetFileNameWithoutExtension(Path) ?? "").Trim();
        int sum = 0;
        foreach (char c in name.ToUpperInvariant()) sum = (sum * 31 + c) & 0xFFFFFF;
        dc.DrawRoundedRectangle(Ui.Brush(Hues[sum % Hues.Length]), null, new Rect(0, 0, size, size), size * 0.28, size * 0.28);
        if (name.Length == 0) return;
        var letter = TimeChart.Text(this, name[..1].ToUpperInvariant(), "NxOnTile", size * 0.52, true);
        dc.DrawText(letter, new Point((size - letter.Width) / 2, (size - letter.Height) / 2));
    }
}

/// <summary>A thin bar for a part of a whole, under or beside its number. The number says the same in words.</summary>
public sealed class ShareBar : FrameworkElement
{
    static DependencyProperty Of<T>(string name, T start) => DependencyProperty.Register(name, typeof(T), typeof(ShareBar), new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ValueProperty = Of("Value", 0d), SecondProperty = Of("Second", 0d), MaximumProperty = Of("Maximum", 1d), BrushKeyProperty = Of("BrushKey", "NxDown");
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>A second part behind the first, for the upload.</summary>
    public double Second { get => (double)GetValue(SecondProperty); set => SetValue(SecondProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string BrushKey { get => (string)GetValue(BrushKeyProperty); set => SetValue(BrushKeyProperty, value); }

    public ShareBar() { Height = 4; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2;
        if (w <= 0 || h <= 0) return;
        dc.DrawRoundedRectangle(Ui.Brush("NxLine"), null, new Rect(0, 0, w, h), r, r);
        double Part(double v) => Maximum > 0 && double.IsFinite(v) ? Math.Clamp(v / Maximum, 0, 1) * w : 0;
        double both = Part(Value + Second), first = Part(Value);
        if (both > first) dc.DrawRoundedRectangle(Ui.Brush("NxUp"), null, new Rect(0, 0, Math.Max(both, h), h), r, r);
        if (first > 0) dc.DrawRoundedRectangle(Ui.Brush(BrushKey), null, new Rect(0, 0, Math.Max(first, h), h), r, r);
    }
}
