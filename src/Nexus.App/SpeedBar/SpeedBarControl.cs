using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexus.Application;
using Nexus.Domain;
using Forms = System.Windows.Forms;

namespace Nexus.App.SpeedBar;

/// <summary>What the speed shows. Without windows, so that it can be tested.</summary>
public static class SpeedFigures
{
    public const string AllAdapters = "*";

    /// <summary>Null means not known, and is shown as a dash and never as zero: no service, or the chosen adapter is not connected.</summary>
    public static (double? Down, double? Up) Of(DashboardSnapshot? s, string adapter)
    {
        if (s is null) return (null, null);
        if (adapter.Length > 0 && adapter != AllAdapters) return s.Adapters.FirstOrDefault(a => a.Name == adapter) is { } a ? (a.DownBps, a.UpBps) : (null, null);
        return adapter.Length == 0 && s.Adapters.FirstOrDefault(x => x.Main) is { } m ? (m.DownBps, m.UpBps) : (s.DownloadBps, s.UploadBps);
    }

    public static BarFrame Frame(DashboardSnapshot? s, SpeedBarPrefs p, Color ink, IReadOnlyList<double>? graph)
    {
        var (down, up) = Of(s, p.Adapter);
        // With the automatic colour the arrows have the colours of the charts: light ones on a dark ground, and the other way round.
        bool dark = ink.R > 128;
        Color? Own(string light, string other) => p.Colour == BarColour.Auto && !SystemParameters.HighContrast ? (Color)ColorConverter.ConvertFromString(dark ? light : other) : null;
        BarLine Line(string arrow, double? bps, Color? colour) { var (value, unit) = SpeedText.Split(bps, p.Unit); return new(arrow, value, unit, colour); }
        BarLine d = Line("↓", down, Own("#ff5a63", "#c8101a")), u = Line("↑", up, Own("#d3d4da", "#55575f"));
        return new BarFrame(p.DownFirst ? d : u, p.DownFirst ? u : d, p.Unit, p.Size, ink, p.Graph ? graph ?? [] : null);
    }

    public static IReadOnlyList<(string Name, string Value)> Tip(DashboardSnapshot? s, SpeedUnit unit)
    {
        if (s is null) return [(Loc.T("The part of NEXUS that measures does not run, so the speed is not known."), "")];
        string Speed(double down, double up) => Loc.Ltr($"↓ {SpeedText.Show(down, unit)}   ↑ {SpeedText.Show(up, unit)}");
        List<(string, string)> lines = [.. s.Adapters.OrderByDescending(a => a.Main).ThenByDescending(a => a.DownBps + a.UpBps).Take(6).Select(a => (Loc.Data(a.Name), Speed(a.DownBps, a.UpBps)))];
        if (lines.Count == 0) lines.Add((Loc.T("No network adapter is connected."), ""));
        lines.Add((Loc.T("Internet today"), s is { TodayDown: { } d, TodayUp: { } u } ? Loc.Ltr($"↓ {Ui.Bytes(d)}   ↑ {Ui.Bytes(u)}") : "—"));
        if (s.TopProgram is { } t) { string program = Loc.Data(t.Name); lines.Add((Loc.T("Most traffic now"), $"{program}   {Speed(t.DownBps, t.UpBps)}")); }
        return lines;
    }
}

