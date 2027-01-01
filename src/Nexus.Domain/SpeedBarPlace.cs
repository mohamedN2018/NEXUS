namespace Nexus.Domain;

/// <summary>A part of the taskbar, from left to right, in pixels of the taskbar.</summary>
public readonly record struct BarSpan(int Left, int Right)
{
    public int Width => Right - Left;
    public bool Meets(BarSpan o) => Left < o.Right && o.Left < Right;
}

/// <summary>Where the speed goes on the taskbar.</summary>
public static class SpeedBarPlace
{
    /// <param name="tray">The corner with the clock. It is on the left in a Windows that is written from right to left.</param>
    /// <param name="buttons">Start and the program buttons. Null when they are not known.</param>
    /// <param name="besideStart">On the other side of the program buttons instead of beside the clock.</param>
    /// <param name="offset">Moved by the user, to the right when positive.</param>
    /// <returns>The left edge, and whether program buttons are covered there.</returns>
    public static (int X, bool Covers) Find(int width, int taskbar, BarSpan tray, BarSpan? buttons, bool besideStart, int offset, int gap)
    {
        bool clockRight = tray.Left + tray.Right >= taskbar;
        int x = clockRight ? tray.Left - gap - width : tray.Right + gap;
        // With the buttons at the edge there is no room behind them, so the place beside the clock stays.
        if (besideStart && buttons is { Width: > 0 } b)
        {
            int other = clockRight ? b.Left - gap - width : b.Right + gap;
            if (other >= 0 && other + width <= taskbar) x = other;
        }
        x = Math.Clamp(x + offset, 0, Math.Max(0, taskbar - width));
        return (x, buttons is { Width: > 0 } c && c.Meets(new BarSpan(x, x + width)));
    }

    /// <summary>Other programs also put a window beside the clock. The speed goes next to them, not over them.</summary>
    public static BarSpan Widen(BarSpan tray, int taskbar, IEnumerable<BarSpan> others, int near)
    {
        bool clockRight = tray.Left + tray.Right >= taskbar;
        foreach (var o in clockRight ? others.OrderByDescending(o => o.Right) : others.OrderBy(o => o.Left))
        {
            if (o.Width <= 0 || o.Width > taskbar / 3) continue;
            if (clockRight && o.Left < tray.Left && o.Right >= tray.Left - near) tray = tray with { Left = o.Left };
            else if (!clockRight && o.Right > tray.Right && o.Left <= tray.Right + near) tray = tray with { Right = o.Right };
        }
        return tray;
    }
}
