using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.App;

/// <summary>One column. Known is false for time without any record, which is not the same as zero.</summary>
public sealed record BarItem(string Label, string Title, double Down, double Up, bool Known = true);

/// <summary>Stacked columns for amounts per hour or day, with a readout under the pointer.</summary>
public sealed class BarChart : FrameworkElement
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<BarItem>), typeof(BarChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<BarItem>? Items { get => (IReadOnlyList<BarItem>?)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    double? _mouse;

    public BarChart()
    {
        FlowDirection = FlowDirection.LeftToRight; // Time runs left to right in both languages.
        MouseMove += (_, e) => { _mouse = e.GetPosition(this).X; InvalidateVisual(); };
        MouseLeave += (_, _) => { _mouse = null; InvalidateVisual(); };
    }

    FormattedText Text(string s, string brush, double size = 11, bool bold = false) => TimeChart.Text(this, s, brush, size, bold);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (Items is not { Count: > 0 } items || w < 120 || h < 60) return;
        if (!items.Any(i => i.Down + i.Up > 0)) { var t = Text(Loc.T("No internet traffic was recorded in this period."), "NxMuted", 12); dc.DrawText(t, new Point((w - t.Width) / 2, (h - t.Height) / 2)); return; }
        const double left = 64, bottom = 20, top = 8, right = 8;
        double pw = w - left - right, ph = h - top - bottom, max = TimeChart.NiceMax(items.Max(i => i.Down + i.Up), "bytes"), slot = pw / items.Count;
        double bar = Math.Clamp(slot * 0.62, 2, 26);
        double Y(double v) => top + ph - v / max * ph;

        var grid = new Pen(Ui.Brush("NxLine"), 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = Math.Round(Y(max * i / 4)) + 0.5;
            dc.DrawLine(grid, new Point(left, y), new Point(w - right, y));
            if (i % 2 == 0) { var t = Text(Ui.Bytes(max * i / 4), "NxMuted"); dc.DrawText(t, new Point(left - 8 - t.Width, y - t.Height / 2)); }
        }
        int every = Math.Max(1, (int)Math.Ceiling(items.Max(i => Text(i.Label, "NxMuted").Width + 10) / slot)), hit = _mouse is { } m && m >= left && m < w - right ? (int)((m - left) / slot) : -1;
        if (hit >= items.Count) hit = -1;
        for (int i = 0; i < items.Count; i++)
        {
            double cx = left + slot * (i + 0.5), x = cx - bar / 2, d = items[i].Down / max * ph, u = items[i].Up / max * ph, foot = top + ph;
            if (i == hit) dc.DrawRectangle(Ui.Brush("NxSel"), null, new Rect(left + slot * i, top, slot, ph));
            if (d > 0) Column(dc, "NxDown", x, foot - Math.Max(d, 1), bar, Math.Max(d, 1), u <= 0);
            if (u > 0) Column(dc, "NxUp", x, foot - d - u - (d > 0 ? 2 : 0), bar, Math.Max(u, 1), true); // A small gap keeps both parts apart without an outline.
            if (i % every == 0) { var t = Text(items[i].Label, "NxMuted"); dc.DrawText(t, new Point(Math.Clamp(cx - t.Width / 2, left, w - right - t.Width), h - bottom + 4)); }
        }
        if (hit >= 0) Readout(dc, items[hit], left + slot * (hit + 1) + 6, left + slot * hit - 6, w);
    }

    static void Column(DrawingContext dc, string brush, double x, double y, double w, double h, bool roundTop)
    {
        double r = roundTop ? Math.Min(Math.Min(4, w / 2), h) : 0;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(x, y + h), true, true);
            c.LineTo(new Point(x, y + r), false, false);
            if (r > 0) c.ArcTo(new Point(x + r, y), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(x + w - r, y), false, false);
            if (r > 0) c.ArcTo(new Point(x + w, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(x + w, y + h), false, false);
        }
        g.Freeze();
        dc.DrawGeometry(Ui.Brush(brush), null, g);
    }

    void Readout(DrawingContext dc, BarItem i, double after, double before, double w)
    {
        var head = Text(i.Title, "NxMuted");
        List<(string? Brush, FormattedText Value, FormattedText Name)> rows = i.Known
            ? [("NxDown", Text(Ui.Bytes(i.Down), "NxInk", 13, true), Text(Loc.T("Download"), "NxMuted", 12)), ("NxUp", Text(Ui.Bytes(i.Up), "NxInk", 13, true), Text(Loc.T("Upload"), "NxMuted", 12))]
            : [(null, Text(Loc.T("Not recorded"), "NxInk", 13), Text("", "NxMuted", 12))];
        double bw = Math.Max(head.Width, rows.Max(r => 30 + r.Value.Width + r.Name.Width)) + 24, bh = 22 + head.Height + rows.Count * 20, bx = after + bw > w ? before - bw : after, ty = 20 + head.Height;
        dc.DrawRoundedRectangle(Ui.Brush("NxCard"), new Pen(Ui.Brush("NxLine"), 1), new Rect(bx, 10, bw, bh), 6, 6);
        dc.DrawText(head, new Point(bx + 12, 17));
        foreach (var (brush, value, name) in rows)
        {
            if (brush is not null) dc.DrawRectangle(Ui.Brush(brush), null, new Rect(bx + 12, ty + 5, 9, 9));
            dc.DrawText(value, new Point(bx + 12 + (brush is null ? 0 : 16), ty));
            dc.DrawText(name, new Point(bx + 36 + value.Width, ty + 1));
            ty += 20;
        }
    }
}
