using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.App.SpeedBar;
using Nexus.Domain;

namespace Nexus.App;

public enum SettingLevel { Basic, Advanced, Expert }

/// <summary>One row of the settings. The row knows its meaning, its standard value and the way back, whatever kind of value it has.</summary>
public abstract partial class SettingVm : ObservableObject
{
    protected SettingVm(string id, string group, SettingLevel level) { (Id, Group, Level) = (id, group, level); var t = Guide.Texts("settings", id); (Name, About, Effect) = (t[0], t[1], t[2]); }
    public string Id { get; }
    public string Group { get; }
    public SettingLevel Level { get; }
    public string LevelName => Loc.Name(Level);
    public string Name { get; }
    public string About { get; }
    /// <summary>What changes for speed, privacy or connections.</summary>
    public string Effect { get; }
    [ObservableProperty] bool _marked;
    /// <summary>Something the user should know about this setting at the moment.</summary>
    [ObservableProperty] string? _note;
    public abstract bool IsStandard { get; }
    /// <summary>Null for rows without a value.</summary>
    public virtual string? StandardText => null;
    public virtual Task ResetAsync() => Task.CompletedTask;
    protected void Refreshed() { OnPropertyChanged(nameof(IsStandard)); OnPropertyChanged(string.Empty); }
}

/// <summary>A row whose value the service or the window keeps.</summary>
public abstract class ValueSetting<T>(string id, string group, SettingLevel level, T standard, Func<T, Task> save) : SettingVm(id, group, level)
{
    readonly T _standard = standard;
    T _value = standard;
    public T Value { get => _value; set { if (value is null || Equals(value, _value)) return; _value = value; Refreshed(); _ = save(value); } } // A list that is filled again offers null for a moment.
    /// <summary>A value that was read, so it is not saved.</summary>
    public void Show(T v) { if (Equals(v, _value)) return; _value = v; Refreshed(); } // Unchanged: a number that is being typed stays.
    public override bool IsStandard => Equals(_value, _standard);
    protected virtual string Text(T v) => v?.ToString() ?? "";
    public override string? StandardText => Text(_standard);
    public override Task ResetAsync() { Value = _standard; return Task.CompletedTask; }
}
public sealed class ToggleSetting(string id, string group, SettingLevel level, bool standard, Func<bool, Task> save) : ValueSetting<bool>(id, group, level, standard, save) { protected override string Text(bool v) => Loc.T(v ? "On" : "Off"); }
public sealed record SettingChoice(object Value, string Name) { public override string ToString() => Name; }
public sealed class ChoiceSetting(string id, string group, SettingLevel level, IReadOnlyList<SettingChoice> choices, object standard, Func<object, Task> save) : ValueSetting<SettingChoice>(id, group, level, choices.First(c => c.Value.Equals(standard)), c => save(c.Value))
{
    public IReadOnlyList<SettingChoice> Choices { get; private set; } = choices;
    public void Offer(IReadOnlyList<SettingChoice> list) { if (Choices.SequenceEqual(list)) return; Choices = list; OnPropertyChanged(nameof(Choices)); }
    public void ShowValue(object v) => Show(Choices.FirstOrDefault(c => c.Value.Equals(v)) ?? new SettingChoice(v, System.Convert.ToString(v, CultureInfo.InvariantCulture)!));
}
public sealed class NumberSetting(string id, string group, SettingLevel level, int standard, string unit, Func<int, Task> save, Action<string> wrong, bool signed = false) : ValueSetting<string>(id, group, level, standard.ToString(CultureInfo.InvariantCulture), async t => { if (int.TryParse(t.Trim(), signed ? NumberStyles.AllowLeadingSign : NumberStyles.None, CultureInfo.InvariantCulture, out var n)) await save(n); else wrong(Loc.T("Enter a whole number.")); })
{
    public string Unit => Loc.T(unit);
    protected override string Text(string v) => Loc.IsArabic ? $"{v} {Unit}" : $"{v} {Unit}";
}
/// <summary>A setting that lives on another page, with its present value, or something to do.</summary>
public sealed partial class LinkSetting(string id, string group, SettingLevel level, string button, Action open) : SettingVm(id, group, level)
{
    [ObservableProperty] string _now = "";
    public string Button => Loc.T(button);
    public override bool IsStandard => true;
    [RelayCommand] void Open() => open();
}

