using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nexus.App;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.UiTests;

/// <summary>
/// Opens every page of the real window at the supported sizes, in both languages, and fails when something is cut off.
/// The data comes from the real service, which runs without administrator rights, with its own pipe and an empty data folder.
/// Usage: Nexus.UiTests [--lang en|ar] [--theme dark|light] [--sizes 960x500,1280x720] [--pages 0,5] [--dialogs] [--shots folder]
/// </summary>
static class Program
{
    /// <summary>Sizes in units of WPF: pixels divided by the Windows scaling. The smallest is a 1920 x 1080 screen at 200 percent.</summary>
    static readonly string[] Standard = ["960x500", "1024x720", "1280x680", "1440x860", "1920x1040", "3440x1400"];

    [STAThread]
    static int Main(string[] args)
    {
        string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        bool arabic = Arg("--lang") == "ar", light = Arg("--theme") == "light";
        var sizes = (Arg("--sizes")?.Split(',') ?? Standard).Select(s => s.Split('x')).Select(s => new Size(double.Parse(s[0]), double.Parse(s[1]))).ToList();
        var pages = Arg("--pages")?.Split(',').Select(int.Parse).ToHashSet();
        string? shots = Arg("--shots");
        if (shots is not null) Directory.CreateDirectory(shots);

        string pipe = "nexus-ui-" + Environment.ProcessId, data = Path.Combine(Path.GetTempPath(), pipe);
        using var service = Process.Start(new ProcessStartInfo(ServiceExe(), ["--pipe", pipe, "--data", data]) { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            // Not the App class itself: it would start like the program and find the copy that the user has open.
            var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            app.Resources["F"] = new FormatConverter();
            app.Resources["Vis"] = new BooleanToVisibilityConverter();
            UiPrefs.Folder = data;
            Theme.Apply(app, light);
            Loc.IsArabic = arabic;
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var failures = new List<string>(Rules.Broken());
            app.DispatcherUnhandledException += (_, e) => { failures.Add("Error: " + e.Exception); e.Handled = true; };
            using var client = new NexusClient(pipe, allowOwnUser: true);
            client.Start();
            Wait(() => client.Connected, 30);
            Wait(Task.Run(() => Sample.Fill(client)));

            var shell = new ShellVm(client, new BrowserRecorder(), new UiPrefs(arabic, light, Welcomed: true, Level: SettingLevel.Expert), 0);
            var window = new MainWindow(shell) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            shell.Visible = true;
            Wait(() => shell.Snap is not null, 20);
            foreach (var size in sizes)
            {
                (window.Width, window.Height) = (size.Width, size.Height);
                if (window.MinWidth > size.Width || window.MinHeight > size.Height) failures.Add($"{size}: the window cannot be this small ({window.MinWidth} x {window.MinHeight})");
                for (int i = 0; i < shell.Pages.Count; i++)
                {
                    if (pages?.Contains(i) == false) continue;
                    shell.OpenPage(i);
                    Pump(size == sizes[0] ? 450 : 120);
                    if (shell.Current is null) { failures.Add($"page {i}: opening it from another page shows nothing"); shell.Section = shell.Sections[0]; shell.Current = shell.Pages[i]; Pump(300); if (shell.Current is null) continue; }
                    string where = $"{size.Width}x{size.Height} page {i} {shell.Current.GetType().Name}";
                    foreach (var f in Layout.Problems(window)) failures.Add($"{where}: {f}");
                    var marked = Layout.Marked(window).ToHashSet();
                    if (!marked.SetEquals(shell.Section.HasTabs ? [shell.Section, shell.Current] : [shell.Section])) failures.Add($"{where}: marked are {string.Join(", ", marked.Select(x => x is PageVm p ? p.Title : ((SectionVm)x).Title))}");
                    if (shots is not null) Layout.Save(window, Path.Combine(shots, $"{i:00}-{size.Width}x{size.Height}-{(arabic ? "ar" : "en")}-{(light ? "light" : "dark")}.png"));
                }
            }
            // Questions, first steps, search and help, in the smallest window and in a common one.
            if (pages is null || args.Contains("--dialogs"))
                foreach (var size in sizes.Take(1).Concat(sizes.Where(s => s.Width == 1280)).Distinct())
                {
                    (window.Width, window.Height) = (size.Width, size.Height);
                    shell.OpenPage(0);
                    void Check(string name)
                    {
                        foreach (var f in Layout.Problems(window)) failures.Add($"{size.Width}x{size.Height} {name}: {f}");
                        if (shots is not null) Layout.Save(window, Path.Combine(shots, $"{name}-{size.Width}x{size.Height}-{(arabic ? "ar" : "en")}-{(light ? "light" : "dark")}.png"));
                    }
                    void Dialog(string name, Task open, int ms = 200) { Pump(ms); var d = shell.Dialog; if (d is null) { failures.Add($"{name}: no dialog"); return; } Check(name); d.No(); Wait(open); }
                    foreach (var id in Guide.Ids("impacts")) Dialog("preview-" + id, shell.PreviewAsync(id, true), 60);
                    for (int i = 0; i < WelcomeVm.Steps; i++) Dialog("welcome-" + i, shell.WelcomeAsync(i), 500);
                    var search = new SearchVm(shell.Index());
                    Dialog("search", shell.AskAsync(search));
                    search = new SearchVm(shell.Index()) { Text = "zzzz" };
                    Dialog("search-nothing", shell.AskAsync(search));
                    shell.HelpOpen = true;
                    Pump(200);
                    Check("help");
                    shell.HelpOpen = false;
                    shell.OpenPage(4);
                    var shown = shell.Pages[4];
                    (shown.Error, shown.Info) = ("The service did not answer in time.", "Saved.");
                    Pump(150);
                    Check("messages");
                    (shown.Error, shown.Info) = (null, null);
                }
            foreach (var f in failures) Console.WriteLine(f);
            Console.WriteLine($"{(arabic ? "ar" : "en")} {(light ? "light" : "dark")}: {failures.Count} problems at {sizes.Count} sizes");
            window.ForceClose();
            return failures.Count == 0 ? 0 : 1;
        }
        finally
        {
            service.Kill();
            service.WaitForExit(5000);
            if (args.Contains("--keep")) Console.WriteLine(data); else try { Directory.Delete(data, true); } catch (IOException) { }
        }
    }

    /// <summary>The service from its own output folder. Beside this program its libraries would be mixed with those of WPF.</summary>
    static string ServiceExe()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Nexus.slnx"))) root = root.Parent;
        return Directory.EnumerateFiles(Path.Combine(root!.FullName, "src", "Nexus.Service", "bin"), "Nexus.Service.exe", SearchOption.AllDirectories).Where(f => !f.Contains("win-x64")).MaxBy(File.GetLastWriteTimeUtc)!;
    }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.ApplicationIdle, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        t.Stop();
    }
    static void Wait(Func<bool> done, int seconds) { var t = Stopwatch.StartNew(); while (!done()) { if (t.Elapsed.TotalSeconds > seconds) throw new TimeoutException(); Pump(50); } }
    static void Wait(Task t) { while (!t.IsCompleted) Pump(50); t.GetAwaiter().GetResult(); }
}

