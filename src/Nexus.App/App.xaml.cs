using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Nexus.Application;
using Nexus.Domain;
using Forms = System.Windows.Forms;

namespace Nexus.App;

public partial class App : System.Windows.Application
{
    Mutex? _single;
    EventWaitHandle? _show, _exit;
    NexusClient? _client;
    readonly BrowserRecorder _browser = new();
    MainWindow? _window;
    string _pipe = "";
    DateTime _asked;
    ShellVm? _shell;
    Forms.NotifyIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string pipe = _pipe = Arg(e, "--pipe") ?? (Portable.Active ? Portable.PipeName : IpcProtocol.PipeName);
        if (Arg(e, "--startup") is { } startup) { Nexus.App.Startup.Enabled = startup == "on"; if (startup == "off") Nexus.Engine.Browser.BrowserSetup.Unregister(); Shutdown(); return; }
        using (var exit = new EventWaitHandle(false, EventResetMode.AutoReset, "NEXUS.App.Exit." + pipe, out bool nobody))
            if (e.Args.Contains("--exit")) { if (pipe == IpcProtocol.PipeName) Nexus.Engine.Browser.BrowserSetup.Unregister(); if (!nobody) { exit.Set(); Thread.Sleep(1500); } Shutdown(); return; } // Used by setup before it replaces files. Chrome must not start the bridge meanwhile; the next start of NEXUS registers it again.
        _single = new Mutex(true, "NEXUS.App." + pipe, out bool first);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, "NEXUS.App.Show." + pipe);
        if (!first) { _show.Set(); Shutdown(); return; }
        DispatcherUnhandledException += (_, x) => { x.Handled = true; Trace.TraceError(x.Exception.ToString()); if (_shell is not null) _shell.Current.Error = x.Exception.Message; };

        var prefs = UiPrefs.Load();
        if (Arg(e, "--lang") is { } lang) prefs = prefs with { Arabic = lang == "ar" };
        if (Arg(e, "--theme") is { } theme) prefs = prefs with { Light = theme == "light" };
        Loc.IsArabic = prefs.Arabic;
        if (Portable.Active && !StartPortable()) { Shutdown(); return; }
        _client = new NexusClient(pipe);
        _client.Notified += n => Dispatcher.BeginInvoke(() => Toast(n));
        _client.Start();
        int page = int.TryParse(Arg(e, "--page"), out var p) ? p : 0;
        if (prefs.Browser) _browser.TryTurnOn();
        BuildTray();
        Open(prefs, page, show: !e.Args.Contains("--tray"));
        _exit = new EventWaitHandle(false, EventResetMode.AutoReset, "NEXUS.App.Exit." + pipe);
        ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => Dispatcher.BeginInvoke(() => Shutdown()), null, Timeout.Infinite, true);
        ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(() => { ShowWindow(); if (Portable.Active && DateTime.UtcNow - _asked > TimeSpan.FromMinutes(1)) StartPortable(); }), null, Timeout.Infinite, false);
    }

    /// <summary>
    /// The portable copy has no Windows service, so the window starts the part that needs administrator rights itself. Windows
    /// asks once. If that part still runs, because the window ended unexpectedly, nothing is asked.
    /// </summary>
    bool StartPortable()
    {
        while (!Portable.Running(_pipe))
        {
            try
            {
                Process.Start(new ProcessStartInfo(System.IO.Path.Combine(AppContext.BaseDirectory, "Nexus.Service.exe"), "--portable") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })?.Dispose();
                _asked = DateTime.UtcNow; // Starting takes a while. A second double-click must not ask Windows again meanwhile.
                return true;
            }
            catch (System.ComponentModel.Win32Exception x)
            {
                string why = x.NativeErrorCode == 1223 ? Loc.T("NEXUS needs administrator rights to watch and protect the network. Ask Windows again?") : Loc.T("Windows could not start NEXUS. Try again?") + "\n\n" + x.Message;
                if (MessageBox.Show(why, "NEXUS", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes, Loc.IsArabic ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0) != MessageBoxResult.Yes) return false;
            }
        }
        return true;
    }

    static string? Arg(StartupEventArgs e, string name) { int i = Array.IndexOf(e.Args, name); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }

    /// <summary>Language and theme change by building the window again, so every string and brush is consistent.</summary>
    void Open(UiPrefs prefs, int page, bool show)
    {
        Loc.IsArabic = prefs.Arabic;
        ThemeMode = prefs.Light ? ThemeMode.Light : ThemeMode.Dark;
        Palette(prefs.Light);
        var old = _window;
        _shell?.Detach();
        _shell = new ShellVm(_client!, _browser, prefs, page);
        _shell.LookChanged += () => Dispatcher.BeginInvoke(() => Open(_shell.Prefs, Array.IndexOf(_shell.Pages.ToArray(), _shell.Current), true));
        _window = new MainWindow(_shell);
        if (old is not null) { (_window.Left, _window.Top, _window.Width, _window.Height, _window.WindowStartupLocation) = (old.Left, old.Top, old.Width, old.Height, WindowStartupLocation.Manual); }
        MainWindow = _window;
        if (show) ShowWindow();
        old?.ForceClose();
    }

    void Palette(bool light)
    {
        void Set(string key, string dark, string bright) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark)); b.Freeze(); Resources[key] = b; }
        Set("NxPage", "#0b0b0b", "#f9f9f9"); Set("NxCard", "#191919", "#ffffff"); Set("NxLine", "#303030", "#e7e7e7");
        Set("NxInk", "#efefef", "#191919"); Set("NxMuted", "#9c9c9c", "#666666");
        Set("NxSel", "#1f3a57", "#d5e6fa"); Set("NxDown", "#338ced", "#257de0"); Set("NxUp", "#e76624", "#f47230");
        Set("NxGood", "#0aac23", "#008a17"); Set("NxWarn", "#fbb315", "#a86f00"); Set("NxBad", "#eb6263", "#dc3c3d");
    }

    void ShowWindow() { _window!.Show(); if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal; _window.Activate(); }

    void BuildTray()
    {
        using var icon = GetResourceStream(new Uri("Assets/nexus.ico", UriKind.Relative))!.Stream;
        _tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon), Text = "NEXUS", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
        _tray.ContextMenuStrip.Items.Add(Loc.T("Open NEXUS"), null, (_, _) => ShowWindow());
        _tray.ContextMenuStrip.Items.Add(Loc.T("Exit"), null, (_, _) => Shutdown());
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
    }

    void Toast(Notification n) => _tray?.ShowBalloonTip(5000, Loc.T(n.Title), n.Detail.Length > 0 ? Loc.T(n.Detail) : " ", n.Kind is NotificationKind.TunnelDown or NotificationKind.WebsiteDown or NotificationKind.DnsLeak or NotificationKind.SecurityAlert or NotificationKind.Error ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    protected override void OnExit(ExitEventArgs e)
    {
        // Nothing of the portable copy stays behind: its other part gives the network back and ends.
        if (Portable.Active && _client is { } c) try { Task.Run(() => c.DoAsync(Portable.ExitCommand, null, 4)).Wait(); } catch (AggregateException x) { Trace.TraceWarning(x.InnerException?.Message); }
        _tray?.Dispose(); _client?.Dispose(); _browser.Dispose();
        base.OnExit(e);
    }
}
