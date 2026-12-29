using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Nexus.App;

/// <summary>The small window with one question. It never takes the keyboard from what the user is doing.</summary>
public partial class AskWindow : Window
{
    readonly AskVm _vm;
    bool _end;
    readonly Func<double> _zoom;
    /// <param name="zoom">The size that the user chose for the main window, 1 for normal.</param>
    public AskWindow(AskVm vm, Func<double>? zoom = null)
    {
        InitializeComponent();
        FlowDirection = Loc.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        DataContext = _vm = vm;
        SourceInitialized += (_, _) => { int round = 2; _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4); }; // Round corners, as for messages of Windows 11.
        _zoom = zoom ?? (() => 1);
        SizeChanged += (_, _) => Place();
        Resize();
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    void Resize()
    {
        double z = Math.Min(_zoom(), Math.Max(1, SystemParameters.WorkArea.Height / 620)); // Its buttons must stay on the screen.
        ((FrameworkElement)Content).LayoutTransform = new System.Windows.Media.ScaleTransform(z, z);
        Width = 430 * z;
    }

    /// <summary>The corner beside the clock.</summary>
    void Place() { if (Left < -10_000) return; var a = SystemParameters.WorkArea; (Left, Top) = (Loc.IsArabic && System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? a.Left + 12 : a.Right - ActualWidth - 12, a.Bottom - ActualHeight - 12); }

    /// <summary>Shows or hides itself by whether there is a question and the screen is free for one.</summary>
    public void Follow()
    {
        bool show = _vm.Wanted && (IsVisible || !AskVm.FullScreen);
        if (show == IsVisible) return;
        if (show) { Resize(); Show(); Place(); } else Hide();
    }
    public void End() { _end = true; Close(); }
    /// <summary>Alt+F4 means "later", not "no more questions".</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { if (!_end) { e.Cancel = true; _vm.LaterCommand.Execute(null); Follow(); } base.OnClosing(e); }
}
