using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Nexus.Application;
using Microsoft.Win32;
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
    AskVm? _ask;
    AskWindow? _askWindow;
    SpeedBar.SpeedBarControl? _bar;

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

        if (Arg(e, "--prefs") is { } folder) UiPrefs.Folder = System.IO.Path.GetFullPath(folder); // A trial keeps the look of this user as it is.
        var prefs = UiPrefs.Load();
        if (Arg(e, "--lang") is { } lang) prefs = prefs with { Arabic = lang == "ar" };
        if (Arg(e, "--theme") is { } theme) prefs = prefs with { Theme = theme == "light" ? ThemeChoice.Light : ThemeChoice.Dark };
        Loc.IsArabic = prefs.Arabic;
        if (Portable.Active && !StartPortable()) { Shutdown(); return; }
        _client = new NexusClient(pipe, allowOwnUser: Arg(e, "--pipe") is not null);
        _client.Notified += n => Dispatcher.BeginInvoke(() => Toast(n));
        _client.Snapshot += s => Dispatcher.BeginInvoke(() => { if (s.Update?.Stage == UpdateStage.Installing) { CloseForUpdate(); return; } _quiet = s.Situation?.Quiet == true; Ask(s.Questions); _bar?.Update(s); });
        _client.ConnectionChanged += on => { if (!on) Dispatcher.BeginInvoke(() => { Ask([]); _bar?.Update(null); }); };
        _client.Start();
        int page = Enum.TryParse<PageId>(Arg(e, "--page"), true, out var p) ? (int)p : 0; // A name or a number.
        if (prefs.Browser) _browser.TryTurnOn();
        BuildTray();
        Open(prefs, page, show: !e.Args.Contains("--tray"));
        _bar = new SpeedBar.SpeedBarControl(() => _shell!.Prefs.Speed, p => _shell!.SetBar(p), OpenAt, FillLock);
        _bar.NoteChanged += n => _shell!.BarNote = n;
        _bar.Refresh();
        if (Portable.Active) Starting();
        if (e.Args.Contains("--updated")) _shell!.Current.Info = Loc.T("NEXUS was updated. Your settings and rules are still there.");
        if (e.Args.Contains("--not-updated")) _shell!.Current.Error = Loc.T("NEXUS could not be updated. The version before still works.");
        SystemEvents.UserPreferenceChanged += (_, x) => { if (x.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color) Dispatcher.BeginInvoke(FollowWindows); };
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

    (bool Light, bool Contrast) _look;
    /// <summary>Windows changed its colours: from day to night, or to a contrast theme.</summary>
    void FollowWindows()
    {
        if (_shell is null || (_shell.Prefs.IsLight, SystemParameters.HighContrast) == _look) return;
        Recolour();
    }

    /// <summary>Other colours in the window that is open. It keeps its place, its contents and an open question, and does not come to the front.</summary>
    void Recolour()
    {
        _look = (_shell!.Prefs.IsLight, SystemParameters.HighContrast);
        Theme.Apply(this, _look.Light);
        _window!.Repaint();
    }

    static string? Arg(StartupEventArgs e, string name) { int i = Array.IndexOf(e.Args, name); return i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : null; }

    /// <summary>The language changes by building the window again, so every text is consistent.</summary>
    void Open(UiPrefs prefs, int page, bool show)
    {
        Loc.IsArabic = prefs.Arabic;
        _look = (prefs.IsLight, SystemParameters.HighContrast);
        Theme.Apply(this, prefs.IsLight);
        var old = _window;
        var before = _shell;
        _shell = new ShellVm(_client!, _browser, prefs, page) { Restart = Portable.Active ? StartAgain : null, HelpOpen = before?.HelpOpen == true };
        _shell.Starting = before?.Starting ?? Portable.Active;
        _shell.LookChanged += () => Dispatcher.BeginInvoke(() => { if (_shell.Prefs.Arabic == Loc.IsArabic) Recolour(); else Open(_shell.Prefs, Array.IndexOf(_shell.Pages.ToArray(), _shell.Current), true); });
        _shell.BarChanged += () => _bar?.Refresh();
        _shell.BarNote = _bar?.Note;
        _window = new MainWindow(_shell);
        if (old is not null) { (_window.Left, _window.Top, _window.Width, _window.Height, _window.WindowStartupLocation) = (old.Left, old.Top, old.Width, old.Height, WindowStartupLocation.Manual); }
        MainWindow = _window;
        if (show) ShowWindow();
        old?.ForceClose();
        _shell.QuestionsWanted += () => { _ask?.ShowAll(); _askWindow?.Follow(); };
        BuildAsk();
        // Changing the language in the first steps builds the window again; they go on where they were.
        int? step = before?.Dialog is WelcomeVm w ? w.Step : !prefs.Welcomed && before is null && show ? 0 : null;
        before?.Detach();
        if (step is { } n) _ = _shell.WelcomeAsync(n);
    }

    /// <summary>In the language of the window. A question that is open is asked again in it.</summary>
    void BuildAsk()
    {
        _askWindow?.End();
        _ask = new AskVm(a => _client!.DoAsync("ask.answer", a));
        _askWindow = new AskWindow(_ask, () => _shell!.Zoom / 100.0);
        _ask.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AskVm.Wanted)) _askWindow.Follow(); };
        Ask(_shell!.Snap?.Questions ?? []);
    }
    void Ask(IReadOnlyList<ConnectionQuestion> all) { _ask?.Update(all); _askWindow?.Follow(); }
    bool _quiet;

    void StartAgain()
    {
        if (DateTime.UtcNow - _asked < TimeSpan.FromSeconds(20)) return; // Still starting.
        if (StartPortable()) Starting();
    }

    /// <summary>Until the other part answers, the window says that it starts, and not that it is missing.</summary>
    void Starting()
    {
        _shell!.Starting = true;
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) => { if (!_client!.Connected && DateTime.UtcNow - _asked < TimeSpan.FromSeconds(45)) return; t.Stop(); _shell!.Starting = false; };
        t.Start();
    }

    /// <summary>From the speed on the taskbar. The settings open at its own rows.</summary>
    void OpenAt(PageId? page)
    {
        if (page is { } p) _shell!.OpenPage(p);
        if (page == PageId.Settings && _shell!.Current is SettingsVm s) s.Show(s.All.First(r => r.Id == "bartaskbar"));
        ShowWindow();
    }

    void ShowWindow() { _window!.Show(); if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal; _window.Activate(); }

    void BuildTray()
    {
        using var icon = GetResourceStream(new Uri("Assets/nexus.ico", UriKind.Relative))!.Stream;
        _tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(icon), Text = "NEXUS", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
        _tray.ContextMenuStrip.Items.Add(Loc.T("Open NEXUS"), null, (_, _) => ShowWindow());
        _tray.ContextMenuStrip.Opening += (_, e) => { FillTray(_tray.ContextMenuStrip.Items); e.Cancel = false; };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
    }

    /// <summary>Built each time it opens, so it always shows the present state and language.</summary>
    void FillTray(Forms.ToolStripItemCollection items)
    {
        items.Clear();
        _tray!.ContextMenuStrip!.RightToLeft = Loc.IsArabic ? Forms.RightToLeft.Yes : Forms.RightToLeft.No;
        items.Add(Loc.T("Open NEXUS"), null, (_, _) => ShowWindow());
        if (_client!.Connected && _shell is { } s)
        {
            items.Add(new Forms.ToolStripSeparator());
            FillLock(items);
            if (s.CanInstall) items.Add(Loc.T("Update NEXUS…"), null, (_, _) => { ShowWindow(); _ = s.InstallUpdateCommand.ExecuteAsync(null); });
            if (s.QuestionCount > 0) items.Add(Loc.T("Show the question"), null, (_, _) => s.ShowQuestionsCommand.Execute(null));
            items.Add($"{Loc.T("Modes")}: {s.SituationText}", null, (_, _) => { s.OpenPage(PageId.Modes); ShowWindow(); });
            items.Add(new Forms.ToolStripSeparator());
        }
        SpeedBar.SpeedBarControl.AddSwitches(items, _shell!.Prefs.Speed, _shell.SetBar);
        items.Add(new Forms.ToolStripSeparator());
        items.Add(Loc.T("Exit"), null, (_, _) => Shutdown());
    }

    void FillLock(Forms.ToolStripItemCollection items)
    {
        if (!_client!.Connected || _shell is not { } s) return;
        if (s.LockOn) { items.Add(Loc.T("Turn the internet on"), null, (_, _) => _ = s.ToggleLockCommand.ExecuteAsync(null)); return; }
        var stop = new Forms.ToolStripMenuItem(Loc.T("Lock the internet"));
        foreach (var (text, minutes) in new (string, double?)[] { ("For 5 minutes", 5), ("For 15 minutes", 15), ("For one hour", 60), ("Until I turn it on again", null) }) stop.DropDownItems.Add(Loc.T(text), null, (_, _) => _ = s.LockAsync(minutes));
        items.Add(stop);
    }

    /// <summary>The files are about to be replaced. Chrome must not start the bridge meanwhile; the next start of NEXUS registers it again.</summary>
    void CloseForUpdate() { _client!.Dispose(); Nexus.Engine.Browser.BrowserSetup.Unregister(); Shutdown(); }

    void Toast(Notification n) { if (!_quiet || n.Kind is NotificationKind.TunnelDown or NotificationKind.DnsLeak or NotificationKind.SecurityAlert or NotificationKind.QuotaReached or NotificationKind.Error) Balloon(n); }
    void Balloon(Notification n) => _tray?.ShowBalloonTip(5000, Loc.T(n.Title), n.Detail.Length > 0 ? Loc.T(n.Detail) : " ", n.Kind is NotificationKind.TunnelDown or NotificationKind.WebsiteDown or NotificationKind.DnsLeak or NotificationKind.SecurityAlert or NotificationKind.Error ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    protected override void OnExit(ExitEventArgs e)
    {
        // Nothing of the portable copy stays behind: its other part gives the network back and ends.
        if (Portable.Active && _client is { } c) try { Task.Run(() => c.DoAsync(Portable.ExitCommand, null, 4)).Wait(); } catch (AggregateException x) { Trace.TraceWarning(x.InnerException?.Message); }
        _bar?.Dispose(); _tray?.Dispose(); _client?.Dispose(); _browser.Dispose();
        base.OnExit(e);
    }
}
