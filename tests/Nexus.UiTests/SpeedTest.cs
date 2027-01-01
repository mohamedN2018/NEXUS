using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Nexus.App;
using Nexus.App.SpeedBar;
using Nexus.Application;
using Nexus.Domain;
using Forms = System.Windows.Forms;

namespace Nexus.UiTests;

/// <summary>The speed beside the clock: its figures, its menu, its small windows, and on request its real place on the taskbar.</summary>
static class SpeedTest
{
    public static IEnumerable<string> Small(ShellVm shell, string? shots, string name)
    {
        var failures = new List<string>();
        void Expect(bool ok, string what) { if (!ok) failures.Add(what); }

        // Figures: what is not known is a dash and never a zero.
        var s = shell.Snap! with { DownloadBps = 12_340_000, UploadBps = 800_000, Adapters = [new("Ethernet", 12_000_000, 700_000, true), new("Wi-Fi", 340_000, 100_000)], TodayDown = 5_000_000_000, TodayUp = 300_000_000, TopProgram = new("Sample program", 9_000_000, 10_000) };
        string Text(DashboardSnapshot? x, SpeedBarPrefs p) { var f = SpeedFigures.Frame(x, p, Colors.White, null); return $"{f.First.Arrow}{f.First.Value} {f.First.Unit} {f.Second.Arrow}{f.Second.Value} {f.Second.Unit}"; }
        void Same(string is_, string want) => Expect(is_ == want, $"shows \"{is_}\" instead of \"{want}\"");
        Same(Text(s, new()), "↑0.70 Mbit/s ↓12.0 Mbit/s");
        Same(Text(s, new(Adapter: "*", DownFirst: true)), "↓12.3 Mbit/s ↑0.80 Mbit/s");
        Same(Text(s, new(Adapter: "Wi-Fi", Unit: SpeedUnit.Kilobyte)), "↑12.2 KB/s ↓41.5 KB/s");
        // A number that grows too long goes on in the next unit, each line for itself.
        Same(Text(s, new(Adapter: "Ethernet", Unit: SpeedUnit.Kilobyte)), "↑85.4 KB/s ↓1.4 MB/s");
        foreach (var (bps, unit, want) in new[] { (8_180_000d, SpeedUnit.Kilobyte, "999 KB/s"), (8_192_000d, SpeedUnit.Kilobyte, "0.98 MB/s"), (8.6e9, SpeedUnit.Kilobyte, "1.0 GB/s"), (400_000d, SpeedUnit.Megabyte, "0.05 MB/s"), (9e9, SpeedUnit.Megabyte, "1.0 GB/s"), (999_400_000d, SpeedUnit.Mbit, "999 Mbit/s"), (2.5e9, SpeedUnit.Mbit, "2.5 Gbit/s"), (0d, SpeedUnit.Kilobyte, "0 KB/s") }) Same(SpeedText.Show(bps, unit), want);
        Same(Text(s, new(Adapter: "Ethernet 9")), "↑— Mbit/s ↓— Mbit/s");
        Same(Text(null, new()), "↑— Mbit/s ↓— Mbit/s");
        Same(Text(s with { Adapters = [] }, new()), "↑0.80 Mbit/s ↓12.3 Mbit/s");
        Expect(SpeedFigures.Tip(s, SpeedUnit.Mbit).Count == 4 && SpeedFigures.Tip(s with { TodayDown = null }, SpeedUnit.Mbit)[2].Value == "—" && SpeedFigures.Tip(null, SpeedUnit.Mbit).Count == 1, "the details are wrong");
        Expect(new SpeedBarPrefs(Size: 900, Opacity: 0, Offset: 99999, X: double.NaN).Sane() is { Size: 24, Opacity: 20, Offset: 4000, X: null }, "wrong values of the file are used");

        // The small window and its details, never on the screen of the user.
        var prefs = new SpeedBarPrefs(Window: true, Graph: true, HideInFullScreen: false);
        PageId? opened = null;
        using (var bar = new SpeedBarControl(() => prefs, p => prefs = p, p => opened = p, items => items.Add("lock")))
        {
            var window = new FloatingWindow { Left = -20000, Top = 0 };
            for (int i = 0; i < 2; i++)
            {
                window.Update(SpeedFigures.Frame(s, prefs with { Size = i == 0 ? 12 : 18 }, FloatingWindow.Ink, [3, 5, 2, 9, 7, 8, 1, 4]), prefs);
                if (i == 0) window.Show();
                Program.Pump(150);
                foreach (var f in Layout.Problems(window)) failures.Add("small window: " + f);
                Expect(window.ActualWidth is > 90 and < 330 && window.ActualHeight is > 30 and < 90, $"the small window is {window.ActualWidth:0} x {window.ActualHeight:0}");
                if (shots is not null) Layout.Save(window, Path.Combine(shots, $"speed-{i}-{name}.png"));
            }
            window.End();
            var tip = new SpeedTip { Left = -20000, Top = 0 };
            tip.Fill(SpeedFigures.Tip(s, SpeedUnit.Mbit));
            tip.Show();
            Program.Pump(150);
            foreach (var f in Layout.Problems(tip)) failures.Add("details: " + f);
            if (shots is not null) Layout.Save(tip, Path.Combine(shots, $"speed-tip-{name}.png"));
            tip.Close();

            // The menu changes the same values as the settings.
            using var menu = new Forms.ContextMenuStrip();
            bar.Update(s);
            bar.FillMenu(menu.Items);
            var groups = menu.Items.OfType<Forms.ToolStripMenuItem>().ToList();
            Expect(groups.Any(i => i.Text == "lock"), "the menu has no way to lock the internet");
            groups.Single(i => i.Text == Loc.T("Unit")).DropDownItems[1].PerformClick();
            Expect(prefs.Unit == SpeedUnit.Megabyte, "the unit in the menu does nothing");
            groups.Single(i => i.Text == Loc.T("Network adapter")).DropDownItems[3].PerformClick();
            Expect(prefs.Adapter == "Wi-Fi", "the adapter in the menu does nothing");
            groups.Single(i => i.Text == Loc.T("Live speed")).PerformClick();
            Expect(opened == PageId.Activity, "the menu does not open the live speed");
            Expect(SpeedBarControl.Adapters(null, "Gone").Any(a => a.Value == "Gone"), "an adapter that is not connected cannot be seen in the choice");
        }

        // Settings and menu show one value.
        var before = shell.Prefs.Speed;
        shell.OpenPage(PageId.Settings);
        Program.Pump(300);
        var page = (SettingsVm)shell.Current;
        ((ChoiceSetting)page.All.Single(r => r.Id == "barsize")).Value = new SettingChoice(14, "14");
        ((NumberSetting)page.All.Single(r => r.Id == "baroffset")).Value = "-25";
        Expect(shell.Prefs.Speed is { Size: 14, Offset: -25 }, "the settings of the speed are not kept");
        shell.SetBar(shell.Prefs.Speed with { Graph = true, Adapter = "Another one" });
        Expect(((ToggleSetting)page.All.Single(r => r.Id == "bargraph")).Value && ((ChoiceSetting)page.All.Single(r => r.Id == "baradapter")).Value.Value.Equals("Another one"), "a change in the menu is not seen in the settings");
        Program.Pump(150);
        Expect(shell.Prefs.Speed.Adapter == "Another one", "filling the list of adapters changed the choice");
        Expect(UiPrefs.Load().Speed == shell.Prefs.Speed, "the values are not in the file");
        shell.SetBar(before);

        // The calendar: a year, back again, and a day that opens above.
        shell.OpenPage(PageId.Usage);
        Program.Pump(500);
        var usage = (UsageVm)shell.Current;
        Program.Wait(() => !usage.Busy, 10);
        Expect(usage.Month is not null && usage.Error is null, "the calendar is empty: " + usage.Error);
        usage.Year = true;
        Program.Wait(() => !usage.Busy, 10);
        Expect(usage.Months is { Count: 12 } && usage.Sheet.Length == 4, "the year has no twelve months");
        usage.Year = false;
        Program.Wait(() => !usage.Busy, 10);
        usage.ShowDayCommand.Execute(DateOnly.FromDateTime(DateTime.Now).AddDays(-1));
        Program.Wait(() => !usage.Busy, 10);
        Expect(usage.Period == QuotaPeriod.Day && usage.Offset == -1 && usage.Error is null, $"a click on a day does not open it: {usage.Period} {usage.Offset} {usage.Error}");
        return failures;
    }

