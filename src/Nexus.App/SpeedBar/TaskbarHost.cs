using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Nexus.Domain;

namespace Nexus.App.SpeedBar;

public enum BarState { Waiting, InTaskbar, CoversButtons, AboveTaskbar }

/// <summary>
/// Puts the speed into the taskbar as a child window, and follows the taskbar when it moves, changes its size or starts again.
/// Windows joins the input of a child window with that of its parent. Therefore this runs on a thread of its own, which never
/// waits for the window of NEXUS: a busy NEXUS must not freeze the taskbar.
/// </summary>
public sealed class TaskbarHost : IDisposable
{
    readonly Dispatcher _here;
    readonly ManualResetEventSlim _ready = new();
    readonly Thread _thread;
    DispatcherTimer? _timer;
    HwndSource? _source;
    SpeedBarView? _view;
    IntPtr _taskbar;
    uint _dpi;
    bool _refused, _shown, _ended;
    int _tries;
    DateTime _again;
    BarFrame? _frame;
    (bool BesideStart, int Offset) _wish;
    BarState _state;
    Box _at;

    // All of them are raised on the thread of the taskbar.
    public event Action<BarState>? StateChanged;
    public event Action? Opened, MenuWanted;
    /// <summary>The place on the screen in pixels while the mouse is over it, otherwise null.</summary>
    public event Action<Rect?>? Hovered;

    public TaskbarHost()
    {
        Dispatcher? d = null;
        _thread = new Thread(() =>
        {
            d = Dispatcher.CurrentDispatcher;
            d.UnhandledException += (_, e) => { e.Handled = true; Trace.TraceError("Speed bar: " + e.Exception); };
            _ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "NEXUS speed bar" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
        _here = d!;
        _here.BeginInvoke(() =>
        {
            _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, _) => Follow();
            _timer.Start();
        });
    }

    public void Show(BarFrame frame, bool besideStart, int offset) => _here.BeginInvoke(() =>
    {
        if (_ended) return;
        bool moved = _wish != (besideStart, offset);
        (_frame, _wish) = (frame, (besideStart, offset));
        if (_view is not null) _view.Frame = frame;
        if (_source is null || moved) Follow();
    });

    /// <summary>The window and its contents while the speed is shown, for tests. The contents belong to the thread of the taskbar.</summary>
    public IntPtr Handle { get; private set; }
    public SpeedBarView? View => _view;

    void Follow()
    {
        if (_ended || _frame is null) return;
        var taskbar = FindWindow("Shell_TrayWnd", null);
        if (_source is not null && (_source.IsDisposed || taskbar != _taskbar || taskbar != IntPtr.Zero && GetDpiForWindow(taskbar) != _dpi)) { Drop(); _tries = 0; }
        // A busy taskbar can refuse once and agree a moment later: after 2 s, then 8, 32 and 120.
        else if (_refused && _source is not null && DateTime.UtcNow >= _again) Drop();
        // While Explorer starts again there is no taskbar for some seconds.
        if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar) || !GetWindowRect(taskbar, out var bar) || bar.Width <= 0 || bar.Height <= 0) { Say(BarState.Waiting); return; }
        if (_source is null) Create(taskbar);
        if (_source is null || _view is null) return;