/// <summary>Shows the speed on the taskbar and in the small window, as the user wants it, and offers the menu of both.</summary>
public sealed class SpeedBarControl : IDisposable
{
    readonly Func<SpeedBarPrefs> _prefs;
    readonly Action<SpeedBarPrefs> _save;
    readonly Action<PageId?> _open;
    readonly Action<Forms.ToolStripItemCollection> _lockItems;
    readonly Dispatcher _here = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) }, _hover = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly Queue<double> _past = new();
    readonly Forms.ContextMenuStrip _menu = new();
    TaskbarHost? _host;
    FloatingWindow? _window;
    SpeedTip? _tip;
    DashboardSnapshot? _last;
    DateTime _at;
    Rect? _over;

    /// <param name="open">Opens the window of NEXUS, on a page if there is one. Settings opens at the rows of the speed.</param>
    /// <param name="lockItems">Adds the entries that stop or start the internet, the same as in the menu beside the clock.</param>
    public SpeedBarControl(Func<SpeedBarPrefs> prefs, Action<SpeedBarPrefs> save, Action<PageId?> open, Action<Forms.ToolStripItemCollection> lockItems)
    {
        (_prefs, _save, _open, _lockItems) = (prefs, save, open, lockItems);
        _watch.Tick += (_, _) => Watch();
        _hover.Tick += (_, _) => { _hover.Stop(); ShowTip(); };
        _menu.Items.Add(" "); // An empty menu does not open.
        _menu.Opening += (_, e) => { FillMenu(_menu.Items); e.Cancel = false; };
        SystemEvents.DisplaySettingsChanged += OnDisplay;
    }

    /// <summary>Why the speed is not where it was asked for. Null when all is well.</summary>
    public string? Note { get; private set; }
    public event Action<string?>? NoteChanged;
    public FloatingWindow? Window => _window;
    public TaskbarHost? Host => _host;
    public SpeedTip? Tip => _tip;

    /// <summary>A new measurement, or null when there is none.</summary>
    public void Update(DashboardSnapshot? s)
    {
        (_last, _at) = (s, DateTime.UtcNow);
        if (s is null) _past.Clear();
        else { var (d, u) = SpeedFigures.Of(s, _prefs().Adapter); _past.Enqueue((d ?? 0) + (u ?? 0)); while (_past.Count > 60) _past.Dequeue(); }
        Draw();
        if (_tip?.IsVisible == true) ShowTip();
    }

    /// <summary>The wishes of the user changed.</summary>
    public void Refresh()
    {
        var p = _prefs();
        if (p.Taskbar && _host is null)
        {
            _host = new TaskbarHost();
            _host.StateChanged += s => _here.BeginInvoke(() => Say(s));
            _host.Opened += () => _here.BeginInvoke(() => _open(PageId.Activity));
            _host.MenuWanted += () => _here.BeginInvoke(ShowMenu);
            _host.Hovered += r => _here.BeginInvoke(() => Hover(r));
        }
        else if (!p.Taskbar && _host is { } h) { _host = null; h.Dispose(); Hover(null); Say(BarState.InTaskbar); }
        if (p.Window && _window is null)
        {
            _window = new FloatingWindow();
            _window.Opened += () => _open(PageId.Activity);
            _window.MenuWanted += ShowMenu;
            _window.Hovered += Hover;
            _window.Moved += (x, y) => _save(_prefs() with { X = x, Y = y });
        }
        else if (!p.Window && _window is { } w) { _window = null; w.End(); Hover(null); }
        _watch.IsEnabled = p.Taskbar || p.Window;
        Draw();
        ShowWindow(p);
    }

    /// <summary>With numbers from the past only, a broken connection would look like a steady speed.</summary>
    void Watch() { if (_last is not null && DateTime.UtcNow - _at > TimeSpan.FromSeconds(12)) Update(null); ShowWindow(_prefs()); }

    void ShowWindow(SpeedBarPrefs p)
    {
        if (_window is null) return;
        bool show = !p.HideInFullScreen || !AskVm.FullScreen;
        if (show == _window.IsVisible) return;
        if (show) _window.Show(); else { _window.Hide(); Hover(null); }
        if (show) Draw();
    }

    void Draw()
    {
        if (_host is null && _window is null) return;
        var p = _prefs();
        double[]? past = p.Graph ? [.. _past] : null;
        _host?.Show(SpeedFigures.Frame(_last, p, Ink(p.Colour, TaskbarInk), past), p.BesideStart, p.Offset);
        _window?.Update(SpeedFigures.Frame(_last, p, Ink(p.Colour, FloatingWindow.Ink), past), p);
    }

    static Color Ink(BarColour c, Color auto) => c switch
    {
        BarColour.White => Colors.White, BarColour.Black => Colors.Black, BarColour.Green => Color.FromRgb(0x3F, 0xB9, 0x50), BarColour.Blue => Color.FromRgb(0x3B, 0x9E, 0xFF), BarColour.Orange => Color.FromRgb(0xF0, 0x8C, 0x2E), _ => auto,
    };
    /// <summary>The taskbar has a light or dark of its own, which can differ from that of the programs.</summary>
    static Color TaskbarInk => SystemParameters.HighContrast ? SystemColors.WindowTextColor
        : Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) is 0 ? Colors.White : Color.FromRgb(0x1A, 0x1A, 0x1A);

    void Say(BarState s)
    {
        string? note = s switch
        {
            BarState.AboveTaskbar => Loc.T("Windows let no window into the taskbar, so the speed stands in a window above it. It hides in full screen."),
            BarState.CoversButtons => Loc.T("The speed covers some program buttons. Choose the other place, or move it."),
            BarState.Waiting when _host is not null => Loc.T("Waiting for the taskbar."),
            _ => null,
        };
        if (note == Note) return;
        Note = note;
        NoteChanged?.Invoke(note);
    }

    void OnDisplay(object? sender, EventArgs e) => _here.BeginInvoke(() => _window?.Return());

    // ---- More on hovering -----------------------------------------------------------------------------------------------

    void Hover(Rect? r)
    {
        _over = r;
        _hover.Stop();
        if (r is null) _tip?.Hide(); else _hover.Start();
    }
    void ShowTip()
    {
        if (_over is not { } r || _menu.Visible) return;
        _tip ??= new SpeedTip();
        _tip.Fill(SpeedFigures.Tip(_last, _prefs().Unit));
        _tip.ShowAt(r);
    }

    // ---- The menu -------------------------------------------------------------------------------------------------------

    void ShowMenu()
    {
        _menu.Show(Forms.Cursor.Position);
        SetForegroundWindow(_menu.Handle); // Otherwise it stays open when the user clicks elsewhere.
    }
    public void CloseMenu() => _menu.Close();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);

    public void FillMenu(Forms.ToolStripItemCollection items)
    {
        items.Clear();
        _menu.RightToLeft = Loc.IsArabic ? Forms.RightToLeft.Yes : Forms.RightToLeft.No;
        var p = _prefs();
        void Set(SpeedBarPrefs next) => _save(next);
        Forms.ToolStripMenuItem Group(string text, IEnumerable<(string Text, bool On, SpeedBarPrefs Next)> choices)
        {
            var g = new Forms.ToolStripMenuItem(text);
            foreach (var c in choices) g.DropDownItems.Add(new Forms.ToolStripMenuItem(c.Text, null, (_, _) => Set(c.Next)) { Checked = c.On });
            return g;
        }
        items.Add(Loc.T("Open NEXUS"), null, (_, _) => _open(null));
        items.Add(Loc.T("Live speed"), null, (_, _) => _open(PageId.Activity));
        items.Add(new Forms.ToolStripSeparator());
        items.Add(Group(Loc.T("Unit"), Enum.GetValues<SpeedUnit>().Select(u => (SpeedText.Name(u), p.Unit == u, p with { Unit = u }))));
        items.Add(Group(Loc.T("Network adapter"), Adapters(_last, p.Adapter).Select(a => (a.Name, p.Adapter == a.Value, p with { Adapter = a.Value }))));
        if (p.Window) items.Add(new Forms.ToolStripMenuItem(Loc.T("Keep the small window in its place"), null, (_, _) => Set(p with { Locked = !p.Locked })) { Checked = p.Locked });
        int before = items.Count;
        _lockItems(items);
        if (items.Count > before) items.Insert(before, new Forms.ToolStripSeparator());
        items.Add(new Forms.ToolStripSeparator());
        AddSwitches(items, p, Set);
        items.Add(Loc.T("Settings") + "…", null, (_, _) => _open(PageId.Settings));
    }

    /// <summary>Both places of the speed as entries with a tick. The menu of NEXUS beside the clock has them too.</summary>
    public static void AddSwitches(Forms.ToolStripItemCollection items, SpeedBarPrefs p, Action<SpeedBarPrefs> save)
    {
        items.Add(new Forms.ToolStripMenuItem(Loc.T("Speed on the taskbar"), null, (_, _) => save(p with { Taskbar = !p.Taskbar })) { Checked = p.Taskbar });
        items.Add(new Forms.ToolStripMenuItem(Loc.T("Speed in a small window"), null, (_, _) => save(p with { Window = !p.Window, ClickThrough = false })) { Checked = p.Window });
    }

    /// <summary>The adapters to choose from. The chosen one stays in the list while it is not connected.</summary>
    public static IReadOnlyList<(string Value, string Name)> Adapters(DashboardSnapshot? s, string chosen)
    {
        List<(string, string)> all = [("", Loc.T("Automatic")), (SpeedFigures.AllAdapters, Loc.T("All together"))];
        all.AddRange((s?.Adapters ?? []).Select(a => a.Name).Append(chosen).Where(n => n.Length > 0 && n != SpeedFigures.AllAdapters).Distinct().Select(n => (n, n)));
        return all;
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplay;
        _watch.Stop();
        _hover.Stop();
        _host?.Dispose();
        _window?.End();
        _tip?.Close();
        _menu.Dispose();
        (_host, _window, _tip) = (null, null, null);
    }
}
