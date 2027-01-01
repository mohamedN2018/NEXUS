using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>One month with its days. Days that are missing were not recorded.</summary>
public sealed record MonthData(DateOnly First, IReadOnlyDictionary<DateOnly, UsageDay> Days, DateOnly Today);

/// <summary>A calendar sheet. The more data a day used, the stronger is its colour.</summary>
public sealed class MonthMap : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(MonthData), typeof(MonthMap), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public MonthData? Data { get => (MonthData?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public static readonly DependencyProperty OpenProperty = DependencyProperty.Register(nameof(Open), typeof(ICommand), typeof(MonthMap));
    /// <summary>Gets the day that was clicked.</summary>
    public ICommand? Open { get => (ICommand?)GetValue(OpenProperty); set => SetValue(OpenProperty, value); }
    Point? _mouse;
    const double Head = 22;

    public MonthMap()
    {
        FlowDirection = FlowDirection.LeftToRight; // Drawn by hand. The first day of the week stands on the right in Arabic.
        MouseMove += (_, e) => { _mouse = e.GetPosition(this); Cursor = At(_mouse.Value) is { } d && Data!.Days.TryGetValue(d, out var x) && !x.Imported ? Cursors.Hand : null; InvalidateVisual(); };
        MouseLeave += (_, _) => { _mouse = null; InvalidateVisual(); };
        MouseLeftButtonUp += (_, e) => { if (At(e.GetPosition(this)) is { } d && Data!.Days.TryGetValue(d, out var x) && !x.Imported) Open?.Execute(d); };
    }

    /// <summary>The week begins on Saturday, like the weeks of this page.</summary>
    static int Column(DateOnly d) => ((int)d.DayOfWeek + 1) % 7;
    static int Lead(MonthData m) => Column(m.First);
    static int Rows(MonthData m) => (Lead(m) + DateTime.DaysInMonth(m.First.Year, m.First.Month) + 6) / 7;
    Rect Cell(MonthData m, DateOnly d)
    {
        double w = ActualWidth / 7, h = (ActualHeight - Head) / Rows(m);
        int column = Column(d), row = (Lead(m) + d.Day - 1) / 7;
        if (Loc.IsArabic) column = 6 - column;
        return new Rect(column * w + 2, Head + row * h + 2, Math.Max(1, w - 4), Math.Max(1, h - 4));
    }
    DateOnly? At(Point p) => Data is not { } m || ActualWidth < 100 ? null : Enumerable.Range(0, DateTime.DaysInMonth(m.First.Year, m.First.Month)).Select(i => (DateOnly?)m.First.AddDays(i)).FirstOrDefault(d => Cell(m, d!.Value).Contains(p));

    FormattedText Text(string s, string brush, double size = 11, bool bold = false) => TimeChart.Text(this, s, brush, size, bold);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (Data is not { } m || w < 100 || h < 100) return;
        var names = CultureInfo.GetCultureInfo(Loc.IsArabic ? "ar-EG" : "en-US").DateTimeFormat;
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)((i + 6) % 7);
            var t = Text(w < 560 ? names.GetAbbreviatedDayName(day) : names.GetDayName(day), "NxMuted");
            dc.DrawText(t, new Point((Loc.IsArabic ? 6 - i : i) * w / 7 + (w / 7 - t.Width) / 2, 2));
        }
        double max = Math.Max(1, m.Days.Values.Select(d => (double)d.Down + d.Up).DefaultIfEmpty().Max());
        var full = ((SolidColorBrush)Ui.Brush("NxDown")).Color;
        var line = new Pen(Ui.Brush("NxLine"), 1);
        DateOnly? hit = _mouse is { } p ? At(p) : null;
        for (int i = 0; i < DateTime.DaysInMonth(m.First.Year, m.First.Month); i++)
        {
            var d = m.First.AddDays(i);
            var r = Cell(m, d);
            bool known = m.Days.TryGetValue(d, out var x);
            // The root keeps small days apart from each other when one day was very large.
            var ground = known ? new SolidColorBrush(Color.FromArgb((byte)(16 + 94 * Math.Sqrt((x!.Down + (double)x.Up) / max)), full.R, full.G, full.B)) : null;
            dc.DrawRoundedRectangle(ground, d == m.Today ? new Pen(Ui.Brush("NxInk"), 2) : d == hit ? new Pen(Ui.Brush("NxMuted"), 1) : line, r, 5, 5);
            dc.DrawText(Text(d.Day.ToString(CultureInfo.InvariantCulture), known ? "NxInk" : "NxMuted", 11, d == m.Today), new Point(r.X + 7, r.Y + 4));
            if (!known) continue;
            if (x!.Imported) dc.DrawEllipse(Ui.Brush("NxUp"), null, new Point(r.Right - 9, r.Y + 11), 3, 3);
            var total = Text(Ui.Bytes(x.Down + x.Up).Trim(Loc.LeftToRight), "NxInk", 12, true);
            if (total.Width > r.Width - 8) total = Text(Ui.Bytes(x.Down + x.Up).Trim(Loc.LeftToRight), "NxInk", 9.5);
            if (r.Height > 34 && total.Width <= r.Width) dc.DrawText(total, new Point(r.X + (r.Width - total.Width) / 2, r.Bottom - total.Height - 4));
        }
        if (hit is { } day2) Readout(dc, m, day2, w, h);
    }

    void Readout(DrawingContext dc, MonthData m, DateOnly day, double w, double h)
    {
        bool known = m.Days.TryGetValue(day, out var x);
        List<FormattedText> lines = [Text(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "NxMuted")];
        if (!known) lines.Add(Text(Loc.T("Not recorded"), "NxInk", 12.5));
        else
        {
            lines.Add(Text("↓ " + Ui.Bytes(x!.Down).Trim(Loc.LeftToRight) + "    ↑ " + Ui.Bytes(x.Up).Trim(Loc.LeftToRight), "NxInk", 13, true));
            if (x.Imported) lines.Add(Text(Loc.T("Imported. It counts the whole adapter, with the local network."), "NxMuted", 11.5));
        }
        var c = Cell(m, day);
        double bw = lines.Max(l => l.Width) + 24, bh = lines.Sum(l => l.Height + 3) + 16, bx = Math.Clamp(c.X + c.Width / 2 - bw / 2, 0, Math.Max(0, w - bw)), by = c.Y - bh - 4 >= 0 ? c.Y - bh - 4 : Math.Min(c.Bottom + 4, h - bh);
        dc.DrawRoundedRectangle(Ui.Brush("NxCard"), new Pen(Ui.Brush("NxLine"), 1), new Rect(bx, by, bw, bh), 6, 6);
        double y = by + 9;
        foreach (var l in lines) { dc.DrawText(l, new Point(bx + 12, y)); y += l.Height + 3; }
    }
}