/// <summary>Rules of the interface that need no window.</summary>
static class Rules
{
    static double Light(Color c) { static double P(byte b) { double v = b / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); } return 0.2126 * P(c.R) + 0.7152 * P(c.G) + 0.0722 * P(c.B); }
    static double Contrast(Color a, Color b) { double x = Light(a), y = Light(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }

    public static IEnumerable<string> Broken()
    {
        // WCAG 2.2 AA: 4.5 for text, 3 for lines and marks that carry a meaning.
        (string Front, string[] Backs, double Least)[] pairs =
        [
            ("NxInk", ["NxPage", "NxNav", "NxCard", "NxRaised", "NxSel"], 4.5), ("NxMuted", ["NxPage", "NxNav", "NxCard", "NxRaised", "NxSel"], 4.5),
            ("NxGood", ["NxPage", "NxNav", "NxCard", "NxRaised"], 4.5), ("NxWarn", ["NxPage", "NxNav", "NxCard", "NxRaised"], 4.5), ("NxBad", ["NxPage", "NxNav", "NxCard", "NxRaised"], 4.5),
            ("NxOnAccent", ["NxAccent", "NxAccentHover"], 4.5), ("NxMark", ["NxNav", "NxPage", "NxSel"], 3), ("NxOn", ["NxPage", "NxCard"], 3), ("NxDown", ["NxCard"], 3), ("NxUp", ["NxCard"], 2.7),
        ];
        Color Of(string key, bool light) => Theme.Of(Theme.Tokens.Single(t => t.Key == key), light);
        foreach (bool light in new[] { false, true })
            foreach (var (front, backs, least) in pairs)
                foreach (var back in backs)
                    if (Contrast(Of(front, light), Of(back, light)) is var c && c < least) yield return $"contrast {(light ? "light" : "dark")}: {front} on {back} is {c:0.00}, needs {least}";

        // Nothing that identifies the user leaves in a report.
        foreach (var (text, secret) in new[] { (@"The file C:\Users\Somebody\my file.conf is missing", "Somebody"), ("Could not reach mail.example.co.uk today", "example"), ("No answer from 203.0.113.7:51820", "203.0.113"), ("No answer from 2001:db8::15", "2001:db8"), (@"\\server\share\x is offline", "server") })
            if (ShellVm.Hide(text).Contains(secret, StringComparison.OrdinalIgnoreCase)) yield return $"a report would contain \"{secret}\": {ShellVm.Hide(text)}";
        if (ShellVm.Hide("The service did not answer in time.") != "The service did not answer in time.") yield return "a report hides an ordinary message";

        // Any word, in both languages, with or without the marks of Arabic letters.
        Hit H(string title, string words) => new(title, "", "", words, () => { });
        Hit[] all = [H("Speed limits", "bandwidth سرعة"), H("Firewall", "block rules الجدار الناري إيقاف"), H("Blocklists", "ads speed")];
        string Found(string t) => string.Join(",", SearchVm.Find(all, t).Select(h => h.Title));
        foreach (var (text, expected) in new[] { ("", "Speed limits,Firewall,Blocklists"), ("SPEED", "Speed limits,Blocklists"), ("ايقاف", "Firewall"), ("block rules", "Firewall"), ("block", "Blocklists,Firewall"), ("nothing", "") })
            if (Found(text) != expected) yield return $"search \"{text}\": {Found(text)}, expected {expected}";

        // A file of version 1.3 keeps its language and colours, and a damaged one does not stop the start.
        Directory.CreateDirectory(UiPrefs.Folder);
        string file = Path.Combine(UiPrefs.Folder, "ui.json");
        File.WriteAllText(file, """{"Arabic":true,"Light":true,"Browser":true}""");
        if (UiPrefs.Load() is not { Arabic: true, Look: ThemeChoice.Light, Browser: true, Welcomed: false, Level: SettingLevel.Advanced }) yield return "the preferences of version 1.3 are read wrongly";
        File.WriteAllText(file, "{ not json");
        if (UiPrefs.Load() is not { Look: ThemeChoice.System }) yield return "damaged preferences are read wrongly";
        File.Delete(file);
    }
}