        var corner = Inside(taskbar, FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null)) ?? new BarSpan(bar.Width, bar.Width);
        corner = SpeedBarPlace.Widen(corner, bar.Width, Others(taskbar), near: 24);
        double scale = _dpi / 96.0;
        _view.Measure(new Size(double.PositiveInfinity, bar.Height / scale));
        int width = (int)Math.Ceiling(_view.DesiredSize.Width * scale);
        var (x, covers) = SpeedBarPlace.Find(width, bar.Width, corner, Buttons(taskbar), _wish.BesideStart, _wish.Offset, (int)(4 * scale));

        // Another program in front in full screen also covers the taskbar. The window above it has to go by itself.
        bool show = !_refused || !AskVm.FullScreen;
        var place = _refused ? new Box { Left = bar.Left + x, Top = bar.Top, Right = bar.Left + x + width, Bottom = bar.Bottom } : new Box { Left = x, Top = 0, Right = x + width, Bottom = bar.Height };
        bool first = !_refused && GetWindow(taskbar, GwChild) != Handle && Hidden(taskbar);
        if (!place.Equals(_at) || show != _shown || first || _refused && show)
        {
            SetWindowPos(Handle, _refused ? HwndTopmost : IntPtr.Zero, place.Left, place.Top, place.Width, place.Height, SwpNoActivate | SwpAsync | SwpNoOwnerZOrder | (show ? SwpShow : SwpHide));
            (_at, _shown) = (place, show);
        }
        Say(_refused ? BarState.AboveTaskbar : covers ? BarState.CoversButtons : BarState.InTaskbar);
    }

    /// <summary>The ground of the taskbar is itself a child window of Explorer. The speed must be in front of it.</summary>
    bool Hidden(IntPtr taskbar)
    {
        GetWindowThreadProcessId(taskbar, out uint explorer);
        GetWindowRect(Handle, out var me);
        for (var w = GetWindow(taskbar, GwChild); w != IntPtr.Zero && w != Handle; w = GetWindow(w, GwNext))
            if (IsWindowVisible(w) && GetWindowThreadProcessId(w, out uint p) != 0 && p == explorer && GetWindowRect(w, out var r) && r.Left < me.Right && r.Right > me.Left) return true;
        return false;
    }

    void Create(IntPtr taskbar)
    {
        _dpi = GetDpiForWindow(taskbar);
        foreach (bool inside in _refused ? new[] { false } : [true, false])
            try
            {
                var p = new HwndSourceParameters("NEXUS speed")
                {
                    ParentWindow = inside ? taskbar : IntPtr.Zero, Width = 10, Height = 10, PositionX = -1000, PositionY = 0, UsesPerPixelTransparency = true, AcquireHwndFocusInMenuMode = false, TreatAsInputRoot = true,
                    WindowStyle = inside ? WsChild | WsClipSiblings : WsPopup, ExtendedWindowStyle = WsExNoActivate | WsExToolWindow | (inside ? 0 : WsExTopmost),
                };
                var source = new HwndSource(p);
                if (inside && GetAncestor(source.Handle, GaParent) != taskbar) { source.Dispose(); throw new Win32Exception("The taskbar took no window."); }
                // A Windows from right to left mirrors its children. The text here is drawn for left to right.
                int style = GetWindowLong(source.Handle, GwlExStyle);
                if ((style & WsExLayoutRtl) != 0) _ = SetWindowLong(source.Handle, GwlExStyle, style & ~WsExLayoutRtl);
                source.AddHook(Hook);
                _view = NewView();
                source.RootVisual = _view;
                (_source, _taskbar, _refused, _at, _shown) = (source, taskbar, !inside, default, false);
                Handle = source.Handle;
                if (_refused) _again = DateTime.UtcNow.AddSeconds(Math.Min(120, 2 << 2 * Math.Min(_tries++, 3))); else _tries = 0;
                return;
            }
            catch (Exception e) when (e is Win32Exception or COMException or InvalidOperationException or ArgumentException) { Trace.TraceWarning($"Speed bar, inside {inside}: {e}"); }
    }

    SpeedBarView NewView()
    {
        var v = new SpeedBarView { Frame = _frame };
        v.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Opened?.Invoke(); };
        v.MouseRightButtonUp += (_, _) => { Hovered?.Invoke(null); MenuWanted?.Invoke(); };
        v.MouseEnter += (_, _) => { if (GetWindowRect(Handle, out var r)) Hovered?.Invoke(new Rect(r.Left, r.Top, r.Width, r.Height)); };
        v.MouseLeave += (_, _) => Hovered?.Invoke(null);
        return v;
    }

    /// <summary>For tests: behaves as if the taskbar had refused just now.</summary>
    public void Refuse() => _here.Invoke(() => { Drop(); _refused = true; Create(FindWindow("Shell_TrayWnd", null)); Follow(); });

    /// <summary>A click must not take the keyboard from the program that the user works with.</summary>
    static IntPtr Hook(IntPtr w, int message, IntPtr a, IntPtr b, ref bool handled)
    {
        if (message != WmMouseActivate) return IntPtr.Zero;
        handled = true;
        return MaNoActivate;
    }

    void Say(BarState s) { if (s == _state) return; _state = s; StateChanged?.Invoke(s); }

    void Drop()
    {
        var s = _source;
        (_source, _view, Handle, _refused) = (null, null, IntPtr.Zero, false); // The next window tries the taskbar first again.
        try { s?.Dispose(); } catch (Win32Exception e) { Trace.TraceInformation("Speed bar window was gone: " + e.Message); }
    }

    static BarSpan? Inside(IntPtr taskbar, IntPtr window, bool evenHidden = false)
    {
        if (window == IntPtr.Zero || !evenHidden && !IsWindowVisible(window) || !GetWindowRect(window, out var r)) return null;
        _ = MapWindowPoints(IntPtr.Zero, taskbar, ref r, 2); // Also right when the taskbar is mirrored.
        return new BarSpan(Math.Min(r.Left, r.Right), Math.Max(r.Left, r.Right));
    }

    static BarSpan? Buttons(IntPtr taskbar)
    {
        // Windows 11 draws Start itself. The old window behind it is hidden, but stands exactly there.
        var start = Inside(taskbar, FindWindowEx(taskbar, IntPtr.Zero, "Start", null), evenHidden: true);
        var rebar = FindWindowEx(taskbar, IntPtr.Zero, "ReBarWindow32", null);
        var tasks = rebar == IntPtr.Zero ? null : Inside(taskbar, FindWindowEx(rebar, IntPtr.Zero, "MSTaskSwWClass", null));
        return start is { Width: > 0 } s && tasks is { } t ? new BarSpan(Math.Min(s.Left, t.Left), Math.Max(s.Right, t.Right)) : tasks ?? start;
    }

    List<BarSpan> Others(IntPtr taskbar)
    {
        List<BarSpan> all = [];
        GetWindowThreadProcessId(taskbar, out uint explorer);
        for (var w = GetWindow(taskbar, GwChild); w != IntPtr.Zero && all.Count < 50; w = GetWindow(w, GwNext))
            if (w != Handle && GetWindowThreadProcessId(w, out uint p) != 0 && p != explorer && p != Environment.ProcessId && Inside(taskbar, w) is { } s) all.Add(s);
        return all;
    }

    public void Dispose()
    {
        if (_here.HasShutdownStarted) return;
        _here.BeginInvoke(DispatcherPriority.Send, () => { _ended = true; _timer?.Stop(); Drop(); _here.InvokeShutdown(); });
        _thread.Join(3000);
    }

    // ---- Windows -------------------------------------------------------------------------------------------------------

    const int WsChild = 0x40000000, WsClipSiblings = 0x04000000, WsPopup = unchecked((int)0x80000000), WsExTopmost = 8, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000, WsExLayoutRtl = 0x00400000, GwlExStyle = -20, WmMouseActivate = 0x21, MaNoActivate = 3;
    const uint SwpNoActivate = 0x10, SwpShow = 0x40, SwpHide = 0x80, SwpNoOwnerZOrder = 0x200, SwpAsync = 0x4000, GwChild = 5, GwNext = 2, GaParent = 1;
    static readonly IntPtr HwndTopmost = -1;

    [StructLayout(LayoutKind.Sequential)]
    struct Box { public int Left, Top, Right, Bottom; public readonly int Width => Right - Left; public readonly int Height => Bottom - Top; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out Box r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr w);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr w, uint what);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr w, uint what);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint process);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Box points, int count);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr w, int what);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr w, int what, int value);
}
