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
/// Usage: Nexus.UiTests [--lang en|ar] [--theme dark|light] [--sizes 960x500,1280x720] [--pages 0,5] [--shots folder]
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
            app.Resources["F"] = new FormatConverter();
            app.Resources["Vis"] = new BooleanToVisibilityConverter();
            Theme.Apply(app, light);
            Loc.IsArabic = arabic;
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var failures = new List<string>();
            app.DispatcherUnhandledException += (_, e) => { failures.Add("Error: " + e.Exception); e.Handled = true; };
            using var client = new NexusClient(pipe, allowOwnUser: true);
            client.Start();
            Wait(() => client.Connected, 30);
            Wait(Task.Run(() => Sample.Fill(client)));

            var shell = new ShellVm(client, new BrowserRecorder(), new UiPrefs(arabic, light), 0);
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
                    if (shots is not null) Layout.Save(window, Path.Combine(shots, $"{i:00}-{size.Width}x{size.Height}-{(arabic ? "ar" : "en")}-{(light ? "light" : "dark")}.png"));
                }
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
            name = name.Length > 50 ? name[..50] + "…" : name;
            if (box.Left < -1 || box.Right > root.ActualWidth + 1) { yield return $"outside the window: {e.GetType().Name} \"{name}\" {box.Left:0}..{box.Right:0}"; continue; }
            if (LayoutInformation.GetLayoutClip(e) is { } clip && (e.RenderSize.Width - clip.Bounds.Width > 1.5 || e.RenderSize.Height - clip.Bounds.Height > 1.5)) yield return $"cut off: {e.GetType().Name} \"{name}\"";
            else if (e is TextBlock { TextTrimming: not TextTrimming.None, ToolTip: null } tb && !Inside<DataGridCell>(tb) && Natural(tb) > tb.ActualWidth + 1.5) yield return $"shortened without a tooltip: \"{name}\"";
        }
    }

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