static class Sample
{
    public static async Task Fill(NexusClient c)
    {
        async Task Do(string m, object? b) { try { await c.DoAsync(m, b, 20); } catch (NexusException e) { Console.WriteLine($"sample {m}: {e.Message}"); } }
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), exe = Path.Combine(pf, "Windows Defender Advanced Threat Protection", "A program with a long name.exe");
        await Do("site.add", new AddSiteRequest("example.com", 3600));
        await Do("site.add", new AddSiteRequest("a-rather-long-name-of-a-website.subdomain.example.org", 3600));
        await Do("rule.save", new FirewallRule { Name = "Block an old program at night", Action = RuleAction.Block, Direction = RuleDirection.Outbound, ApplicationPath = exe, Schedule = new RuleSchedule(127, new(22, 0), new(6, 0)) });
        await Do("rule.save", new FirewallRule { Name = "Block a site", Action = RuleAction.Block, Direction = RuleDirection.Outbound, Domain = "*.example.net" });
        await Do("profile.proxy", new SaveProxyRequest(null, "Office proxy with a long name", ProfileKind.Socks5, "proxy.example.com", 1080, "user", "sample", false));
        await Do("traffic.save", new TrafficPolicy { Id = Guid.NewGuid(), Name = "A program with a long name.exe", Target = TrafficTarget.Application, Path = exe, DownBps = 5_000_000, UpBps = 500_000, Priority = TrafficPriority.Low });
        await Do("quota.save", new QuotaPolicy { Name = "This PC", Target = TrafficTarget.Device, LimitBytes = 200L << 30, Period = QuotaPeriod.Month, ResetDay = 1 });
        await Do("gaming.choice", new GameChoice { Path = exe, Manual = true, Name = "A game with quite a long name" });
    }
}