    /// <summary>On the real taskbar, for some seconds. Nothing of the user is changed; the settings are those of the test.</summary>
    public static IEnumerable<string> OnTaskbar(ShellVm shell, NexusClient client, int seconds, string? shots)
    {
        var failures = new List<string>();
        double Cpu()
        {
            var own = Process.GetCurrentProcess();
            var (used, time) = (own.TotalProcessorTime, Stopwatch.StartNew());
            Program.Pump(seconds * 1000);
            own.Refresh();
            return (own.TotalProcessorTime - used).TotalMilliseconds / time.ElapsedMilliseconds * 100 / Environment.ProcessorCount;
        }
        shell.Visible = false; // As with the window closed, so that only the speed draws.
        System.Windows.Application.Current.Windows.OfType<MainWindow>().First().Hide();
        Program.Pump(3000);
        double without = Cpu();
        var prefs = new SpeedBarPrefs(Taskbar: true, Graph: true);
        var states = new List<string>();
        bool menu = false;
        using var heard = new ConsoleTraceListener();
        Trace.Listeners.Add(heard);
        using var bar = new SpeedBarControl(() => prefs, p => prefs = p, _ => { }, _ => menu = true);
        client.Snapshot += s => System.Windows.Application.Current.Dispatcher.BeginInvoke(() => bar.Update(s));
        bar.NoteChanged += n => states.Add(n ?? "fine");
        bar.Refresh();
        Program.Pump(2500);
        var tray = FindWindow("Shell_TrayWnd", null);
        var clock = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        Box Of(IntPtr w) { GetWindowRect(w, out var r); return r; }
        void Look2(IntPtr w) { Box a = Of(w); using var b = new System.Drawing.Bitmap(a.Right - a.Left + 300, a.Bottom - a.Top); using (var g = System.Drawing.Graphics.FromImage(b)) g.CopyFromScreen(a.Left - 100, a.Top, 0, 0, b.Size); b.Save(Path.Combine(shots!, "taskbar-above.png")); }
        void Look(string name)
        {
            var me = bar.Host!.Handle;
            if (me == IntPtr.Zero) { failures.Add(name + ": no window"); return; }
            Box a = Of(me), t = Of(tray), c = Of(clock);
            Console.WriteLine($"{name}: {a} taskbar {t} clock {c} child {GetAncestor(me, 1) == tray} note {bar.Note}");
            if (!IsWindowVisible(me)) failures.Add(name + ": it is not visible");
            if (GetAncestor(me, 1) != tray) failures.Add(name + ": it is not inside the taskbar");
            if (a.Left < t.Left || a.Right > t.Right || a.Top < t.Top || a.Bottom > t.Bottom) failures.Add(name + ": it is not on the taskbar");
            if (a.Left < c.Right && a.Right > c.Left) failures.Add(name + ": it covers the clock");
            Box s = Of(FindWindowEx(tray, IntPtr.Zero, "Start", null));
            if (a.Left < s.Right && a.Right > s.Left) failures.Add($"{name}: it covers Start at {s}");
            if (shots is null) return;
            var area = new System.Drawing.Rectangle(a.Left - 260, a.Top, Math.Min(900, t.Right - a.Left + 260), a.Bottom - a.Top);
            using var b = new System.Drawing.Bitmap(area.Width, area.Height);
            using (var g = System.Drawing.Graphics.FromImage(b)) g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
            b.Save(Path.Combine(shots, $"taskbar-{name}.png"));
        }
        Look("first");
        double with = Cpu();
        Console.WriteLine($"CPU in percent of the PC: {without:0.000} without the speed, {with:0.000} with it");
        if (with - without > 1) failures.Add($"the speed costs {with - without:0.00} % of the PC");
        Look("later");
        prefs = prefs with { BesideStart = true, Graph = false, Size = 18, Unit = SpeedUnit.Kilobyte };
        bar.Refresh();
        Program.Pump(1200);
        Look("start");
        prefs = prefs with { BesideStart = false, Size = 12, Unit = SpeedUnit.Mbit };
        bar.Update(null);
        bar.Refresh();
        Program.Pump(1200);
        Look("unknown");
        // The mouse, told to the contents directly: the pointer of the user stays where it is.
        void Mouse(RoutedEvent what, MouseButton? button = null)
        {
            var view = bar.Host!.View!;
            view.Dispatcher.Invoke(() => view.RaiseEvent(button is { } b ? new MouseButtonEventArgs(InputManager.Current.PrimaryMouseDevice, 0, b) { RoutedEvent = what } : new MouseEventArgs(InputManager.Current.PrimaryMouseDevice, 0) { RoutedEvent = what }));
        }
        bar.Update(shell.Snap);
        Mouse(UIElement.MouseEnterEvent);
        Program.Pump(900);
        if (bar.Tip is not { IsVisible: true } tip) failures.Add("no details on hovering");
        else
        {
            Box r = Of(new System.Windows.Interop.WindowInteropHelper(tip).Handle), t = Of(tray);
            Console.WriteLine($"details: {r}");
            if (r.Bottom > t.Top || r.Right > t.Right || r.Right - r.Left < 100) failures.Add($"the details stand at {r}");
            if (shots is not null) Layout.Save(tip, Path.Combine(shots, "taskbar-tip.png"));
        }
        Mouse(UIElement.MouseLeaveEvent);
        Program.Pump(300);
        if (bar.Tip?.IsVisible == true) failures.Add("the details stay when the mouse has gone");
        Mouse(UIElement.MouseRightButtonUpEvent, MouseButton.Right);
        Program.Pump(400);
        if (!menu) failures.Add("a right click opens no menu");
        bar.CloseMenu();
        // Explorer ends: Windows destroys its windows and with them the one of the speed. It must come back.
        var gone = bar.Host!.Handle;
        bar.Host.View!.Dispatcher.Invoke(() => DestroyWindow(gone));
        Program.Pump(1500);
        if (bar.Host.Handle == gone || GetAncestor(bar.Host.Handle, 1) != tray || !IsWindowVisible(bar.Host.Handle)) failures.Add("after the end of its window the speed does not come back");
        // A refusal: the speed stands above the taskbar meanwhile, and goes in by itself.
        bar.Host!.Refuse();
        Program.Pump(700);
        var above = bar.Host.Handle;
        if (above == IntPtr.Zero || GetAncestor(above, 1) == tray || !IsWindowVisible(above) || bar.Note is null) failures.Add($"after a refusal nothing is shown, or nothing is said: {bar.Note}");
        if (shots is not null && above != IntPtr.Zero) Look2(above);
        Program.Pump(2600);
        if (GetAncestor(bar.Host.Handle, 1) != tray || bar.Note is not null) failures.Add("after a refusal it does not try again");
        var window = bar.Host!.Handle;
        prefs = prefs with { Taskbar = false };
        bar.Refresh();
        Program.Pump(400);
        if (IsWindow(window)) failures.Add("the window stays after it was turned off");
        // On and off again and again, as somebody who tries it would do.
        int inside = 0;
        for (int i = 0; i < 20; i++)
        {
            prefs = prefs with { Taskbar = true };
            bar.Refresh();
            Program.Pump(350);
            var w = bar.Host!.Handle;
            if (w != IntPtr.Zero && GetAncestor(w, 1) == tray && IsWindowVisible(w)) inside++;
            prefs = prefs with { Taskbar = false };
            bar.Refresh();
            Program.Pump(50);
        }
        Console.WriteLine($"inside the taskbar {inside} times of 20");
        if (inside < 20) failures.Add($"{20 - inside} of 20 times not inside the taskbar");
        Console.WriteLine("notes: " + string.Join(" | ", states));
        return failures;
    }

