using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Nexus.App.SpeedBar;

/// <summary>Small windows that stay in front and never take the keyboard.</summary>
public abstract class QuietWindow : Window
{
    protected QuietWindow()
    {
        (WindowStyle, ResizeMode, AllowsTransparency, Background, ShowInTaskbar, ShowActivated, Topmost) = (WindowStyle.None, ResizeMode.NoResize, true, Brushes.Transparent, false, false, true);
        (SizeToContent, WindowStartupLocation, Title) = (SizeToContent.WidthAndHeight, WindowStartupLocation.Manual, "NEXUS");
        SourceInitialized += (_, _) => Bits(0x08000080, true); // No activation, and not in Alt+Tab.
    }
    protected IntPtr Handle => new WindowInteropHelper(this).Handle;
    protected void Bits(int bits, bool on)
    {
        if (Handle == IntPtr.Zero) return;
        int now = GetWindowLong(Handle, -20), next = on ? now | bits : now & ~bits;
        if (next != now) _ = SetWindowLong(Handle, -20, next);
    }
    protected void Place(int x, int y) => SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr w, int what);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr w, int what, int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int width, int height, uint flags);
}

/// <summary>The speed in a small window that can stand anywhere.</summary>
public sealed class FloatingWindow : QuietWindow
{
    readonly SpeedBarView _view = new() { OnTaskbar = false };
    SpeedBarPrefs _prefs = new();
    bool _closing;
    public event Action? Opened, MenuWanted;
    public event Action<double, double>? Moved;
    public event Action<Rect?>? Hovered;

    public FloatingWindow()
    {
        var ground = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(4, 3, 4, 3), Child = _view };
        ground.SetResourceReference(Border.BackgroundProperty, "NxCard");
        ground.SetResourceReference(Border.BorderBrushProperty, "NxLine");
        Content = ground;
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { Opened?.Invoke(); return; }
            if (_prefs.Locked || e.ButtonState != MouseButtonState.Pressed) return;
            Hovered?.Invoke(null);
            double x = Left, y = Top;
            DragMove();
            if (Left != x || Top != y) Moved?.Invoke(Left, Top);
        };
        MouseRightButtonUp += (_, _) => { Hovered?.Invoke(null); MenuWanted?.Invoke(); };
        MouseEnter += (_, _) => { var a = PointToScreen(new Point(0, 0)); var b = PointToScreen(new Point(ActualWidth, ActualHeight)); Hovered?.Invoke(new Rect(a, b)); };
        MouseLeave += (_, _) => Hovered?.Invoke(null);
        Loaded += (_, _) => Stand();
    }

    /// <summary>The colour of the text when the user chose none: the one of the window.</summary>
    public static Color Ink => ((SolidColorBrush)Ui.Brush("NxInk")).Color;

    public void Update(BarFrame frame, SpeedBarPrefs prefs)
    {
        _view.Frame = frame;
        bool stand = IsLoaded && (prefs.X, prefs.Y) != (_prefs.X, _prefs.Y);
        _prefs = prefs;
        Opacity = prefs.Opacity / 100.0;
        Bits(0x20, prefs.ClickThrough); // The mouse goes through to what is below.
        if (stand) Stand();
    }

    /// <summary>Where it was left, as long as that is still on a screen. At first above the clock.</summary>
    void Stand()
    {
        if (Left < -10_000) return; // Tests keep it out of sight.
        var work = SystemParameters.WorkArea;
        double x = _prefs.X ?? work.Right - ActualWidth - 16, y = _prefs.Y ?? work.Bottom - ActualHeight - 16;
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
        Left = Math.Clamp(x, left, Math.Max(left, left + SystemParameters.VirtualScreenWidth - ActualWidth));
        Top = Math.Clamp(y, top, Math.Max(top, top + SystemParameters.VirtualScreenHeight - ActualHeight));
    }
    public void Return() { if (IsLoaded) Stand(); }

    public void End() { _closing = true; Close(); }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { if (!_closing) e.Cancel = true; base.OnClosing(e); }
}

/// <summary>More about the speed, while the mouse is over it.</summary>
public sealed class SpeedTip : QuietWindow
{
    readonly Grid _rows = new();
    public SpeedTip()
    {
        var ground = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10, 14, 11), Child = _rows };
        ground.SetResourceReference(Border.BackgroundProperty, "NxCard");
        ground.SetResourceReference(Border.BorderBrushProperty, "NxLine");
        Content = ground;
        IsHitTestVisible = false;
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
    }

    public void Fill(IReadOnlyList<(string Name, string Value)> lines)
    {
        FlowDirection = Loc.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _rows.Children.Clear();
        _rows.RowDefinitions.Clear();
        foreach (var (name, value) in lines)
        {
            int row = _rows.RowDefinitions.Count;
            _rows.RowDefinitions.Add(new RowDefinition());
            void Add(string text, string brush, int column, Thickness space)
            {
                var t = new TextBlock { Text = text, FontSize = 12.5, Margin = space, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI") };
                t.SetResourceReference(TextBlock.ForegroundProperty, brush);
                Grid.SetRow(t, row);
                Grid.SetColumn(t, column);
                if (value.Length == 0) Grid.SetColumnSpan(t, 2);
                _rows.Children.Add(t);
            }
            Add(name, value.Length == 0 ? "NxInk" : "NxMuted", 0, new Thickness(0, 2, 18, 2));
            if (value.Length > 0) Add(value, "NxInk", 1, new Thickness(0, 2, 0, 2));
        }
    }

    /// <summary>Above the speed, or below it at the upper edge of the screen. The place is given in pixels.</summary>
    public void ShowAt(Rect over)
    {
        if (!IsVisible) { (Left, Top) = (-9000, -9000); Show(); }
        UpdateLayout();
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(over.Left + over.Width / 2), (int)(over.Top + over.Height / 2))).Bounds;
        for (int i = 0; i < 2; i++) // The first move can bring it to a screen with another scale.
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale);
            int x = (int)Math.Clamp(over.Left + over.Width / 2 - w / 2.0, screen.Left + 8, Math.Max(screen.Left + 8, screen.Right - w - 8));
            int y = (int)(over.Top - h - 8 >= screen.Top ? over.Top - h - 8 : over.Bottom + 8);
            Place(x, y);
        }
    }
}