public sealed record KeyHelp(string Keys, string About);

public sealed partial class SettingsVm : PageVm
{
    readonly Dictionary<string, SettingVm> _rows = [];
    public IReadOnlyList<SettingVm> All { get; }
    public ICollectionView Rows { get; }
    public IReadOnlyList<SettingChoice> Levels { get; } = [.. Enum.GetValues<SettingLevel>().Select(l => new SettingChoice(l, Loc.Name(l)))];
    [ObservableProperty] string _search = "";
    [ObservableProperty] SettingChoice _level;
    [ObservableProperty] bool _nothing;
    /// <summary>The first entry stands for all groups.</summary>
    public IReadOnlyList<string> Groups { get; }
    [ObservableProperty] string _group;
    partial void OnGroupChanged(string value) { if (value is null) { Group = Groups[0]; return; } if (Search.Length > 0) Search = ""; else Filter(); }
    public bool AtEnd => Group == Groups[0] || Group == Groups[^1];
    public IReadOnlyList<KeyHelp> Keys { get; } = [new("Ctrl + K", Loc.T("Search in the whole program")), new("F1", Loc.T("Help for the open page")), new("Ctrl + 1 … 8", Loc.T("Open a section of the menu")), new("Ctrl + B", Loc.T("Narrow or wide menu")), new("Ctrl + −  /  Ctrl + +", Loc.T("Smaller or larger text")), new("Ctrl + 0", Loc.T("Normal text size"))];

    public string About => $"NEXUS {ShellVm.Version}" + (Portable.Active ? " · " + Loc.T("portable copy") : "");
    public string DataNote => Portable.Active ? Loc.T("NEXUS has no telemetry and no account. All data stays in the folder Data next to NEXUS.") : Loc.T("NEXUS has no telemetry and no account. All data stays in C:\\ProgramData\\NEXUS on this PC.");