    /// <summary>
    /// What Windows does to the taskbar: another theme, a taskbar that hides, a program in full screen, and Explorer that starts again.
    /// Settings of Windows are put back. Folder windows do not survive the end of Explorer, so this runs only with --explorer.
    /// </summary>
    public static IEnumerable<string> WithExplorer(ShellVm shell, NexusClient client)
    {
        var failures = new List<string>();
        void Expect(bool ok, string what) { Console.WriteLine($"{(ok ? "ok  " : "BAD ")} {what}"); if (!ok) failures.Add(what); }
        shell.Visible = false;
        System.Windows.Application.Current.Windows.OfType<MainWindow>().First().Hide();
        var prefs = new SpeedBarPrefs(Taskbar: true, Window: true);
        using var bar = new SpeedBarControl(() => prefs, p => prefs = p, _ => { }, _ => { });
        client.Snapshot += s => System.Windows.Application.Current.Dispatcher.BeginInvoke(() => bar.Update(s));
        bar.Refresh();
        IntPtr Tray() => FindWindow("Shell_TrayWnd", null);
        Box Of(IntPtr w) { GetWindowRect(w, out var r); return r; }
        bool Inside()
        {
            IntPtr me = bar.Host!.Handle, tray = Tray();
            if (me == IntPtr.Zero || tray == IntPtr.Zero || GetAncestor(me, 1) != tray || !IsWindowVisible(me)) return false;
            Box a = Of(me), t = Of(tray), c = Of(FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null));
            return a.Left >= t.Left && a.Right <= t.Right && a.Top >= t.Top && a.Bottom <= t.Bottom && a.Right > a.Left + 20 && (a.Left >= c.Right || a.Right <= c.Left);
        }
        double Until(Func<bool> ok, double seconds) { var t = Stopwatch.StartNew(); while (!ok()) { if (t.Elapsed.TotalSeconds > seconds) return -1; Program.Pump(100); } return t.Elapsed.TotalSeconds; }
        Expect(Until(Inside, 8) >= 0, "inside the taskbar at first");

