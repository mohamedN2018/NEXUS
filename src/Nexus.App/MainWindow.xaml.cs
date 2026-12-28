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
        SourceInitialized += (_, _) => Theme.Frame(this, Theme.IsLight);
        IsVisibleChanged += (_, _) => vm.Visible = IsVisible && WindowState != WindowState.Minimized;
        SizeChanged += (_, _) => (vm.Small, vm.Low) = (ActualWidth < 1080, ActualHeight < 720);
        // While a question is open, the page behind it does not get the keyboard. Afterwards the keyboard returns to where it was.
        IInputElement? before = null;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellVm.Current) && SystemParameters.ClientAreaAnimation && Theme.Mica) PageHost.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(130)));
            // When the tabs change, the list already has the open page as its selected item but at no position, and marks nothing.
            if (e.PropertyName == nameof(ShellVm.Section)) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => Tabs.SelectedIndex = vm.Section.Pages.ToList().IndexOf(vm.Current));
            if (e.PropertyName != nameof(ShellVm.Dialog)) return;
            if (vm.Dialog is not null) before ??= Keyboard.FocusedElement; else { if (before is UIElement { IsVisible: true } b) b.Focus(); before = null; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (vm.Dialog is { } d) d.No(); else if (vm.HelpOpen) vm.HelpOpen = false; else return;
            e.Handled = true;
        };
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

    /// <summary>Draws everything again after the colours changed. What was typed, opened or asked lives in the view models and stays.</summary>
    public void Repaint()
    {
        Theme.Frame(this, Theme.IsLight);
        DataContext = null;
        DataContext = _vm;
        Tabs.SelectedIndex = _vm.Section.Pages.ToList().IndexOf(_vm.Current);
    }

    public void ForceClose() { _force = true; Close(); }

    // Closing hides to the tray, because alerts need the app to keep running. "Exit" is in the tray menu.
    protected override void OnClosing(CancelEventArgs e) { if (!_force) { e.Cancel = true; Hide(); } base.OnClosing(e); }
}