    public SettingsVm(ShellVm s) : base(s, "Settings", "\uE713")
    {
        const SettingLevel basic = SettingLevel.Basic, advanced = SettingLevel.Advanced, expert = SettingLevel.Expert;
        string look = Loc.T("Appearance"), speed = Loc.T("Speed on the taskbar"), general = Loc.T("General"), monitor = Loc.T("Monitoring"), notify = Loc.T("Notifications"), sites = Loc.T("Websites"), data = Loc.T("History and data"), privacy = Loc.T("Privacy and DNS"), vpn = Loc.T("VPN"), traffic = Loc.T("Traffic and games"), security = Loc.T("Security"), help = Loc.T("Help and repair");
        var std = new NexusSettings();
        ToggleSetting Flag(string id, string group, SettingLevel level, Func<NexusSettings, bool> get, Func<NexusSettings, bool, NexusSettings> set, Func<NexusSettings, bool, Task<bool>>? ask = null) =>
            new(id, group, level, get(std), v => Change(x => set(x, v), ask is null ? null : x => ask(x, v)));
        ToggleSetting GamingFlag(string id, Func<GamingSettings, bool> get, Func<GamingSettings, bool, GamingSettings> set) =>
            new(id, traffic, advanced, get(new GamingSettings()), v => Do(async () => await Api.DoAsync("gaming.settings", set((await Api.GetAsync<GamingStatus>("gaming")).Settings, v))));
        LinkSetting Link(string id, string group, SettingLevel level, PageId page) => new(id, group, level, "Open", () => Shell.OpenPage(page));

        ToggleSetting BarFlag(string id, SettingLevel level, Func<SpeedBarPrefs, bool> get, Func<SpeedBarPrefs, bool, SpeedBarPrefs> set) => new(id, speed, level, get(new()), v => Bar(b => set(b, v)));
        ChoiceSetting BarChoice<T>(string id, SettingLevel level, IEnumerable<(T Value, string Name)> all, T standard, Func<SpeedBarPrefs, T, SpeedBarPrefs> set) where T : notnull => new(id, speed, level, [.. all.Select(x => new SettingChoice(x.Value, x.Name))], standard, v => Bar(b => set(b, (T)v)));

        List<SettingVm> rows =
        [
            new ChoiceSetting("language", look, basic, [new(false, "English"), new(true, "العربية")], CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "ar", v => { Shell.SetLook((bool)v, Shell.Prefs.Look); return Task.CompletedTask; }),
            new ChoiceSetting("theme", look, basic, [.. ThemeName.All.Select(t => new SettingChoice(t.Value, t.ToString()))], ThemeChoice.System, v => { Shell.SetLook(Loc.IsArabic, (ThemeChoice)v); return Task.CompletedTask; }),
            new ChoiceSetting("zoom", look, basic, [.. ShellVm.Zooms.Select(z => new SettingChoice(z, z + "%"))], 100, v => { Shell.Zoom = (int)v; return Task.CompletedTask; }),
            new ToggleSetting("menu", look, basic, false, v => { Shell.NarrowMenu = v; return Task.CompletedTask; }),
            BarFlag("bartaskbar", basic, b => b.Taskbar, (b, v) => b with { Taskbar = v }),
            BarFlag("barwindow", basic, b => b.Window, (b, v) => b with { Window = v }),
            BarChoice("barunit", basic, Enum.GetValues<SpeedUnit>().Select(u => (u, SpeedText.Name(u))), SpeedUnit.Mbit, (b, v) => b with { Unit = v }),
            BarChoice("baradapter", basic, SpeedBarControl.Adapters(null, ""), "", (b, v) => b with { Adapter = v }),
            BarChoice("barsize", basic, SpeedBarPrefs.Sizes.Select(x => (x, x.ToString(CultureInfo.InvariantCulture))), 12, (b, v) => b with { Size = v }),
            BarChoice("barcolour", advanced, [(BarColour.Auto, Loc.T("Automatic")), (BarColour.White, Loc.T("White")), (BarColour.Black, Loc.T("Black")), (BarColour.Green, Loc.T("Green")), (BarColour.Blue, Loc.T("Blue")), (BarColour.Orange, Loc.T("Orange"))], BarColour.Auto, (b, v) => b with { Colour = v }),
            BarChoice("barorder", advanced, [(false, Loc.T("Upload")), (true, Loc.T("Download"))], false, (b, v) => b with { DownFirst = v }),
            BarFlag("bargraph", advanced, b => b.Graph, (b, v) => b with { Graph = v }),
            BarChoice("barside", advanced, [(false, Loc.T("Beside the clock")), (true, Loc.T("Beside Start"))], false, (b, v) => b with { BesideStart = v }),
            new NumberSetting("baroffset", speed, expert, 0, "pixels", v => Bar(b => (b with { Offset = v }).Sane()), Wrong, signed: true),
            BarFlag("barlock", advanced, b => b.Locked, (b, v) => b with { Locked = v }),
            BarChoice("baropacity", advanced, SpeedBarPrefs.Opacities.Select(x => (x, x + "%")), 90, (b, v) => b with { Opacity = v }),
            BarFlag("barclick", expert, b => b.ClickThrough, (b, v) => b with { ClickThrough = v }),
            BarFlag("barfull", advanced, b => b.HideInFullScreen, (b, v) => b with { HideInFullScreen = v }),
            new ChoiceSetting("interval", monitor, advanced, [.. new[] { 500, 1000, 2000, 5000 }.Select(i => new SettingChoice(i, Ui.Ms(i)))], std.MonitorIntervalMs, v => Change(x => x with { MonitorIntervalMs = (int)v })),
            Flag("publicip", monitor, basic, x => x.ShowPublicIp, (x, v) => x with { ShowPublicIp = v }),
            Flag("newapps", notify, basic, x => x.NotifyNewApps, (x, v) => x with { NotifyNewApps = v }),
            Flag("notifysites", notify, basic, x => x.NotifySites, (x, v) => x with { NotifySites = v }),
            Flag("notifydevices", notify, basic, x => x.NotifyNewDevices, (x, v) => x with { NotifyNewDevices = v }),
            new NumberSetting("slowsite", sites, advanced, std.SlowSiteMs, "ms", v => Change(x => x with { SlowSiteMs = v }), Wrong),
            Flag("autofix", sites, advanced, x => x.AutoFixSites, (x, v) => x with { AutoFixSites = v }),
            Flag("autorestore", sites, advanced, x => x.AutoRestoreRoutes, (x, v) => x with { AutoRestoreRoutes = v }),
            Link("sites", sites, basic, PageId.Sites),
            Flag("history", data, basic, x => x.KeepConnectionHistory, (x, v) => x with { KeepConnectionHistory = v }),
            Flag("queries", data, basic, x => x.LogDnsQueries, (x, v) => x with { LogDnsQueries = v }),
            new NumberSetting("days", data, basic, std.HistoryDays, "days", v => Change(x => x with { HistoryDays = v }), Wrong),
            Link("quotas", data, basic, PageId.Usage),
            Link("browser", data, advanced, PageId.Requests),
            Link("mode", privacy, basic, PageId.Vpn),
            Link("resolver", privacy, advanced, PageId.Dns),
            Flag("plaindns", privacy, advanced, x => x.AllowPlainDnsFallback, (x, v) => x with { AllowPlainDnsFallback = v }, (_, v) => Preview(v ? "plaindns.on" : "plaindns.off")),
            Link("blocklists", privacy, advanced, PageId.Blocklists),
            Link("profile", vpn, advanced, PageId.Vpn),
            Flag("killswitch", vpn, advanced, x => x.KillSwitch, (x, v) => x with { KillSwitch = v }, Shell.PreviewKillSwitchAsync),
            Flag("killswitchlan", vpn, advanced, x => x.KillSwitchAllowLan, (x, v) => x with { KillSwitchAllowLan = v }, Shell.PreviewLanAsync),
            Link("split", vpn, advanced, PageId.Vpn),
            Link("engine", traffic, advanced, PageId.Traffic),
            Link("line", traffic, advanced, PageId.Traffic),
            GamingFlag("gamedetect", x => x.Detect, (x, v) => x with { Detect = v }),
            GamingFlag("gamereduce", x => x.ReduceBackground, (x, v) => x with { ReduceBackground = v }),
            GamingFlag("gamemeasure", x => x.Measure, (x, v) => x with { Measure = v }),
            Link("automation", traffic, advanced, PageId.Advice),
            Link("policy", security, advanced, PageId.Firewall),
            Link("alerts", security, basic, PageId.Security),
            Flag("updates", help, basic, x => x.CheckUpdates, (x, v) => x with { CheckUpdates = v }),
            Flag("autoupdate", help, basic, x => x.InstallUpdates, (x, v) => x with { InstallUpdates = v, CheckUpdates = v || x.CheckUpdates }),
            new LinkSetting("update", help, basic, "Check now", () => _ = Do(CheckUpdateAsync, null)),
            new LinkSetting("welcome", help, basic, "Show", () => _ = Do(() => Shell.WelcomeAsync(), null)),
            new LinkSetting("report", help, basic, "Save…", Shell.SaveReport),
            new LinkSetting("export", help, basic, "Save…", () => _ = Do(ExportAsync, null)),
            new LinkSetting("import", help, basic, "Open…", () => _ = Do(ImportAsync, null)),
            Link("modes", security, basic, PageId.Modes),
            new LinkSetting("restore", help, basic, "Restore…", () => _ = RestoreNetwork()),
        ];
        // Starting with Windows and asking for rights at every change make no sense for the portable copy, which asks once at its start.
        if (!Portable.Active)
        {
            rows.Insert(4, new ToggleSetting("startup", general, basic, false, v => { Startup.Enabled = v; return Task.CompletedTask; }));
            rows.Insert(rows.FindIndex(r => r.Id == "welcome"), Flag("lock", security, expert, x => x.RequireElevationForChanges, (x, v) => x with { RequireElevationForChanges = v }, async (_, v) => !v || await Preview("lock")));
        }
        All = rows;
        foreach (var r in rows) _rows[r.Id] = r;
        Groups = [Loc.T("All settings"), .. rows.Select(r => r.Group).Distinct()];
        _group = Groups[0];
        _level = Levels.First(l => l.Value.Equals(s.Prefs.Level));
        Rows = new ListCollectionView(rows) { Filter = o => Matches((SettingVm)o) };
        Rows.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SettingVm.Group)));
        ((ChoiceSetting)_rows["language"]).ShowValue(Loc.IsArabic);
        ((ChoiceSetting)_rows["theme"]).ShowValue(s.Prefs.Look);
        ((ToggleSetting)_rows["menu"]).Show(s.Prefs.NarrowMenu);
        ((ChoiceSetting)_rows["zoom"]).ShowValue(s.Zoom);
        FollowMenu();
        ShowBar();
        Shell.BarChanged += ShowBar;
        Shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellVm.BarNote)) _rows["bartaskbar"].Note = Shell.BarNote; };
        if (_rows.TryGetValue("startup", out var start)) ((ToggleSetting)start).Show(Startup.Enabled);
    }

    /// <summary>The narrow menu also changes with Ctrl+B, and the size with Ctrl and plus or minus.</summary>
    void FollowMenu() => Shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellVm.Zoom)) ((ChoiceSetting)_rows["zoom"]).ShowValue(Shell.Zoom); if (e.PropertyName == nameof(ShellVm.NarrowMenu)) ((ToggleSetting)_rows["menu"]).Show(Shell.NarrowMenu); };

    Task Bar(Func<SpeedBarPrefs, SpeedBarPrefs> f) { Shell.SetBar(f(Shell.Prefs.Speed)); return Task.CompletedTask; }
    /// <summary>The menu of the speed changes the same values.</summary>
    void ShowBar()
    {
        var b = Shell.Prefs.Speed;
        void Flag(string id, bool v) => ((ToggleSetting)_rows[id]).Show(v);
        void Choice(string id, object v) => ((ChoiceSetting)_rows[id]).ShowValue(v);
        ((ChoiceSetting)_rows["baradapter"]).Offer([.. SpeedBarControl.Adapters(Shell.Snap, b.Adapter).Select(a => new SettingChoice(a.Value, a.Name))]);
        Flag("bartaskbar", b.Taskbar); Flag("barwindow", b.Window); Flag("bargraph", b.Graph); Flag("barlock", b.Locked); Flag("barclick", b.ClickThrough); Flag("barfull", b.HideInFullScreen);
        Choice("barunit", b.Unit); Choice("baradapter", b.Adapter); Choice("barsize", b.Size); Choice("barcolour", b.Colour); Choice("barorder", b.DownFirst); Choice("barside", b.BesideStart); Choice("baropacity", b.Opacity);
        ((NumberSetting)_rows["baroffset"]).Show(b.Offset.ToString(CultureInfo.InvariantCulture));
        _rows["bartaskbar"].Note = Shell.BarNote;
    }

    /// <summary>A search looks at every level, so that nothing is hidden from somebody who knows its name.</summary>
    bool Matches(SettingVm r)
    {
        if (Search.Trim().Length == 0) return (Group == Groups[0] || r.Group == Group) && (r.Level <= (SettingLevel)Level.Value || r.Marked);
        string text = SearchVm.Plain(string.Join(' ', Guide.Texts("settings", r.Id, true).Concat(Guide.Texts("settings", r.Id, false))) + " " + r.Group);
        return SearchVm.Plain(Search).Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => text.Contains(w, StringComparison.Ordinal));
    }
    void Filter() { Rows.Refresh(); Nothing = Rows.IsEmpty; OnPropertyChanged(nameof(AtEnd)); }
    partial void OnSearchChanged(string value) => Filter();
    partial void OnLevelChanged(SettingChoice value) { Shell.SetLevel((SettingLevel)value.Value); Filter(); }
    /// <summary>Opened from the search of the window: the row is shown and marked, whatever its level is.</summary>
    public event Action<SettingVm>? Shown;
    public void Show(SettingVm row) { foreach (var r in All) r.Marked = r == row; Group = Groups[0]; Search = ""; Filter(); Shown?.Invoke(row); }

    public override Task LoadAsync() { ShowBar(); return ReadAsync(); }
    async Task ReadAsync()
    {
        int changes = _changes;
        var x = await Api.GetAsync<NexusSettings>("settings");
        if (changes != _changes) return; // Changed meanwhile. That change reads again when it is done.
        void Flag(string id, bool v) { if (_rows.TryGetValue(id, out var r)) ((ToggleSetting)r).Show(v); }
        void Now(string id, string v) => ((LinkSetting)_rows[id]).Now = v;
        Flag("publicip", x.ShowPublicIp); Flag("newapps", x.NotifyNewApps); Flag("notifysites", x.NotifySites); Flag("notifydevices", x.NotifyNewDevices); Flag("updates", x.CheckUpdates); Flag("autoupdate", x.InstallUpdates && x.CheckUpdates); Flag("autofix", x.AutoFixSites); Flag("autorestore", x.AutoRestoreRoutes);
        Flag("history", x.KeepConnectionHistory); Flag("queries", x.LogDnsQueries); Flag("plaindns", x.AllowPlainDnsFallback); Flag("killswitch", x.KillSwitch); Flag("killswitchlan", x.KillSwitchAllowLan); Flag("lock", x.RequireElevationForChanges);
        ((ChoiceSetting)_rows["interval"]).ShowValue(x.MonitorIntervalMs);
        ((NumberSetting)_rows["slowsite"]).Show(x.SlowSiteMs.ToString(CultureInfo.InvariantCulture));
        ((NumberSetting)_rows["days"]).Show(x.HistoryDays.ToString(CultureInfo.InvariantCulture));
        Now("mode", Loc.Name(x.Mode));
        Now("resolver", Shell.Snap?.Dns.CurrentResolver ?? "");
        Now("policy", Loc.Name(x.FirewallPolicy));
        Now("modes", Shell.SituationText);
        Now("update", typeof(SettingsVm).Assembly.GetName().Version!.ToString(3));
        Now("engine", Loc.T(x.TrafficControl ? "On" : "Off"));
        Now("line", x.LinkDownBps is { } d ? $"{Ui.Mbit(d)} ↓" : Loc.T("Not set"));
        var profiles = await Api.GetAsync<List<TunnelProfile>>("profiles");
        Now("profile", profiles.FirstOrDefault(p => p.Id == x.ActiveProfileId)?.Name ?? Loc.T("None"));
        Now("split", (await Api.GetAsync<List<RoutingRule>>("routing")).Count.ToString(CultureInfo.InvariantCulture));
        Now("quotas", (await Api.GetAsync<List<QuotaStatus>>("quotas")).Count.ToString(CultureInfo.InvariantCulture));
        var g = (await Api.GetAsync<GamingStatus>("gaming")).Settings;
        if (changes != _changes) return;
        Flag("gamedetect", g.Detect); Flag("gamereduce", g.ReduceBackground); Flag("gamemeasure", g.Measure);
        Now("automation", Loc.Name((await Api.GetAsync<IntelligenceStatus>("intelligence")).Settings.Level));
        Now("browser", Loc.T(Shell.Prefs.Browser ? "On" : "Off"));
    }

    void Wrong(string text) => Error = text;
    /// <summary>Reads first, because other pages may have changed settings since. <paramref name="ask"/>: shows the effects and returns the answer.</summary>
    Task Change(Func<NexusSettings, NexusSettings> f, Func<NexusSettings, Task<bool>>? ask = null) => Do(async () =>
    {
        var now = await Api.GetAsync<NexusSettings>("settings");
        if (ask is not null) { if (!await ask(now)) throw new OperationCanceledException(); now = await Api.GetAsync<NexusSettings>("settings"); }
        await Api.DoAsync("settings.save", f(now), 90);
    });

    readonly SemaphoreSlim _turn = new(1);
    int _changes, _open;
    string? _failed, _done;
    /// <summary>
    /// One change after the other. A change that comes while another is being saved waits, and is not lost. After the last one
    /// everything is read again, so a refused value does not stay on the screen, and a failure is told even if a later change worked.
    /// </summary>
    async Task Do(Func<Task> work, string? done = "Saved.")
    {
        _changes++;
        _open++;
        (Busy, Error, Info) = (true, null, null);
        await _turn.WaitAsync();
        try { _done = done; await work(); }
        catch (NexusException e) { _failed ??= e.Message; }
        catch (OperationCanceledException) { } // The user said no.
        finally { _turn.Release(); _open--; }
        if (_open > 0) return;
        try { await ReadAsync(); } catch (NexusException e) { _failed ??= e.Message; }
        if (_open > 0) return;
        (Busy, Error, Info) = (false, _failed, _failed is null && _done is not null ? Loc.T(_done) : null);
        (_failed, _done) = (null, null);
    }

    async Task CheckUpdateAsync()
    {
        // A new one appears at the top of the window, with its buttons.
        if ((await Api.GetAsync<UpdateStatus>("update.check", null, 40)).New is null) _done = "You have the newest version."; else Shell.ShowUpdate();
    }

    async Task ExportAsync()
    {
        var text = await Api.GetAsync<string>("settings.export");
        var d = new Microsoft.Win32.SaveFileDialog { FileName = $"nexus-settings-{DateTime.Now:yyyyMMdd}.json", Filter = "NEXUS|*.json" };
        if (d.ShowDialog() != true) return;
        try { await System.IO.File.WriteAllTextAsync(d.FileName, text); _done = "Saved. The file holds no keys and no passwords, but it names your programs."; }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { throw new NexusException(e.Message); }
    }

    async Task ImportAsync()
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = "NEXUS|*.json" };
        if (d.ShowDialog() != true) return;
        string text;
        try { text = new System.IO.FileInfo(d.FileName).Length < 900_000 ? await System.IO.File.ReadAllTextAsync(d.FileName) : throw new NexusException(Loc.T("This is not a settings file of NEXUS.")); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { throw new NexusException(e.Message); }
        var look = await Api.GetAsync<ImportReport>("settings.import", new ImportRequest(text, false));
        if (!await Preview("import", false, [Loc.T("From version {0}, saved on {1}").Replace("{0}", look.Version).Replace("{1}", look.At.LocalDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), .. look.Parts.Select(p => $"{Loc.T(p.Name)}: {p.Count}")])) return;
        var r = await Api.GetAsync<ImportReport>("settings.import", new ImportRequest(text, true), 180);
        if (r.Failed.Count > 0) throw new NexusException(Loc.T("Not everything could be used:") + " " + string.Join(" · ", r.Failed.Take(5)));
        _done = "The settings of the file are in force.";
    }

    [RelayCommand] Task Reset(SettingVm r) => r.ResetAsync();
    [RelayCommand] void ClearSearch() => Search = "";
    [RelayCommand] Task RestoreNetwork() => Do(async () => { if (!await Preview("restore", Shell.EngineRuns)) throw new OperationCanceledException(); await Api.DoAsync("network.restore"); }, "Done.");
}
