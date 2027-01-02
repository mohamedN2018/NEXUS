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
/// With --sample it uses invented data instead and only makes pictures, see <see cref="SampleService"/>.
/// Usage: Nexus.UiTests [--sample] [--lang en|ar] [--theme dark|light] [--sizes 960x500,1280x720] [--pages 0,5] [--dialogs] [--shots folder]
/// </summary>
static class Program
{
    /// <summary>Sizes in units of WPF: pixels divided by the Windows scaling. The smallest is a 1920 x 1080 screen at 200 percent.</summary>
    static readonly string[] Standard = ["960x500", "1024x720", "1280x680", "1440x860", "1920x1040", "3440x1400"];

    [STAThread]
    static int Main(string[] args)
    {
        string? Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        string code = Arg("--lang") ?? "en"; bool arabic = code == "ar", light = Arg("--theme") == "light";
        var sizes = (Arg("--sizes")?.Split(',') ?? Standard).Select(s => s.Split('x')).Select(s => new Size(double.Parse(s[0]), double.Parse(s[1]))).ToList();
        var pages = Arg("--pages")?.Split(',').Select(int.Parse).ToHashSet();
        string? shots = Arg("--shots");
        if (shots is not null) Directory.CreateDirectory(shots);

        string pipe = "nexus-ui-" + Environment.ProcessId, data = Path.Combine(Path.GetTempPath(), pipe);
        bool sample = args.Contains("--sample");
        using var invented = sample ? new SampleService(pipe) : null;
        invented?.Start();
        Layout.Mark = sample ? arabic ? "بيانات توضيحية" : "Sample data" : null;
        using var service = sample ? null : Process.Start(new ProcessStartInfo(ServiceExe(), ["--pipe", pipe, "--data", data]) { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            // Not the App class itself: it would start like the program and find the copy that the user has open.
            var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            app.Resources["F"] = new FormatConverter();
            app.Resources["Vis"] = new BooleanToVisibilityConverter();
            UiPrefs.Folder = data;
            Theme.Motion = false;
            if (Arg("--scale") is { } scale) Layout.Scale = double.Parse(scale, System.Globalization.CultureInfo.InvariantCulture);
            Theme.Apply(app, light);
            Loc.Language = Language.Of(code); if (Loc.Language.Code != code) throw new ArgumentException("No such language: " + code);
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            var failures = new List<string>(Rules.Broken());
            app.DispatcherUnhandledException += (_, e) => { failures.Add("Error: " + e.Exception); e.Handled = true; };
            using var client = new NexusClient(pipe, allowOwnUser: true);
            client.Start();
            Wait(() => client.Connected, 30);
            if (!sample) Wait(Task.Run(() => Sample.Fill(client)));

            if (sample) { NetToolsVm.ReadAdapters = () => SampleService.Adapters; Browsers.WithOwnDns = () => ["Edge"]; }
            var shell = new ShellVm(client, new BrowserRecorder(), new UiPrefs(arabic, light, Welcomed: true, Level: SettingLevel.Expert, Language: code), 0);
            var window = new MainWindow(shell) { WindowStartupLocation = WindowStartupLocation.Manual, Left = args.Contains("--screen") ? 60 : -20000, Top = args.Contains("--screen") ? 60 : 0, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            shell.Visible = true;
            if (Arg("--zoom") is { } zoom) shell.Zoom = int.Parse(zoom, System.Globalization.CultureInfo.InvariantCulture);
            Wait(() => shell.Snap is not null, 20);
            if (Arg("--wait") is { } seconds) Pump(int.Parse(seconds) * 1000); // For a picture with a filled chart.
            foreach (var size in sizes)
            {
                (window.Width, window.Height) = (size.Width, size.Height);
                if (window.MinWidth > size.Width || window.MinHeight > size.Height) failures.Add($"{size}: the window cannot be this small ({window.MinWidth} x {window.MinHeight})");
                for (int i = 0; i < shell.Pages.Count; i++)
                {
                    if (pages?.Contains(i) == false) continue;
                    shell.OpenPage((PageId)i);
                    Pump(sample ? 1500 : size == sizes[0] ? 450 : 120);
                    if (sample && shell.Current is TalksVm) shell.Current.Info = null;
                    if (sample && shell.Current is UsageVm { Back: 0 } usage) { usage.SheetOlderCommand.Execute(null); Pump(300); } // A whole month.
                    if (shell.Current is AppsVm && args.Contains("--details")) { shell.OpenProgram(((Row<AppTraffic>)((AppsVm)shell.Current).Rows.Cast<object>().First()).Data.Key); Pump(900); }
                    if (sample && shell.Current is NetToolsVm tools) { SampleService.Fill(tools); Pump(300); }
                    if (shell.Current is ActivityVm { Rows.Count: > 0 } live && live.Rows.FirstOrDefault(r => r is { IsProgram: true, Count: > 1, Open: false }) is { } first) { live.ExpandCommand.Execute(first); live.Selected = first; Pump(300); }
                    if (shell.Current is null) { failures.Add($"page {i}: opening it from another page shows nothing"); shell.Section = shell.Sections[0]; shell.Current = shell.Pages[i]; Pump(300); if (shell.Current is null) continue; }
                    string where = $"{size.Width}x{size.Height} page {i} {shell.Current.GetType().Name}";
                    foreach (var f in Layout.Problems(window)) failures.Add($"{where}: {f}");
                    if (shell.Current is LanVm { Rows.Count: > 0 } lan)
                    {
                        // Again with one device open, and as a map.
                        foreach (var map in new[] { false, true })
                        {
                            lan.Map = map; lan.Selected = lan.Rows.FirstOrDefault(r => !r.Data.IsThisPc && !r.Data.IsGateway); Pump(500);
                            foreach (var f in Layout.Problems(window)) failures.Add($"{where} {(map ? "as a map" : "with a device")}: {f}");
                            if (shots is not null) Layout.Save(window, Path.Combine(shots, $"08{(map ? "map" : "one")}-{size.Width}x{size.Height}-{code}-{(light ? "light" : "dark")}.png"));
                        }
                        (lan.Map, lan.Selected) = (false, null); Pump(200);
                    }
                    if (shell.Current is AppsVm { Selected: null } list && list.Rows.Cast<Row<AppTraffic>>().FirstOrDefault() is { } some)
                    {
                        // Again with the details of a program beside the table.
                        list.Selected = some;
                        Pump(250);
                        foreach (var f in Layout.Problems(window)) failures.Add($"{where} with details: {f}");
                        list.Selected = null;
                        Pump(50);
                    }
                    var marked = Layout.Marked(window).ToHashSet();
                    if (!marked.SetEquals(shell.Section.HasTabs ? [shell.Section, shell.Current] : [shell.Section])) failures.Add($"{where}: marked are {string.Join(", ", marked.Select(x => x is PageVm p ? p.Title : ((SectionVm)x).Title))}");
                    if (shots is not null) Layout.Save(window, Path.Combine(shots, $"{i:00}-{size.Width}x{size.Height}-{code}-{(light ? "light" : "dark")}.png"));
                }
            }
            if (args.Contains("--screen") && shots is not null)
            {
                // The title bar exists only on the screen, so this one picture is taken from there, of this window alone.
                (window.Width, window.Height, window.Topmost) = (1280, 760, true);
                shell.OpenPage((PageId)(pages?.First() ?? 0));
                Pump(1200);
                var dpi = VisualTreeHelper.GetDpi(window);
                using var shot = new System.Drawing.Bitmap((int)(window.ActualWidth * dpi.DpiScaleX), (int)(window.ActualHeight * dpi.DpiScaleY));
                using (var g = System.Drawing.Graphics.FromImage(shot)) g.CopyFromScreen((int)(window.Left * dpi.DpiScaleX), (int)(window.Top * dpi.DpiScaleY), 0, 0, shot.Size);
                shot.Save(Path.Combine(shots, $"screen-{code}-{(light ? "light" : "dark")}.png"));
            }
            if (Arg("--bar") is { } live2) foreach (var f in SpeedTest.OnTaskbar(shell, client, int.Parse(live2), shots)) failures.Add("taskbar: " + f);
            if (args.Contains("--internet"))
            {
                // The tools against the real internet. By hand only, because the result depends on the line.
                shell.OpenPage(PageId.NetTools);
                var t = shell.Pages.OfType<NetToolsVm>().Single();
                t.Host = "example.com";
                t.LookUpCommand.Execute(null); Wait(() => !t.Busy, 20);
                t.TestPortCommand.Execute(null); Wait(() => !t.Busy, 20);
                Console.WriteLine($"{t.LookupNote} {t.PortResult} {t.Error}");
                foreach (var a in t.Addresses ?? []) Console.WriteLine($"  {a.Address} {a.Kind} {a.Country} {a.Owner}");
                t.Host = "1.1.1.1";
                t.PingCommand.Execute(null); Pump(6000); Console.WriteLine(t.PingResult);
                var watch = Stopwatch.StartNew();
                t.TraceCommand.Execute(null); Wait(() => !t.Tracing, 90);
                Console.WriteLine($"{watch.Elapsed.TotalSeconds:0.0} s, {t.Hops?.Count} steps {t.Error} {t.Info}");
                foreach (var h in t.Hops ?? []) Console.WriteLine($"  {h.Number} {(h.Address is null ? "-" : h.Number is 1 or 2 ? "(near)" : h.Address)} {h.Ms:0} ms {h.Country} {h.Owner}");
                if (t.PingResult is not { Lost: < 3 } || t.Hops is not { Count: > 1 } || t.PortOpen != true) failures.Add("internet: a tool found nothing");
            }
            if (args.Contains("--explorer")) foreach (var f in SpeedTest.WithExplorer(shell, client)) failures.Add("taskbar: " + f);
            if (pages is null || args.Contains("--dialogs")) foreach (var f in LanguageTest.Broken()) failures.Add("language: " + f);
            if (pages is null || args.Contains("--dialogs")) foreach (var f in SpeedTest.Small(shell, shots, $"{code}-{(light ? "light" : "dark")}")) failures.Add("speed: " + f);
            if (!sample && (pages is null || args.Contains("--dialogs"))) foreach (var f in Behaviour.Broken(shell, window, client, light)) failures.Add("behaviour: " + f);
            // Questions, first steps, search and help, in the smallest window and in a common one.
            if (pages is null || args.Contains("--dialogs"))
                foreach (var size in sizes.Take(1).Concat(sizes.Where(s => s.Width == 1280)).Distinct())
                {
                    (window.Width, window.Height) = (size.Width, size.Height);
                    shell.OpenPage(PageId.Overview);
                    void Check(string name)
                    {
                        foreach (var f in Layout.Problems(window)) failures.Add($"{size.Width}x{size.Height} {name}: {f}");
                        if (shots is not null) Layout.Save(window, Path.Combine(shots, $"{name}-{size.Width}x{size.Height}-{code}-{(light ? "light" : "dark")}.png"));
                    }
                    void Dialog(string name, Task open, int ms = 200) { Pump(ms); var d = shell.Dialog; if (d is null) { failures.Add($"{name}: no dialog"); return; } Check(name); d.No(); Wait(open); }
                    var locking = new LockVm();
                    Dialog("lock-time", shell.AskAsync(locking));
                    foreach (var id in Guide.Ids("impacts")) Dialog("preview-" + id, shell.PreviewAsync(id, true), 60);
                    for (int i = 0; i < WelcomeVm.Steps; i++) Dialog("welcome-" + i, shell.WelcomeAsync(i), 500);
                    if (sample)
                    {
                        // What the window says about a new version, from the notice to a failure.
                        var usual = shell.Snap!;
                        foreach (var (name, u) in new (string, UpdateProgress?)[] { ("update-found", null), ("update-loading", new(UpdateStage.Downloading, "9.9.9", 42)), ("update-failed", new(UpdateStage.Failed, "9.9.9", 0, "The new version could not be downloaded. Try again later.")) }) { shell.Snap = usual with { NewVersion = "9.9.9", Update = u }; Pump(120); Check(name); }
                        shell.Snap = usual;
                    }
                    var search = new SearchVm(shell.Index());
                    Dialog("search", shell.AskAsync(search));
                    search = new SearchVm(shell.Index()) { Text = "zzzz" };
                    Dialog("search-nothing", shell.AskAsync(search));
                    shell.HelpOpen = true;
                    Pump(200);
                    Check("help");
                    shell.HelpOpen = false;
                    shell.OpenPage(PageId.Smart);
                    var shown = shell.Pages[4];
                    (shown.Error, shown.Info) = ("The service did not answer in time.", "Saved.");
                    Pump(150);
                    Check("messages");
                    (shown.Error, shown.Info) = (null, null);
                }
            if (pages is null || args.Contains("--dialogs"))
            {
                // The small window that asks for a program: a short case and the longest one.
                AnswerRequest? sent = null;
                var ask = new AskVm(a => { sent = a; return Task.CompletedTask; });
                var small = new AskWindow(ask) { Left = -20000, Top = 0 };
                string own = Environment.ProcessPath!;
                if (sample)
                {
                    ask.Update([SampleService.Asked]);
                    small.Show();
                    Pump(1200);
                    if (shots is not null) Layout.Save(small, Path.Combine(shots, $"ask-{code}-{(light ? "light" : "dark")}.png"));
                    ask.Update([]);
                }
                ConnectionQuestion q = new() { Path = own, Name = "Sample program", Publisher = null, Address = "203.0.113.7", Port = 443, Protocol = "TCP", At = DateTimeOffset.Now };
                ask.Update([q, q with { Path = own + "x" }]);
                small.Show();
                Pump(300);
                if (ask.Ready) failures.Add("ask: a click at the first moment would answer the question");
                ask.AllowCommand.Execute(null);
                if (sent is not null) failures.Add("ask: answered before it could be read");
                Pump(900);
                foreach (var (name, x) in new[] { ("ask", q), ("ask-long", q with { Path = own, Name = "A program with quite a long name that needs a second line in the window", Publisher = "A publisher with a long name and a legal form GmbH & Co. KG", Address = "8.8.8.8", Domain = "a-rather-long-name-of-a-server.subdomain.of-a-company.example.org", Changed = true }) })
                {
                    ask.Update([]);
                    ask.Update([x, q with { Path = own + "x" }]);
                    Pump(300);
                    foreach (var f in Layout.Problems(small)) failures.Add($"{name}: {f}");
                    if (shots is not null && !sample) Layout.Save(small, Path.Combine(shots, $"{name}-{code}-{(light ? "light" : "dark")}.png"));
                }
                Pump(700);
                ask.BlockCommand.Execute(null);
                if (sent is not { Allow: false, For: AnswerFor.Always } || ask.Question?.Path != own + "x") failures.Add("ask: the answer is wrong, or the next program is not asked for");
                ask.LaterCommand.Execute(null);
                if (ask.Wanted) failures.Add("ask: \"later\" does not close the question");
                small.End();
            }
            foreach (var f in failures) Console.WriteLine(f);
            Console.WriteLine($"{code} {(light ? "light" : "dark")}: {failures.Count} problems at {sizes.Count} sizes");
            window.ForceClose();
            return failures.Count == 0 ? 0 : 1;
        }
        finally
        {
            service?.Kill();
            service?.WaitForExit(5000);
            // A killed service leaves its network trace running in Windows.
            if (service is not null) using (var tidy = Process.Start(new ProcessStartInfo(service.StartInfo.FileName, ["--restore", "--data", data, "--pipe", pipe]) { UseShellExecute = false, CreateNoWindow = true })) tidy?.WaitForExit(10_000);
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

    internal static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.ApplicationIdle, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        t.Stop();
    }
    internal static void Wait(Func<bool> done, int seconds) { var t = Stopwatch.StartNew(); while (!done()) { if (t.Elapsed.TotalSeconds > seconds) throw new TimeoutException(); Pump(50); } }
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
            ("NxOnAccent", ["NxAccent", "NxAccentHover"], 4.5), ("NxLink", ["NxPage", "NxCard", "NxRaised"], 4.5), ("NxOnTile", ["NxTile", "NxTile2", "NxTile3", "NxTile4", "NxTile5"], 4.5), ("NxDown", ["NxUp"], 1.25), ("NxOnAccent", ["NxOn"], 3), ("NxMark", ["NxNav", "NxPage", "NxSel"], 3), ("NxOn", ["NxPage", "NxCard"], 3), ("NxDown", ["NxCard"], 3), ("NxUp", ["NxCard"], 3),
        ];
        Color Of(string key, bool light) => Theme.Of(Theme.Tokens.Single(t => t.Key == key), light);
        foreach (bool light in new[] { false, true })
            foreach (var (front, backs, least) in pairs)
                foreach (var back in backs)
                    if (Contrast(Of(front, light), Of(back, light)) is var c && c < least) yield return $"contrast {(light ? "light" : "dark")}: {front} on {back} is {c:0.00}, needs {least}";

        // Nothing that identifies the user leaves in a report.
        foreach (var (text, secret) in new[] { (@"The file C:\Users\Somebody\my file.conf is missing", "Somebody"), ("Could not reach mail.example.co.uk today", "example"), ("No answer from 203.0.113.7:51820", "203.0.113"), ("No answer from 2001:db8::15", "2001:db8"), (@"\\server\share\x is offline", "server"), (@"Access to \\nas\My Docs\Ahmed\x.csv is denied", "Ahmed"), ("Could not find mail.example.com.", "example"), ("Could not find موقع.مصر today", "موقع"), ("The tunnel My Company is not connected.", "Company") })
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
        if (UiPrefs.Load() is not { Lang.Code: "ar", Look: ThemeChoice.Light, Browser: true, Welcomed: false, Level: SettingLevel.Advanced }) yield return "the preferences of version 1.3 are read wrongly";
        File.WriteAllText(file, "{ not json");
        if (UiPrefs.Load() is not { Look: ThemeChoice.System }) yield return "damaged preferences are read wrongly";
        File.Delete(file);
    }
}

/// <summary>What the pages do, tried in the real window with the real service.</summary>
static class Behaviour
{
    public static IEnumerable<string> Broken(ShellVm shell, MainWindow window, NexusClient client, bool light)
    {
        var failures = new List<string>();
        void Expect(bool ok, string what) { if (!ok) failures.Add(what); }
        NexusSettings Saved() { var t = client.GetAsync<NexusSettings>("settings"); Program.Wait(() => t.IsCompleted, 10); return t.Result; }

        // Three settings changed faster than one can be saved: none is lost, and the rows show what the service has.
        shell.OpenPage(PageId.Settings);
        Program.Pump(500);
        var page = (SettingsVm)shell.Current;
        T Row<T>(string id) where T : SettingVm => (T)page.All.Single(r => r.Id == id);
        var before = Saved();
        Row<ToggleSetting>("history").Value = !before.KeepConnectionHistory;
        Row<ToggleSetting>("queries").Value = !before.LogDnsQueries;
        Row<NumberSetting>("days").Value = "12";
        Program.Wait(() => !page.Busy, 20);
        var after = Saved();
        Expect(after.KeepConnectionHistory != before.KeepConnectionHistory && after.LogDnsQueries != before.LogDnsQueries && after.HistoryDays == 12, "a setting that was changed while another was being saved is lost");
        Expect(Row<ToggleSetting>("history").Value == after.KeepConnectionHistory && Row<ToggleSetting>("queries").Value == after.LogDnsQueries && page.Info is not null, "the settings show other values than the service has");
        // A refused value is told, even if a later change works, and does not stay on the screen.
        Row<NumberSetting>("days").Value = "9999";
        Row<ToggleSetting>("history").Value = before.KeepConnectionHistory;
        Program.Wait(() => !page.Busy, 20);
        Expect(page.Error is not null && Row<NumberSetting>("days").Value == "12" && Saved().KeepConnectionHistory == before.KeepConnectionHistory, "a refused setting is not told or stays on the screen");
        (page.Error, page.Info) = (null, null);
        // Ctrl+B and the row for the menu are the same switch.
        shell.NarrowMenu = !shell.NarrowMenu;
        Expect(Row<ToggleSetting>("menu").Value == shell.NarrowMenu, "the row for the narrow menu is out of date");
        shell.NarrowMenu = !shell.NarrowMenu;

        // A group shows its rows only, and a search looks everywhere again.
        int whole = page.Rows.Cast<object>().Count();
        page.Group = page.Groups[2];
        Expect(page.Rows.Cast<SettingVm>().All(r => r.Group == page.Groups[2]) && page.Rows.Cast<object>().Count() is > 0 and var part && part < whole, "a group of settings shows other rows");
        page.Show(Row<ToggleSetting>("history"));
        Expect(page.Group == page.Groups[0] && page.Rows.Cast<SettingVm>().Any(r => r.Id == "history"), "a setting from the search stays hidden behind a group");
        // Ctrl and a number opens a section.
        shell.OpenSectionCommand.Execute("2");
        Expect(shell.Section == shell.Sections[1] && shell.Sections[1].Pages.Contains(shell.Current), "Ctrl+2 does not open the second section");
        shell.OpenAboutCommand.Execute(null);
        if (shell.Current is AboutVm about)
        {
            foreach (var card in about.Does.Concat(about.Who))
            {
                about.OpenCommand.Execute(card);
                Expect(shell.Current == shell.Pages[(int)card.Page!] && shell.Current.Title == card.PageTitle, $"the card {card.Title} does not open {card.PageTitle}");
            }
            string text = about.AsText();
            Expect(about.Who.Concat(about.Next).All(c => text.Contains(c.Title) && text.Contains(c.Text)) && text.Contains(about.Headline), "the explanation to copy is not complete");
        }
        else Expect(false, "the logo does not open About NEXUS");
        shell.OpenPage(PageId.Apps);

        // The details belong to the chosen program, and the button for closing them closes them.
        var programs = (AppsVm)shell.Current;
        Program.Wait(() => programs.Rows.Cast<object>().Any(), 20);
        string key = ((Row<AppTraffic>)programs.Rows.Cast<object>().First()).Data.Key;
        shell.OpenProgram(key);
        Program.Wait(() => programs.Selected?.Data.Key == key && programs.Destinations is not null, 20);
        Expect(programs.Chart?.Count == 2 && programs.RulesOf is not null && programs.Error is null, $"the details of a program are missing ({programs.Error})");
        programs.CloseDetailsCommand.Execute(null);
        Expect(programs.Selected is null, "the details of a program stay open");

        // The tools, against this PC itself: nothing leaves it.
        shell.OpenPage(PageId.NetTools);
        var tools = (NetToolsVm)shell.Current;
        tools.Host = "no name!";
        tools.PingCommand.Execute(null);
        Expect(tools is { Pinging: false, Error: not null }, "a wrong name is not refused");
        tools.Host = "127.0.0.1";
        tools.PingCommand.Execute(null);
        Program.Wait(() => tools.PingResult?.Sent >= 2, 15);
        Expect(tools is { Pinging: true, Error: null, PingResult: { Lost: 0, Average: < 50 } }, $"pinging this PC fails: {tools.PingResult}");
        shell.OpenPage(PageId.Smart);
        Program.Wait(() => !tools.Pinging, 5);
        int sent = tools.PingResult!.Sent;
        Program.Pump(1300);
        Expect(tools.PingResult!.Sent == sent, "pings go on after the page was left");
        shell.OpenPage(PageId.NetTools);
        tools.TraceCommand.Execute(null);
        Program.Wait(() => !tools.Tracing, 30);
        Expect(tools.Hops is [{ Number: 1, Address: "127.0.0.1" }] && tools.Error is null, $"the way to this PC has {tools.Hops?.Count} steps ({tools.Error})");
        var door = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        door.Start();
        int number = ((System.Net.IPEndPoint)door.LocalEndpoint).Port;
        bool? Try(string port) { tools.Port = port; tools.TestPortCommand.Execute(null); Program.Wait(() => !tools.Busy, 15); return tools.PortOpen; }
        Expect(Try(number.ToString()) == true, "an open port is reported as closed");
        door.Stop();
        Expect(Try(number.ToString()) == false && tools.PortResult is not null, "a closed port is reported as open");
        Expect(Try("70000") is null && tools.Error is not null, "a port that does not exist is tested");
        tools.LookUpCommand.Execute(null);
        Program.Wait(() => !tools.Busy, 20);
        Expect(tools.Addresses is [{ Address: "127.0.0.1", Kind: "IPv4" }], "looking up an address fails");
        Expect(tools.Adapters is { Count: > 0 }, "no network of this PC is shown");
        (tools.Error, tools.Host) = (null, "");

        // Whatever cuts the tunnel is explained first, and what changes nothing now is not.
        bool Asks(Task<bool> t) { bool asks = shell.Dialog is not null; shell.Dialog?.No(); Program.Wait(() => t.IsCompleted, 5); return asks; }
        NexusSettings plain = new(), tunnel = new() { Mode = PrivacyMode.Tunnel }, strict = tunnel with { KillSwitch = true };
        Expect(Asks(shell.PreviewKillSwitchAsync(tunnel, true)) && Asks(shell.PreviewKillSwitchAsync(strict, false)) && Asks(shell.PreviewLanAsync(strict, true)) && Asks(shell.PreviewLanAsync(strict, false)), "a change of the kill switch cuts the tunnel without a question");
        Expect(!Asks(shell.PreviewKillSwitchAsync(plain, false)) && !Asks(shell.PreviewLanAsync(tunnel, false)) && !Asks(shell.PreviewLanAsync(plain, true)), "a change without an effect asks a question");

        // The fields in the table of programs are speed rules: typed, switched off, on again, given a priority and removed.
        shell.OpenPage(PageId.Activity);
        var live = (ActivityVm)shell.Current;
        ActivityRow? row = null;
        Program.Wait(() => (row = live.Rows.FirstOrDefault(r => r is { IsProgram: true, CanLimit: true, Rule: null })) is not null, 20);
        if (row is null) Expect(false, "no program to limit was found");
        else
        {
            bool Becomes(Func<TrafficPolicy?, bool> f) { for (int i = 0; i < 100; i++) { Program.Pump(100); if (f(row!.Rule)) return true; } return false; }
            row.DownLimit = "5";
            Expect(Becomes(r => r is { DownBps: 5_000_000, LimitDown: 5_000_000, Filtered: false }) && row.DownOn && row.Signs is [{ State: not SignState.None, Tip: not null }, { State: SignState.None }, ..], $"a typed limit is not saved for {row!.Name}, still listed: {live.Rows.Contains(row)}, error: {live.Error}");
            row.DownOn = false;
            Expect(Becomes(r => r is { DownBps: 5_000_000, DownOff: true }) && row.DownLimit == "5", "a limit that is switched off loses its number");
            row.DownOn = true;
            Expect(Becomes(r => r is { DownOff: false }), "a limit does not come back");
            row.Priority = ActivityRow.Priorities[1];
            Expect(Becomes(r => r is { Priority: TrafficPriority.Critical, DownBps: 5_000_000 }), "a priority is not saved beside the limit");
            row.DownLimit = "abc";
            Program.Pump(1500);
            Expect(live.Error is not null && row.DownLimit == "5", "a wrong number is not told or stays in the field");
            live.Error = null;
            row.UpOn = true;
            Program.Pump(1500);
            Expect(live.Error is not null && !row.UpOn, "a limit without a number seems to be on");
            live.Error = null;
            row.DownLimit = "";
            Expect(Becomes(r => r is { DownBps: null, Priority: TrafficPriority.Critical }), "an emptied limit stays");
            row.Priority = ActivityRow.Priorities[0];
            Expect(Becomes(r => r is null), "a rule that says nothing stays");
            // The first row is the whole PC. It stays first in every order, and its limit is no limit of a program.
            row = live.Rows[0];
            live.Selected = row;
            row.UpLimit = "7";
            Expect(row.IsPc && Becomes(r => r is { Target: TrafficTarget.Device, Path: null, UpBps: 7_000_000 }), $"the limit of the whole PC is not saved, error: {live.Error}");
            live.SortedBy = "Name+";
            var names = live.Rows.Where(r => r.IsProgram).Select(r => r.Title).ToList();
            Expect(live.Rows[0].IsPc && names.SequenceEqual(names.Order(StringComparer.CurrentCultureIgnoreCase)), "a click on the heading of the names does not sort them");
            live.SortedBy = "Received-";
            live.Zone = ActivityZone.Rules;
            Expect(live.Rows.All(r => !r.IsPc && (r.Signs.Any(x => x.State != SignState.None) || !r.IsProgram)), "the filter for rules shows programs without one");
            live.Zone = ActivityZone.All;
            row = live.Rows[0];
            row.UpLimit = "";
            Expect(row.IsPc && Becomes(r => r is null), "the limit of the whole PC stays");
            live.Selected = live.Rows.FirstOrDefault(r => r is { IsProgram: true, Path: not null });
            Expect(live.Facts.Any(f => f.Value == live.Selected?.Path), "the information does not name the file");
        }

        // Another server can be chosen while a tunnel is on.
        shell.OpenPage(PageId.Vpn);
        Program.Pump(500);
        var vpn = (VpnVm)shell.Current;
        var real = vpn.Settings;
        Expect(vpn.Selected is not null && !vpn.CanUseSelected, "a profile can be used without a tunnel mode");
        vpn.Settings = real with { Mode = PrivacyMode.Tunnel, ActiveProfileId = Guid.NewGuid() };
        Expect(vpn.CanUseSelected, "another profile cannot be used while a tunnel is on");
        vpn.Settings = real with { Mode = PrivacyMode.Tunnel, ActiveProfileId = vpn.Selected?.Data.Id };
        Expect(!vpn.CanUseSelected, "the profile in use is offered again");
        vpn.Settings = real;

        // Larger and smaller text: at once, never beyond what fits, kept for the next start, and shown in the settings.
        var (w0, h0, z0) = (window.Width, window.Height, shell.Zoom);
        var scaled = (FrameworkElement)window.FindName("Scaled");
        double Now() { Program.Pump(150); return scaled.LayoutTransform.Value.M11; }
        (window.Width, window.Height) = (1280, 720);
        shell.Zoom = 100;
        shell.LargerCommand.Execute(null);
        Expect(Now() == 1.1 && UiPrefs.Load().Zoom == 110, "larger text does not show or is not kept");
        shell.Zoom = 200;
        Expect(Math.Abs(Now() - 1.5) < 0.01, $"the text grows beyond the window: {Now()}");
        Expect(shell.Pages.OfType<SettingsVm>().Single().All.OfType<ChoiceSetting>().Single(r => r.Id == "zoom").Value.Value is 200, "the settings show another size");
        // Lists that drop down, tips and menus are windows of their own.
        double Shown(FrameworkElement e) => (e.PointToScreen(new(0, 100)) - e.PointToScreen(new(0, 0))).Length / 100 / (PresentationSource.FromVisual(e)?.CompositionTarget.TransformToDevice.M22 ?? 1);
        shell.OpenPage(PageId.Settings);
        Program.Pump(500);
        ComboBox? box = Layout.Visible((FrameworkElement)window.Content).OfType<ComboBox>().FirstOrDefault(b => b.IsVisible && b.Items.Count > 0);
        if (box is null) Expect(false, "no list was found in the settings");
        else
        {
            var tip = new ToolTip { Content = "tip", PlacementTarget = box };
            var menu = new ContextMenu { PlacementTarget = box, ItemsSource = new[] { "menu" } };
            (box.IsDropDownOpen, tip.IsOpen) = (true, true);
            Program.Pump(400);
            double list = box.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement item ? Shown(item) : 0, hint = Shown(tip);
            (box.IsDropDownOpen, tip.IsOpen, menu.IsOpen) = (false, false, true);
            Program.Pump(400);
            double right = Shown(menu);
            menu.IsOpen = false;
            Expect(new[] { list, hint, right }.All(x => Math.Abs(x - 1.5) < 0.03), $"a list, tip or menu does not follow the size of the text: {list:0.00}, {hint:0.00}, {right:0.00}");
        }
        (window.Width, window.Height) = (800, 480);
        Expect(Now() == 1, "large text does not fit into the smallest window");
        shell.NormalSizeCommand.Execute(null);
        shell.SmallerCommand.Execute(null);
        Expect(Now() == 0.9, "smaller text does not show");
        shell.Zoom = 100;
        Expect(Now() == 1 && scaled.LayoutTransform.Value.IsIdentity, "the normal size does not come back");
        (window.Width, window.Height, shell.Zoom) = (w0, h0, z0);
        shell.OpenPage(PageId.Vpn);
        Program.Pump(300);

        // Windows changes from day to night: other colours, and nothing that was typed or asked is lost.
        vpn.ProxyHost = "half typed";
        var ask = shell.PreviewAsync("restore");
        Program.Pump(150);
        foreach (bool l in new[] { !light, light })
        {
            Theme.Apply(System.Windows.Application.Current, l);
            window.Repaint();
            Program.Pump(300);
            Expect(shell.Current == vpn && vpn.ProxyHost == "half typed" && shell.Dialog is not null, "a change of the colours loses what was typed or asked");
            Expect(Layout.Marked(window).ToHashSet().SetEquals([shell.Section, shell.Current]), "a change of the colours loses the marked page");
            Expect(((SolidColorBrush)window.Background).Color == Theme.Of(Theme.Tokens.Single(t => t.Key == "NxPage"), l), "the window keeps the old colours");
            foreach (var p in Layout.Problems(window)) failures.Add("after new colours: " + p);
            foreach (var p in Layout.OldColours(window, l).Distinct()) failures.Add("old colour after a change of the colours: " + p);
        }
        shell.Dialog?.No();
        Program.Wait(() => ask.IsCompleted, 5);
        vpn.ProxyHost = "";
        return failures;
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
        await Do("traffic.save", new TrafficPolicy { Name = "A site of a program", Target = TrafficTarget.Application, Path = exe, DownBps = 2_000_000, Share = LimitShare.Connection, Hosts = ["a-rather-long-name-of-a-website.example.org"], Ports = "80, 443" });
        await Do("quota.save", new QuotaPolicy { Name = "This PC", Target = TrafficTarget.Device, LimitBytes = 200L << 30, Period = QuotaPeriod.Month, ResetDay = 1 });
        await Do("situations.save", new SituationSettings { Modes = [.. Situation.Standard, new Situation { Name = "A mode of my own with a long name", Schedule = new RuleSchedule(62, new(9, 0), new(17, 0)), Networks = ["A wireless network with a long name"] }] });
        await Do("gaming.choice", new GameChoice { Path = exe, Manual = true, Name = "A game with quite a long name" });
    }
}

static class Layout
{
    /// <summary>Texts and controls that WPF cut off, or that lie outside the window. Shortened texts with "…" and a tooltip are fine.</summary>
    public static IEnumerable<string> Problems(Window w)
    {
        foreach (var g in Visible((FrameworkElement)w.Content).OfType<DataGrid>())
        {
            if (g.SelectedItem is { } chosen && g.ItemContainerGenerator.ContainerFromItem(chosen) is DataGridRow row && !SystemParameters.HighContrast && (row.Template.FindName("DGR_Border", row) as Border)?.Background != w.TryFindResource("NxSel")) yield return "the chosen row of a table is not marked";
            var columns = g.Columns.Where(c => c.Visibility == Visibility.Visible).ToList();
            if (columns.Sum(c => c.ActualWidth) < g.ActualWidth - 60 && columns.FirstOrDefault(c => c.Width.IsAbsolute && c.ActualWidth < c.Width.Value - 1) is { } thin) yield return $"column {thin.Header} is {thin.ActualWidth:0} of {thin.Width.Value:0} wide although there is room";
        }
        var root = (FrameworkElement)w.Content;
        foreach (var e in Visible(root).OfType<FrameworkElement>())
        {
            // Choices of one list begin on one line, in the mirrored window too.
            if (e is RadioButton && ItemsControl.ItemsControlFromItemContainer(VisualTreeHelper.GetParent(e)) is { } list && e.TranslatePoint(default, list).X > 12) yield return $"a choice does not begin where its list begins: {Near(e)}";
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

    /// <summary>Texts in a colour that only the other theme has.</summary>
    public static IEnumerable<string> OldColours(Window w, bool light)
    {
        var old = Theme.Tokens.Select(t => Theme.Of(t, !light)).Except(Theme.Tokens.Select(t => Theme.Of(t, light))).ToHashSet();
        // The text of buttons and tables belongs to Windows. In the dark theme it is white, like the text on the main button of the light one.
        if (System.Windows.Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush own) old.Remove(own.Color);
        return Visible((FrameworkElement)w.Content).OfType<TextBlock>().Where(t => t.Text.Length > 0 && t.Foreground is SolidColorBrush b && old.Contains(b.Color)).Select(t => $"{((SolidColorBrush)t.Foreground).Color} {t.Text}");
    }

    /// <summary>The binding or the page part, to find the control in the markup.</summary>
    static string Near(FrameworkElement e) => (BindingOperations.GetBinding(e, e switch { TextBox => TextBox.TextProperty, ComboBox => Selector.SelectedItemProperty, ToggleButton => ToggleButton.IsCheckedProperty, _ => ButtonBase.CommandProperty })?.Path.Path) ?? e.Name;

    static double Natural(TextBlock t)
    {
        var f = new FormattedText(t.Text, System.Globalization.CultureInfo.CurrentUICulture, t.FlowDirection, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1);
        return t.TextWrapping == TextWrapping.NoWrap ? f.Width : 0;
    }
    static bool Inside<T>(DependencyObject e) { for (var p = VisualTreeHelper.GetParent(e); p is not null; p = VisualTreeHelper.GetParent(p)) if (p is T) return true; return false; }
    public static IEnumerable<DependencyObject> Visible(DependencyObject p)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(p); i++)
        {
            var c = VisualTreeHelper.GetChild(p, i);
            if (c is UIElement { IsVisible: false }) continue;
            yield return c;
            foreach (var x in Visible(c)) yield return x;
        }
    }

