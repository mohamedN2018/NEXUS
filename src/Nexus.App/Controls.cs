using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nexus.App;

/// <summary>Tiles of equal width that use the whole row. The number of columns follows from the width, so nothing is cut in a small window.</summary>
public sealed class TilePanel : Panel
{
    public static readonly DependencyProperty MinTileProperty = DependencyProperty.Register(nameof(MinTile), typeof(double), typeof(TilePanel), new FrameworkPropertyMetadata(190d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(nameof(MaxColumns), typeof(int), typeof(TilePanel), new FrameworkPropertyMetadata(8, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double MinTile { get => (double)GetValue(MinTileProperty); set => SetValue(MinTileProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    List<UIElement> Shown => [.. InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed)];
    int Columns(double width, int count)
    {
        if (double.IsInfinity(width)) return Math.Max(1, Math.Min(count, MaxColumns));
        int n = Math.Clamp((int)(width / MinTile), 1, Math.Max(1, Math.Min(count, MaxColumns)));
        // A last row with a single tile looks lost; one column less often fills the rows.
        while (n > 2 && count > n && count % n == 1) n--;
        return n;
    }
    protected override Size MeasureOverride(Size available)
    {
        var items = Shown;
        foreach (UIElement c in InternalChildren) if (c.Visibility == Visibility.Collapsed) c.Measure(default);
        if (items.Count == 0) return default;
        int n = Columns(available.Width, items.Count);
        double w = double.IsInfinity(available.Width) ? MinTile : available.Width / n, height = 0;
        foreach (var row in items.Chunk(n)) { foreach (var c in row) c.Measure(new Size(w, double.PositiveInfinity)); height += row.Max(c => c.DesiredSize.Height); }
        return new Size(w * n, height);
    }
    protected override Size ArrangeOverride(Size size)
    {
        var items = Shown;
        if (items.Count == 0) return size;
        int n = Columns(size.Width, items.Count);
        double w = size.Width / n, y = 0;
        foreach (var row in items.Chunk(n))
        {
            double h = row.Max(c => c.DesiredSize.Height);
            for (int i = 0; i < row.Length; i++) row[i].Arrange(new Rect(i * w, y, w, h));
            y += h;
        }
        return size;
    }
}

/// <summary>
/// What every table of NEXUS does: headings are never cut, less important columns make room in a narrow window, a right
/// click on the headings chooses the columns, and an empty table says why it is empty.
/// </summary>
public static class Table
{
    /// <summary>Columns with a higher number disappear first. Zero stays always.</summary>
    public static readonly DependencyProperty DropProperty = DependencyProperty.RegisterAttached("Drop", typeof(int), typeof(Table), new PropertyMetadata(0));
    public static int GetDrop(DependencyObject o) => (int)o.GetValue(DropProperty);
    public static void SetDrop(DependencyObject o, int v) => o.SetValue(DropProperty, v);

    public static readonly DependencyProperty EmptyProperty = DependencyProperty.RegisterAttached("Empty", typeof(string), typeof(Table), new PropertyMetadata(null, (o, _) => { if (o is DataGrid { IsLoaded: true } g) Refresh(g); }));
    public static string? GetEmpty(DependencyObject o) => (string?)o.GetValue(EmptyProperty);
    public static void SetEmpty(DependencyObject o, string? v) => o.SetValue(EmptyProperty, v);

    public static readonly DependencyProperty SmartProperty = DependencyProperty.RegisterAttached("Smart", typeof(bool), typeof(Table), new PropertyMetadata(false, (o, e) => { if (o is DataGrid g && e.NewValue is true) Attach(g); }));
    public static bool GetSmart(DependencyObject o) => (bool)o.GetValue(SmartProperty);
    public static void SetSmart(DependencyObject o, bool v) => o.SetValue(SmartProperty, v);

    /// <summary>The keyboard is in a field of the table, so its rows should keep their places.</summary>
    public static readonly DependencyProperty TypingProperty = DependencyProperty.RegisterAttached("Typing", typeof(bool), typeof(Table), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public static bool GetTyping(DependencyObject o) => (bool)o.GetValue(TypingProperty);
    public static void SetTyping(DependencyObject o, bool v) => o.SetValue(TypingProperty, v);

    /// <summary>For a table that its page sorts itself: the SortMemberPath of a column, then + or -. The heading shows the arrow.</summary>
    public static readonly DependencyProperty SortedByProperty = DependencyProperty.RegisterAttached("SortedBy", typeof(string), typeof(Table), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (o, _) => { if (o is DataGrid g) Arrows(g); }));
    public static string? GetSortedBy(DependencyObject o) => (string?)o.GetValue(SortedByProperty);
    public static void SetSortedBy(DependencyObject o, string? v) => o.SetValue(SortedByProperty, v);
    static void Arrows(DataGrid g)
    {
        if (GetSortedBy(g) is not { Length: > 1 } by) return;
        foreach (var c in g.Columns) c.SortDirection = c.SortMemberPath == by[..^1] ? by[^1] == '-' ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending : null;
    }
    static void Sort(DataGrid g, DataGridSortingEventArgs e)
    {
        if (GetSortedBy(g) is null) return;
        e.Handled = true;
        bool falling = e.Column.SortDirection is { } now ? now == System.ComponentModel.ListSortDirection.Ascending : e.Column.SortMemberPath != "Name"; // Names begin with A, numbers with the largest.
        g.SetCurrentValue(SortedByProperty, e.Column.SortMemberPath + (falling ? '-' : '+'));
    }

    /// <summary>What the user chose for a column by hand. It wins over the width of the window.</summary>
    static readonly DependencyProperty ChoiceProperty = DependencyProperty.RegisterAttached("Choice", typeof(bool?), typeof(Table), new PropertyMetadata(null));
    static readonly DependencyProperty NoteProperty = DependencyProperty.RegisterAttached("Note", typeof(EmptyNote), typeof(Table), new PropertyMetadata(null));

    static void Attach(DataGrid g)
    {
        g.Loaded += (_, _) => { Headings(g); Fit(g); Refresh(g); Arrows(g); };
        g.Sorting += (_, e) => Sort(g, e);
        g.SizeChanged += (_, e) => { if (e.WidthChanged) Fit(g); };
        g.GotKeyboardFocus += (_, e) => g.SetCurrentValue(TypingProperty, e.NewFocus is TextBoxBase or ComboBox or ComboBoxItem);
        g.LostKeyboardFocus += (_, _) => { if (!g.IsKeyboardFocusWithin) g.SetCurrentValue(TypingProperty, false); };
        ((System.Collections.Specialized.INotifyCollectionChanged)g.Items).CollectionChanged += (_, _) => { if (g.IsLoaded && g.Items.Count == 0 != g.GetValue(NoteProperty) is not null) Refresh(g); };
        g.IsVisibleChanged += (_, _) => { if (g.IsLoaded) Refresh(g); };
        g.ContextMenuOpening += (_, e) =>
        {
            for (var p = e.OriginalSource as DependencyObject; p is not null and not DataGrid; p = p is Visual ? VisualTreeHelper.GetParent(p) : null)
                if (p is DataGridColumnHeadersPresenter or DataGridColumnHeader) { Menu(g).IsOpen = true; break; }
            e.Handled = true;
        };
        g.ContextMenu = new ContextMenu();
    }

    /// <summary>A column is at least as wide as its heading, in every language.</summary>
    static void Headings(DataGrid g)
    {
        foreach (var c in g.Columns)
            if (c.Header is string { Length: > 0 } text)
                c.MinWidth = Math.Max(c.MinWidth, Math.Ceiling(TimeChart.Text(g, text, "NxInk", 13, true).WidthIncludingTrailingWhitespace) + 26);
    }

    static double Need(DataGridColumn c) => Math.Max(c.MinWidth, c.Width.IsAbsolute ? c.Width.Value : c.MinWidth);

    static void Widen(DataGrid g)
    {
        foreach (var c in g.Columns.Where(c => c.Visibility == Visibility.Visible && c.Width.IsAbsolute && c.ActualWidth < c.Width.Value - 1).ToList())
        {
            double width = c.Width.Value;
            c.Width = DataGridLength.Auto;
            c.Width = new DataGridLength(width);
        }
    }

    static void Fit(DataGrid g)
    {
        double room = g.ActualWidth - g.Padding.Left - g.Padding.Right - 4;
        if (room < 50) return;
        var shown = g.Columns.Where(c => c.GetValue(ChoiceProperty) is not false).ToList();
        foreach (var c in g.Columns.Where(c => c.GetValue(ChoiceProperty) is null && GetDrop(c) > 0).OrderByDescending(GetDrop).ThenByDescending(c => c.DisplayIndex))
            if (shown.Sum(Need) > room) shown.Remove(c);
        foreach (var c in g.Columns) { var v = shown.Contains(c) ? Visibility.Visible : Visibility.Collapsed; if (c.Visibility != v) c.Visibility = v; }
        // WPF squeezes columns that find no room, and does not give the width back once others have left. It does so after this, so look again then.
        if (shown.Sum(Need) <= room) g.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Widen(g));
    }

    static ContextMenu Menu(DataGrid g)
    {
        var m = new ContextMenu { PlacementTarget = g, Placement = PlacementMode.MousePoint, FlowDirection = g.FlowDirection };
        foreach (var c in g.Columns.Where(c => c.Header is string { Length: > 0 }))
        {
            var i = new MenuItem { Header = c.Header, IsCheckable = true, IsChecked = c.Visibility == Visibility.Visible, StaysOpenOnClick = true };
            i.Click += (_, _) =>
            {
                if (!i.IsChecked && g.Columns.Count(x => x.Visibility == Visibility.Visible) == 1) { i.IsChecked = true; return; }
                c.SetValue(ChoiceProperty, i.IsChecked);
                Fit(g);
            };
            m.Items.Add(i);
        }
        var reset = new MenuItem { Header = Loc.T("Choose columns by window width") };
        reset.Click += (_, _) => { foreach (var c in g.Columns) c.ClearValue(ChoiceProperty); Fit(g); };
        m.Items.Add(new Separator());
        m.Items.Add(reset);
        return m;
    }

    static void Refresh(DataGrid g)
    {
        var layer = AdornerLayer.GetAdornerLayer(g);
        var note = (EmptyNote?)g.GetValue(NoteProperty);
        bool empty = g.IsVisible && g.Items.Count == 0 && GetEmpty(g) is { Length: > 0 };
        System.Windows.Automation.AutomationProperties.SetHelpText(g, empty ? GetEmpty(g)! : "");
        // Room for the text in a table that has only its headings.
        if (empty) g.MinHeight = Math.Max(g.MinHeight, 96); else if (note is not null) g.ClearValue(FrameworkElement.MinHeightProperty);
        if (note is not null) { (VisualTreeHelper.GetParent(note) as AdornerLayer)?.Remove(note); g.ClearValue(NoteProperty); }
        if (empty && layer is not null) { note = new EmptyNote(g, GetEmpty(g)!); layer.Add(note); g.SetValue(NoteProperty, note); }
    }

    sealed class EmptyNote : Adorner
    {
        readonly TextBlock _text;
        public EmptyNote(DataGrid g, string text) : base(g)
        {
            IsHitTestVisible = false;
            _text = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 12, FlowDirection = g.FlowDirection, Foreground = Ui.Brush("NxMuted"), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16, 52, 16, 4) };
            AddVisualChild(_text);
        }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _text;
        protected override Size MeasureOverride(Size constraint) { _text.Measure(AdornedElement.RenderSize); return AdornedElement.RenderSize; }
        protected override Size ArrangeOverride(Size size) { _text.Arrange(new Rect(size)); return size; }
    }
}

/// <summary>Gives an input the text above it as its name, so that a screen reader says more than "text box".</summary>
public static class Field
{
    public static readonly DependencyProperty NamedProperty = DependencyProperty.RegisterAttached("Named", typeof(bool), typeof(Field), new PropertyMetadata(false, (o, e) => { if (o is FrameworkElement f && e.NewValue is true) f.Loaded += (_, _) => Name(f); }));
    public static bool GetNamed(DependencyObject o) => (bool)o.GetValue(NamedProperty);
    public static void SetNamed(DependencyObject o, bool v) => o.SetValue(NamedProperty, v);
    static void Name(FrameworkElement f)
    {
        if (System.Windows.Automation.AutomationProperties.GetName(f).Length > 0 || f.Parent is not Panel p) return;
        for (int i = p.Children.IndexOf(f) - 1; i >= 0; i--)
            if (p.Children[i] is TextBlock t) { System.Windows.Automation.AutomationProperties.SetLabeledBy(f, t); System.Windows.Automation.AutomationProperties.SetName(f, t.Text); return; }
    }
}

/// <summary>Where the keyboard goes when a dialog opens, and the arrow keys of the search box.</summary>
public static class Focus
{
    public static readonly DependencyProperty FirstProperty = DependencyProperty.RegisterAttached("First", typeof(bool), typeof(Focus), new PropertyMetadata(false, (o, e) =>
    {
        if (o is FrameworkElement f && e.NewValue is true) f.Loaded += (_, _) => f.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => System.Windows.Input.Keyboard.Focus(f));
    }));
    public static bool GetFirst(DependencyObject o) => (bool)o.GetValue(FirstProperty);
    public static void SetFirst(DependencyObject o, bool v) => o.SetValue(FirstProperty, v);

    public static readonly DependencyProperty ListKeysProperty = DependencyProperty.RegisterAttached("ListKeys", typeof(bool), typeof(Focus), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not TextBox t || e.NewValue is not true) return;
        t.PreviewKeyDown += (_, k) =>
        {
            if (t.DataContext is not SearchVm s) return;
            if (k.Key == System.Windows.Input.Key.Down) s.Move(1); else if (k.Key == System.Windows.Input.Key.Up) s.Move(-1); else if (k.Key == System.Windows.Input.Key.Enter) s.GoCommand.Execute(null); else return;
            k.Handled = true;
        };
    }));
    public static bool GetListKeys(DependencyObject o) => (bool)o.GetValue(ListKeysProperty);
    public static void SetListKeys(DependencyObject o, bool v) => o.SetValue(ListKeysProperty, v);

    /// <summary>A number is saved when its field is left, or with Enter.</summary>
    public static readonly DependencyProperty SaveOnEnterProperty = DependencyProperty.RegisterAttached("SaveOnEnter", typeof(bool), typeof(Focus), new PropertyMetadata(false, (o, e) => { if (o is TextBox t && e.NewValue is true) t.KeyDown += (_, k) => { if (k.Key == System.Windows.Input.Key.Enter) t.GetBindingExpression(TextBox.TextProperty)?.UpdateSource(); }; }));
    public static bool GetSaveOnEnter(DependencyObject o) => (bool)o.GetValue(SaveOnEnterProperty);
    public static void SetSaveOnEnter(DependencyObject o, bool v) => o.SetValue(SaveOnEnterProperty, v);

    /// <summary>Scrolls the settings to the row that was opened from the search of the window.</summary>
    public static readonly DependencyProperty MarkedProperty = DependencyProperty.RegisterAttached("Marked", typeof(bool), typeof(Focus), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ScrollViewer v || e.NewValue is not true) return;
        SettingsVm? page = null;
        void Go(SettingVm? row) { if (row is not null) v.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => Find(v, row)?.BringIntoView()); }
        v.Loaded += (_, _) => { if (page is not null) return; page = v.DataContext as SettingsVm; if (page is null) return; page.Shown += Go; Go(page.All.FirstOrDefault(r => r.Marked)); };
        v.Unloaded += (_, _) => { if (page is null) return; page.Shown -= Go; page = null; };
        static FrameworkElement? Find(DependencyObject p, SettingVm row)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(p); i++)
            {
                var c = VisualTreeHelper.GetChild(p, i);
                if (c is Border b && b.DataContext == row) return b;
                if (Find(c, row) is { } f) return f;
            }
            return null;
        }
    }));
    public static bool GetMarked(DependencyObject o) => (bool)o.GetValue(MarkedProperty);
    public static void SetMarked(DependencyObject o, bool v) => o.SetValue(MarkedProperty, v);

    public static readonly DependencyProperty KeepVisibleProperty = DependencyProperty.RegisterAttached("KeepVisible", typeof(bool), typeof(Focus), new PropertyMetadata(false, (o, e) => { if (o is ListBox l && e.NewValue is true) l.SelectionChanged += (_, _) => { if (l.SelectedItem is { } x) l.ScrollIntoView(x); }; }));
    public static bool GetKeepVisible(DependencyObject o) => (bool)o.GetValue(KeepVisibleProperty);
    public static void SetKeepVisible(DependencyObject o, bool v) => o.SetValue(KeepVisibleProperty, v);
}