        const string Themes = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        object was = Microsoft.Win32.Registry.GetValue(Themes, "SystemUsesLightTheme", 1)!;
        void SetTheme(object value) { Microsoft.Win32.Registry.SetValue(Themes, "SystemUsesLightTheme", value, Microsoft.Win32.RegistryValueKind.DWord); SendMessageTimeout(0xFFFF, 0x1A, 0, "ImmersiveColorSet", 2, 1000, out _); }
        Color Ink() { var v = bar.Host!.View!; return v.Dispatcher.Invoke(() => v.Frame!.Ink); }
        var ink = Ink();
        try { SetTheme(was is 0 ? 1 : 0); double t = Until(() => Ink() != ink, 5); Expect(t >= 0, $"another theme: the text changes from {ink} to {Ink()} ({t:0.0} s)"); }
        finally { SetTheme(was); }
        Expect(Until(() => Ink() == ink && Inside(), 5) >= 0, "and back again");

        var data = new AppBar { Size = Marshal.SizeOf<AppBar>() };
        nint state = (nint)SHAppBarMessage(4, ref data);
        void SetState(nint value) { var d = new AppBar { Size = Marshal.SizeOf<AppBar>(), Window = Tray(), Value = value }; SHAppBarMessage(10, ref d); }
        int height = (int)SystemParameters.PrimaryScreenHeight, shownTop = Of(Tray()).Top;
        try
        {
            SetState(state | 1);
            double t = Until(() => Of(Tray()).Top > shownTop + 10, 8);
            if (t < 0) Console.WriteLine("NOT TESTED: the taskbar did not hide (the mouse or an open menu can hold it)");
            else { Program.Pump(800); Expect(Inside() && bar.Note is null, $"a hidden taskbar takes the speed with it: taskbar {Of(Tray())}, speed {Of(bar.Host!.Handle)}, screen {height}"); }
        }
        finally { SetState(state); }
        Expect(Until(() => Of(Tray()).Top == shownTop && Inside(), 8) >= 0, "and back again");