    /// <summary>Stands in the corner of every picture, so that nobody takes invented figures for measured ones.</summary>
    public static string? Mark { get; set; }
    /// <summary>Pixels for each unit. Two make pictures that stay sharp on a website.</summary>
    public static double Scale { get; set; } = 1;

    public static void Save(Window w, string file)
    {
        // Rendering starts at the element's own origin, which already takes margins and the mirrored layout into account.
        var root = (FrameworkElement)w.Content;
        var frame = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
        // The question window has no free corner, so the mark gets a line below it.
        double height = frame.ActualHeight + (Mark is not null && frame.ActualWidth < 600 ? 24 : 0);
        var b = new RenderTargetBitmap((int)(frame.ActualWidth * Scale), (int)(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, frame.ActualWidth, height));
            var brush = new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, root.ActualWidth, root.ActualHeight), Stretch = Stretch.Fill };
            if (w.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new ScaleTransform(-1, 1, frame.ActualWidth / 2, 0));
            dc.DrawRectangle(brush, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            if (Mark is not null)
            {
                if (w.FlowDirection == FlowDirection.RightToLeft) dc.Pop();
                var t = new FormattedText(Mark, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Brushes.White, Scale);
                var at = w.FlowDirection == FlowDirection.RightToLeft ? new Point(8, height - t.Height - 8) : new Point(frame.ActualWidth - t.Width - 24, height - t.Height - 8);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(200, 60, 60, 70)), null, new Rect(at, new Size(t.Width + 16, t.Height + 4)), 4, 4);
                dc.DrawText(t, new Point(at.X + 8, at.Y + 2));
            }
        }
        b.Render(back);
        var p = new PngBitmapEncoder();
        p.Frames.Add(BitmapFrame.Create(b));
        using var s = File.Create(file);
        p.Save(s);
    }
}
