using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.App;

public sealed record ChartPoint(DateTime At, double? Value);
public sealed record ChartSeries(string Name, string BrushKey, IReadOnlyList<ChartPoint> Points);

/// <summary>Line chart over time with one value axis, gaps for missing data, and a crosshair that reads every series.</summary>
public sealed class TimeChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(TimeChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(TimeChart), new FrameworkPropertyMetadata("rate", FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    Point? _mouse;

    public TimeChart()
    {
        FlowDirection = FlowDirection.LeftToRight; // Time runs left to right in both languages.
        MouseMove += (_, e) => { _mouse = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _mouse = null; InvalidateVisual(); };
    }

    string Format(double v) => Unit switch { "ms" => Ui.Ms(v), "bytes" => Ui.Bytes(v), "mbit" => Ui.Mbit(v), _ => Ui.Rate(v) };
    FormattedText Text(string s, string brush, double size = 11, bool bold = false) => Text(this, s, brush, size, bold);

    internal static FormattedText Text(Visual owner, string s, string brush, double size = 11, bool bold = false) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, Ui.Brush(brush), VisualTreeHelper.GetDpi(owner).PixelsPerDip);

    /// <summary>Rounds the axis up to 1, 2 or 5 × a power of the unit base, so tick labels are readable.</summary>
    internal static double NiceMax(double max, string kind)
    {
        double unit = kind switch { "rate" => 8, "mbit" => 1e6, _ => 1 };
        if (kind is not ("ms" or "mbit")) while (max >= unit * 1024) unit *= 1024;
        double x = max / unit, p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(x, 1e-9))));
        foreach (var m in new[] { 1, 2, 5, 10 }) if (x <= m * p) return m * p * unit;
        return max;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // Makes the whole area hit-testable.
        var all = Series?.SelectMany(s => s.Points).ToList();
        if (all is null || all.Count < 2 || w < 80 || h < 50) { var t = Text(Loc.T("Collecting data…"), "NxMuted", 12); dc.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2)); return; }
        double max = NiceMax(Math.Max(all.Max(p => p.Value ?? 0), Unit == "ms" ? 10 : 8 * 1024), Unit);
        const double left = 64, bottom = 20, top = 8, right = 8;
        double pw = w - left - right, ph = h - top - bottom;
        DateTime t0 = all.Min(p => p.At), t1 = all.Max(p => p.At);
        double span = Math.Max((t1 - t0).TotalSeconds, 1);
        double X(DateTime t) => left + (t - t0).TotalSeconds / span * pw;
        double Y(double v) => top + ph - v / max * ph;

        var grid = new Pen(Ui.Brush("NxLine"), 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = Math.Round(Y(max * i / 4)) + 0.5;
            dc.DrawLine(grid, new Point(left, y), new Point(w - right, y));
            if (i % 2 == 0) { var t = Text(Format(max * i / 4), "NxMuted"); dc.DrawText(t, new Point(left - 8 - t.Width, y - t.Height / 2)); }
        }
        for (int i = 0; i <= 3; i++)
        {
            var at = t0.AddSeconds(span * i / 3);
            var t = Text(at.ToString(span > 86400 ? "MM-dd" : span > 7200 ? "HH:mm" : "HH:mm:ss", CultureInfo.InvariantCulture), "NxMuted");
            dc.DrawText(t, new Point(Math.Clamp(X(at) - t.Width / 2, left, w - right - t.Width), h - bottom + 4));
        }
        foreach (var s in Series!)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                bool open = false;
                foreach (var p in s.Points)
                {
                    if (p.Value is not { } v) { open = false; continue; }
                    var pt = new Point(X(p.At), Y(v));
                    if (open) c.LineTo(pt, true, true); else { c.BeginFigure(pt, false, false); open = true; }
                }
            }
            g.Freeze();
            dc.DrawGeometry(Shade(s.BrushKey), null, Ground(s, X, Y, top + ph));
            dc.DrawGeometry(null, new Pen(Ui.Brush(s.BrushKey), 2.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
        }
        if (_mouse is { } m && m.X >= left && m.X <= w - right) DrawReadout(dc, m, X, Y, w);
    }

    /// <summary>The colour of the line, fading down to the axis.</summary>
    static Brush Shade(string key)
    {
        var c = ((SolidColorBrush)Ui.Brush(key)).Color;
        var b = new LinearGradientBrush(Color.FromArgb(70, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
        b.Freeze();
        return b;
    }
    static StreamGeometry Ground(ChartSeries s, Func<DateTime, double> x, Func<double, double> y, double foot)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            double? last = null;
            foreach (var p in s.Points)
            {
                if (p.Value is not { } v) { if (last is { } end) c.LineTo(new Point(end, foot), false, false); last = null; continue; }
                double at = x(p.At);
                if (last is null) c.BeginFigure(new Point(at, foot), true, true);
                c.LineTo(new Point(at, y(v)), false, false);
                last = at;
            }
            if (last is { } e) c.LineTo(new Point(e, foot), false, false);
        }
        g.Freeze();
        return g;
    }

    void DrawReadout(DrawingContext dc, Point m, Func<DateTime, double> x, Func<double, double> y, double w)
    {
        var hits = Series!.Where(s => s.Points.Count > 0).Select(s => (S: s, P: s.Points.MinBy(p => Math.Abs(x(p.At) - m.X))!)).ToList();
        if (hits.Count == 0) return;
        double cx = Math.Round(x(hits[0].P.At)) + 0.5;
        dc.DrawLine(new Pen(Ui.Brush("NxMuted"), 1), new Point(cx, 8), new Point(cx, ActualHeight - 20));
        foreach (var (s, p) in hits) if (p.Value is { } v) dc.DrawEllipse(Ui.Brush(s.BrushKey), new Pen(Ui.Brush("NxCard"), 2), new Point(cx, y(v)), 5, 5);
        var head = Text(hits[0].P.At.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), "NxMuted");
        var rows = hits.Select(t => (t.S.BrushKey, V: Text(t.P.Value is { } v ? Format(v) : Loc.T("No answer"), "NxInk", 13, true), N: Text(t.S.Name, "NxMuted", 12))).ToList();
        double bw = Math.Max(head.Width, rows.Max(r => 22 + r.V.Width + 8 + r.N.Width)) + 24, bh = 14 + head.Height + rows.Count * 20 + 8;
        double bx = cx + 12 + bw > w ? cx - 12 - bw : cx + 12;
        dc.DrawRoundedRectangle(Ui.Brush("NxCard"), new Pen(Ui.Brush("NxLine"), 1), new Rect(bx, 10, bw, bh), 6, 6);
        dc.DrawText(head, new Point(bx + 12, 17));
        double ty = 20 + head.Height;
        foreach (var r in rows)
        {
            dc.DrawLine(new Pen(Ui.Brush(r.BrushKey), 2), new Point(bx + 12, ty + 9), new Point(bx + 26, ty + 9));
            dc.DrawText(r.V, new Point(bx + 34, ty)); dc.DrawText(r.N, new Point(bx + 42 + r.V.Width, ty + 1));
            ty += 20;
        }
    }
}
