using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nexus.App;

public partial class MainWindow : Window
{
    bool _force;
    readonly ShellVm _vm;

    public MainWindow(ShellVm vm)
    {
        InitializeComponent();
        FlowDirection = Loc.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        DataContext = _vm = vm;
        IsVisibleChanged += (_, _) => vm.Visible = IsVisible && WindowState != WindowState.Minimized;
        StateChanged += (_, _) => vm.Visible = IsVisible && WindowState != WindowState.Minimized;
    }

    // A table that shows all its rows must not swallow the wheel; the page behind it should scroll.
    static MainWindow() => EventManager.RegisterClassHandler(typeof(DataGrid), PreviewMouseWheelEvent, new MouseWheelEventHandler((s, e) =>
    {
        var grid = (DataGrid)s;
        DependencyObject? child = grid;
        while (child is not null and not ScrollViewer) child = VisualTreeHelper.GetChildrenCount(child) > 0 ? VisualTreeHelper.GetChild(child, 0) : null;
        if (child is ScrollViewer { ScrollableHeight: > 0 } || VisualTreeHelper.GetParent(grid) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = grid });
    }));

    public void ForceClose() { _force = true; Close(); }

    // Closing hides to the tray, because alerts need the app to keep running. "Exit" is in the tray menu.
    protected override void OnClosing(CancelEventArgs e) { if (!_force) { e.Cancel = true; Hide(); } base.OnClosing(e); }
}
