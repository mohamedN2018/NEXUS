using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.App.SpeedBar;

public enum BarColour { Auto, White, Black, Green, Blue, Orange }

/// <summary>How the speed beside the clock looks. Everything is off until the user wants it.</summary>
/// <param name="Adapter">Empty: the one that Windows uses for the internet. *: all together. Otherwise its name.</param>
public sealed record SpeedBarPrefs(bool Taskbar = false, bool Window = false, SpeedUnit Unit = SpeedUnit.Mbit, string Adapter = "", int Size = 12, BarColour Colour = BarColour.Auto, bool DownFirst = false, bool BesideStart = false, int Offset = 0,
    bool Graph = false, bool HideInFullScreen = true, bool Locked = false, int Opacity = 90, bool ClickThrough = false, double? X = null, double? Y = null)
{
    public static IReadOnlyList<int> Sizes { get; } = [9, 10, 11, 12, 13, 14, 16, 18];
    public static IReadOnlyList<int> Opacities { get; } = [30, 50, 70, 90, 100];
    /// <summary>A file changed by hand must not make the speed invisible or break it.</summary>
    public SpeedBarPrefs Sane() => this with { Size = Math.Clamp(Size, 8, 24), Opacity = Math.Clamp(Opacity, 20, 100), Offset = Math.Clamp(Offset, -4000, 4000), Adapter = Adapter ?? "", X = X is { } x && double.IsFinite(x) ? x : null, Y = Y is { } y && double.IsFinite(y) ? y : null };
}

/// <param name="Colour">Of the arrow. Null: the same as the text.</param>
public readonly record struct BarLine(string Arrow, string Value, string Unit, Color? Colour = null);

/// <summary>What is drawn now. It never changes, so the thread of the taskbar can read it without waiting.</summary>
public sealed record BarFrame(BarLine First, BarLine Second, SpeedUnit Unit, double Size, Color Ink, IReadOnlyList<double>? Graph = null);

/// <summary>Two lines of text and a small chart. It uses nothing of the window, because it also lives on another thread.</summary>
public sealed class SpeedBarView : FrameworkElement
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    const double Side = 7, Gap = 4, GraphWidth = 38;
    BarFrame? _frame;
    double _widest;

    public SpeedBarView()
    {
        FlowDirection = FlowDirection.LeftToRight;
        Focusable = false;
        MouseEnter += (_, _) => InvalidateVisual();
        MouseLeave += (_, _) => InvalidateVisual();
    }

    /// <summary>On the taskbar it is as high as that, and answers to the mouse also where nothing is drawn. Elsewhere it is as high as its text.</summary>
    public bool OnTaskbar { get; init; } = true;
    public BarFrame? Frame
    {
        get => _frame;
        set
        {
            if (Equals(_frame, value)) return;
            if (_frame?.Size != value?.Size || _frame?.Unit != value?.Unit) _widest = 0;
            _frame = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Both lines have room for the widest unit, so that a step from KB/s to MB/s moves nothing.</summary>
    double UnitWidth(BarFrame f, double size) => new[] { f.Unit == SpeedUnit.Mbit ? "Mbit/s" : "MB/s", f.First.Unit, f.Second.Unit }.Max(u => Text(u, size * UnitSize, Brushes.Black).Width);
    const double UnitSize = 0.84;

    FormattedText Text(string s, double size, Brush ink) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>A low taskbar gets smaller text, so that both lines stay whole.</summary>
    static double Fit(BarFrame f, double height) => double.IsFinite(height) && height > 0 ? Math.Min(f.Size, height / 2 / 1.34) : f.Size;

    protected override Size MeasureOverride(Size room)
    {
        if (_frame is not { } f) return default;
        bool given = OnTaskbar && double.IsFinite(room.Height);
        double size = given ? Fit(f, room.Height) : f.Size;
        // Room for four digits, and never narrower again: text that jumps every second cannot be read.
        _widest = Math.Max(_widest, new[] { "88.8", f.First.Value, f.Second.Value }.Max(v => Text(v, size, Brushes.Black).Width));
        double w = Side * 2 + (f.Graph is null ? 0 : GraphWidth + Gap * 2) + Text("↓", size, Brushes.Black).Width + Gap + _widest + Gap + UnitWidth(f, size);
        return new Size(Math.Ceiling(w), given ? room.Height : Math.Ceiling(size * 1.34 * 2 + 6));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_frame is not { } f) return;
        double w = ActualWidth, h = ActualHeight, size = Fit(f, h), line = size * 1.34, top = (h - line * 2) / 2, x = Side;
        var ink = new SolidColorBrush(f.Ink);
        Color Soft(byte a) => Color.FromArgb(a, f.Ink.R, f.Ink.G, f.Ink.B);
        if (OnTaskbar) dc.DrawRoundedRectangle(new SolidColorBrush(Soft(IsMouseOver ? (byte)26 : (byte)1)), null, new Rect(0, 2, w, Math.Max(0, h - 4)), 4, 4);
        if (f.Graph is { Count: > 1 } g)
        {
            double max = Math.Max(g.Max(), 1), step = GraphWidth / (g.Count - 1), foot = top + line * 2 - 2, tall = line * 2 - 4;
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(new Point(x, foot), true, true);
                for (int i = 0; i < g.Count; i++) c.LineTo(new Point(x + i * step, foot - g[i] / max * tall), false, false);
                c.LineTo(new Point(x + GraphWidth, foot), false, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Soft(110)), null, shape);
            dc.DrawLine(new Pen(new SolidColorBrush(Soft(110)), 1), new Point(x, foot), new Point(x + GraphWidth, foot));
        }
        if (f.Graph is not null) x += GraphWidth + Gap * 2;
        double units = UnitWidth(f, size);
        foreach (var (l, y) in new[] { (f.First, top), (f.Second, top + line) })
        {
            FormattedText arrow = Text(l.Arrow, size, l.Colour is { } own ? new SolidColorBrush(own) : ink), value = Text(l.Value, size, ink), unit = Text(l.Unit, size * UnitSize, new SolidColorBrush(Soft(205)));
            double left = w - Side - units;
            dc.DrawText(arrow, new Point(x, y));
            dc.DrawText(unit, new Point(left, y + value.Baseline - unit.Baseline));
            dc.DrawText(value, new Point(left - Gap - value.Width, y));
        }
    }
}