        var full = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false, Background = Brushes.Black, Left = 0, Top = 0, Width = SystemParameters.PrimaryScreenWidth, Height = SystemParameters.PrimaryScreenHeight };
        full.Show();
        full.Activate();
        if (Until(() => AskVm.FullScreen, 4) < 0) Console.WriteLine("NOT TESTED: Windows did not see the full screen");
        else
        {
            Expect(Until(() => bar.Window is { IsVisible: false }, 3) >= 0, "the small window hides in full screen");
            bar.Host!.Refuse();
            Program.Pump(1200);
            if (GetAncestor(bar.Host.Handle, 1) != Tray()) Expect(!IsWindowVisible(bar.Host.Handle), "the window above the taskbar hides as well");
        }
        full.Close();
        Expect(Until(() => bar.Window is { IsVisible: true }, 5) >= 0, "and comes back afterwards");
        Expect(Until(() => Inside() && bar.Note is null, 12) >= 0, "the speed is inside the taskbar again");

        for (int i = 1; i <= 2; i++)
        {
            var old = Tray();
            GetWindowThreadProcessId(old, out uint id);
            using (var explorer = Process.GetProcessById((int)id))
            {
                if (!explorer.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) { failures.Add("the taskbar does not belong to Explorer"); break; }
                explorer.Kill();
            }
            // Windows starts it again by itself. If it does not, nobody should be left without a taskbar.
            double t = Until(() => Tray() is var n && n != IntPtr.Zero && n != old, 12);
            if (t < 0) { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")); t = Until(() => Tray() is var n && n != IntPtr.Zero && n != old, 20); }
            double more = Until(() => Inside() && bar.Note is null, 30);
            Expect(t >= 0 && more >= 0, $"restart {i} of Explorer: new taskbar after {t:0.0} s, the speed inside it {more:0.0} s later, note {bar.Note ?? "none"}");
            Program.Pump(6000);
            Expect(Inside(), $"and still there 6 s later: taskbar {Of(Tray())}, speed {Of(bar.Host!.Handle)}");
        }
        return failures;
    }

    [StructLayout(LayoutKind.Sequential)] struct AppBar { public int Size; public IntPtr Window; public uint Message, Edge; public Box Place; public nint Value; }
    [DllImport("shell32.dll")] static extern nuint SHAppBarMessage(uint message, ref AppBar data);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr w, uint message, nint a, string b, uint flags, uint wait, out nint result);

    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; public override readonly string ToString() => $"{Left},{Top}-{Right},{Bottom}"; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string? title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w, out Box r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr w);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr w);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr w, uint what);
}
