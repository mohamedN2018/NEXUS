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
        // As wide as the information beside the live speed needs, where the screen has the room.
        var screen = SystemParameters.WorkArea;
        (Width, Height) = (Math.Max(Width, Math.Min(1440 * vm.Zoom / 100.0, screen.Width * 0.9)), Math.Max(Height, Math.Min(900 * vm.Zoom / 100.0, screen.Height * 0.9)));
        SourceInitialized += (_, _) => Theme.Frame(this, Theme.IsLight);
        IsVisibleChanged += (_, _) => vm.Visible = IsVisible && WindowState != WindowState.Minimized;
        SizeChanged += (_, _) => Fit();
        PreviewMouseWheel += (_, e) => { if (Keyboard.Modifiers != ModifierKeys.Control || e.Delta == 0) return; (e.Delta > 0 ? vm.LargerCommand : vm.SmallerCommand).Execute(null); e.Handled = true; };
        // While a question is open, the page behind it does not get the keyboard. Afterwards the keyboard returns to where it was.
        IInputElement? before = null;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellVm.Zoom)) Fit();
            if (e.PropertyName == nameof(ShellVm.Current) && SystemParameters.ClientAreaAnimation && Theme.Motion) PageHost.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(130)));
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

    /// <summary>The chosen size, but never so large that the pages have less room than in the smallest window.</summary>
    void Fit()
    {
        double z = Math.Min(_vm.Zoom / 100.0, Math.Max(1, Math.Min(ActualWidth / MinWidth, ActualHeight / MinHeight)));
        Scaled.LayoutTransform = z == 1 ? Transform.Identity : new ScaleTransform(z, z);
        (_vm.Small, _vm.Low, _vm.Wide) = (ActualWidth / z < 1080, ActualHeight / z < 720, ActualWidth / z >= 1400);
    }

    static MainWindow()
    {
        EventManager.RegisterClassHandler(typeof(DataGrid), PreviewMouseWheelEvent, new MouseWheelEventHandler(Wheel));
        // Tips and menus are windows of their own and do not take the size of the text from the page, as lists that drop down do.
        EventManager.RegisterClassHandler(typeof(ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, new RoutedEventHandler((s, _) => Follow((ToolTip)s, ((ToolTip)s).PlacementTarget)));
        EventManager.RegisterClassHandler(typeof(ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => Follow((ContextMenu)s, ((ContextMenu)s).PlacementTarget)));
    }

    static void Follow(FrameworkElement popup, UIElement? owner)
    {
        if (owner is not null && GetWindow(owner) is MainWindow w) popup.LayoutTransform = w.Scaled.LayoutTransform;
    }

    // A table that shows all its rows must not swallow the wheel; the page behind it should scroll.
    static void Wheel(object s, MouseWheelEventArgs e)
    {
        var grid = (DataGrid)s;
        DependencyObject? child = grid;
        while (child is not null and not ScrollViewer) child = VisualTreeHelper.GetChildrenCount(child) > 0 ? VisualTreeHelper.GetChild(child, 0) : null;
        if (child is ScrollViewer { ScrollableHeight: > 0 } || VisualTreeHelper.GetParent(grid) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = grid });
    }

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