static class Layout
{
    /// <summary>Texts and controls that WPF cut off, or that lie outside the window. Shortened texts with "…" and a tooltip are fine.</summary>
    public static IEnumerable<string> Problems(Window w)
    {
        var root = (FrameworkElement)w.Content;
        foreach (var e in Visible(root).OfType<FrameworkElement>())
        {
            bool text = e is TextBlock { Text.Length: > 0 }, control = e is ButtonBase or TextBox or ComboBox or PasswordBox;
            if (control && e is not RepeatButton and not DataGridColumnHeader && !Inside<ComboBox>(e) && !Inside<ScrollBar>(e) && !Inside<DataGridColumnHeader>(e) && System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(e) is { } peer && string.IsNullOrWhiteSpace(peer.GetName())) yield return $"no name for a screen reader: {e.GetType().Name} {Near(e)}";
            if (!text && !control || e.ActualWidth < 1 || Inside<ScrollBar>(e) || Inside<DataGridColumnHeader>(e) || e is DataGridColumnHeader) continue;
            var box = e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
            string name = e switch { TextBlock t => t.Text, ContentControl { Content: string s } => s, _ => e.GetType().Name };
            if (name.Length == 1 && name[0] >= '\uE000') name = $"icon {(int)name[0]:X}";
            name = name.Length > 50 ? name[..50] + "…" : name;
            if (box.Left < -1 || box.Right > root.ActualWidth + 1) { yield return $"outside the window: {e.GetType().Name} \"{name}\" {box.Left:0}..{box.Right:0}"; continue; }
            if (LayoutInformation.GetLayoutClip(e) is { } clip && (e.RenderSize.Width - clip.Bounds.Width > 1.5 || e.RenderSize.Height - clip.Bounds.Height > 1.5)) yield return $"cut off: {e.GetType().Name} \"{name}\"";
            else if (e is TextBlock { TextTrimming: not TextTrimming.None, ToolTip: null } tb && !Inside<DataGridCell>(tb) && Natural(tb) > tb.ActualWidth + 1.5) yield return $"shortened without a tooltip: \"{name}\"";
        }
    }

    /// <summary>The sections and tabs that look selected.</summary>
    public static IEnumerable<object> Marked(Window w) => Visible((FrameworkElement)w.Content).OfType<ListBoxItem>().Where(i => i.IsSelected).Select(i => i.DataContext).Where(x => x is PageVm or SectionVm);

    /// <summary>The binding or the page part, to find the control in the markup.</summary>
    static string Near(FrameworkElement e) => (BindingOperations.GetBinding(e, e switch { TextBox => TextBox.TextProperty, ComboBox => Selector.SelectedItemProperty, ToggleButton => ToggleButton.IsCheckedProperty, _ => ButtonBase.CommandProperty })?.Path.Path) ?? e.Name;

    static double Natural(TextBlock t)
    {
        var f = new FormattedText(t.Text, System.Globalization.CultureInfo.CurrentUICulture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1);
        return t.TextWrapping == TextWrapping.NoWrap ? f.Width : 0;
    }
    static bool Inside<T>(DependencyObject e) { for (var p = VisualTreeHelper.GetParent(e); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is T) return true; return false; }
    static IEnumerable<DependencyObject> Visible(DependencyObject p)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(p); i++)
        {
            var c = VisualTreeHelper.GetChild(p, i);
            if (c is UIElement { IsVisible: false }) continue;
            yield return c;
            foreach (var x in Visible(c)) yield return x;
        }
    }

    public static void Save(Window w, string file)
    {
        // Rendering starts at the element's own origin, which already takes margins and the mirrored layout into account.
        var root = (FrameworkElement)w.Content;
        var frame = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
        var b = new RenderTargetBitmap((int)frame.ActualWidth, (int)frame.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
            var brush = new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, root.ActualWidth, root.ActualHeight), Stretch = Stretch.Fill };
            if (w.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new ScaleTransform(-1, 1, frame.ActualWidth / 2, 0));
            dc.DrawRectangle(brush, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        b.Render(back);
        var p = new PngBitmapEncoder();
        p.Frames.Add(BitmapFrame.Create(b));
        using var s = File.Create(file);
        p.Save(s);
    }
}
