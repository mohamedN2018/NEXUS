using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Nexus.App;

/// <summary>The small window with one question. It never takes the keyboard from what the user is doing.</summary>
public partial class AskWindow : Window
{
    readonly AskVm _vm;
    bool _end;
    public AskWindow(AskVm vm)
    {
        InitializeComponent();
        FlowDirection = Loc.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        DataContext = _vm = vm;
        SourceInitialized += (_, _) => { int round = 2; _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4); }; // Round corners, as for messages of Windows 11.
        SizeChanged += (_, _) => Place();
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>The corner beside the clock.</summary>
    void Place() { if (Left < -10_000) return; var a = SystemParameters.WorkArea; (Left, Top) = (Loc.IsArabic && System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? a.Left + 12 : a.Right - ActualWidth - 12, a.Bottom - ActualHeight - 12); }

    /// <summary>Shows or hides itself by whether there is a question and the screen is free for one.</summary>
    public void Follow()
    {
        bool show = _vm.Wanted && (IsVisible || !AskVm.FullScreen);
        if (show == IsVisible) return;
        if (show) { Show(); Place(); } else Hide();
    }
    public void End() { _end = true; Close(); }
    /// <summary>Alt+F4 means "later", not "no more questions".</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e) { if (!_end) { e.Cancel = true; _vm.LaterCommand.Execute(null); Follow(); } base.OnClosing(e); }
}
