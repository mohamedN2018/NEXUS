using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>How long the internet stays off. Null: until somebody ends it.</summary>
public sealed partial class LockVm : DialogVm
{
    public override string Title => Guide.Impact("netlock").Title;
    public IReadOnlyList<GuideItem> Items { get; } = Guide.Impact("netlock").Items;
    public double? Minutes { get; private set; }
    [RelayCommand] void Pick(string minutes) { Minutes = double.Parse(minutes, CultureInfo.InvariantCulture) is > 0 and var m ? m : null; Yes(); }
}

/// <summary>The four switches that everybody understands. Home and the icon beside the clock use the same ones.</summary>
public sealed partial class ShellVm
{
    public bool AskOn => Snap?.Policy is FirewallPolicy.Ask or FirewallPolicy.AllowlistOnly;
    /// <summary>The lists alone do nothing: Windows must also ask NEXUS for names.</summary>
    public bool TrackersOn => Snap is { Privacy: PrivacyLevel.Balanced or PrivacyLevel.Strict or PrivacyLevel.Aggressive or PrivacyLevel.Own, Dns.SystemUsesProxy: true };
    public bool DangerousOn => Snap?.DangerousBlocked == true || _dangerousWanted;
    bool _dangerousWanted;
    public bool LockOn => Snap?.Lock is not null;
    public string LockText => Snap?.Lock switch { null => Loc.T("No program reaches the internet, for as long as you choose."), { Until: { } u } => Loc.T("The internet is off until {0}.").Replace("{0}", u.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)), _ => Loc.T("The internet is off until you turn it on again.") };
    public int QuestionCount => Snap?.Questions.Count ?? 0;
    public SituationNow? Situation => Snap?.Situation;
    public string SituationText => Situation is not { } s ? Loc.T("No mode") : Loc.T(s.Name);
    public string SituationNote => Situation is not { } s ? "" : s.Error is { } e ? Loc.T(e) : Loc.Name(s.Reason);

    public string? UpdateText => Snap is not { } s ? null : s.Update switch
    {
        { Stage: UpdateStage.Downloading } u => Loc.T("NEXUS {0} is being downloaded: {1}%").Replace("{0}", u.Version).Replace("{1}", u.Percent.ToString(CultureInfo.InvariantCulture)),
        { Stage: UpdateStage.Checking } => Loc.T("The new version is being checked…"),
        { Stage: UpdateStage.Installing } => Loc.T("NEXUS closes now and opens again with the new version."),
        { Error: { } e } => Loc.T(e),
        _ => s.NewVersion is { } v ? Loc.T("NEXUS {0} is available.").Replace("{0}", v) : null,
    };
    public bool Updating => Snap?.Update is { Stage: not UpdateStage.Failed };
    public int UpdatePercent => Snap?.Update?.Percent ?? 0;
    public bool CanUpdate => Snap?.NewVersion is not null && !Updating;
    /// <summary>A portable copy has nobody who could replace its files while it runs.</summary>
    public bool CanInstall => CanUpdate && !Portable.Active;
    string? _later;
    public bool UpdateShown => UpdateText is not null && (Updating || _later != Snap?.NewVersion);
    [RelayCommand] void UpdateLater() { _later = Snap?.NewVersion; SwitchesChanged(); }
    /// <summary>Whoever asks for updates wants to see the answer.</summary>
    public void ShowUpdate() { _later = null; SwitchesChanged(); }
    [RelayCommand] Task InstallUpdate() => Switch(async () => { if (await PreviewAsync("update", EngineRuns, Loc.T("Installed now: {0}. New: {1}.").Replace("{0}", Version).Replace("{1}", Snap?.NewVersion ?? ""))) await Client.DoAsync("update.install"); });
    /// <summary>A fixed address: nothing that came from the internet decides what is opened.</summary>
    [RelayCommand] void OpenDownloads() { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/mohamedN2018/NEXUS/releases/latest") { UseShellExecute = true }); }

    /// <summary>Shows the small window with the questions again.</summary>
    public event Action? QuestionsWanted;
    [RelayCommand] void ShowQuestions() => QuestionsWanted?.Invoke();

    async Task Switch(Func<Task> work)
    {
        try { await work(); }
        catch (NexusException e) { Current.Error = e.Message; }
        SwitchesChanged(); // After a "no" the switch goes back.
    }
    void SwitchesChanged() { foreach (var p in new[] { nameof(AskOn), nameof(TrackersOn), nameof(DangerousOn), nameof(LockOn), nameof(LockText), nameof(QuestionCount), nameof(Situation), nameof(SituationText), nameof(SituationNote), nameof(UpdateText), nameof(Updating), nameof(UpdatePercent), nameof(CanUpdate), nameof(CanInstall), nameof(UpdateShown) }) OnPropertyChanged(p); }

    [RelayCommand] Task ToggleAsk() => Switch(async () =>
    {
        if (!AskOn && !await PreviewAsync("ask")) return;
        await Client.DoAsync("firewall.policy", new PolicyRequest(AskOn ? FirewallPolicy.AllowByDefault : FirewallPolicy.Ask), 60);
    });

    [RelayCommand] Task ToggleTrackers() => Switch(async () =>
    {
        if (Snap is not { } s) return;
        if (TrackersOn)
        {
            await Client.DoAsync("security.level", new LevelRequest(PrivacyLevel.Off));
            if (Prefs.TrackersSetDns && s.Mode == PrivacyMode.PrivateDns) await Client.DoAsync("mode.set", new SetModeRequest(PrivacyMode.Standard), 60);
            Keep(Prefs with { TrackersSetDns = false });
            return;
        }
        if (!await PreviewAsync("trackers")) return;
        if (s.Privacy is PrivacyLevel.Off or PrivacyLevel.Basic) await Client.DoAsync("security.level", new LevelRequest(PrivacyLevel.Balanced), 60);
        if (s.Mode != PrivacyMode.Standard) return;
        await Client.DoAsync("mode.set", new SetModeRequest(PrivacyMode.PrivateDns), 60);
        Keep(Prefs with { TrackersSetDns = true });
    });

    [RelayCommand] Task ToggleDangerous() => Switch(async () =>
    {
        bool on = !DangerousOn;
        if (on && !await PreviewAsync("dangerous")) return;
        var now = await Client.GetAsync<AddressStatus>("addresses");
        await Client.DoAsync("addresses.save", now.Settings with { Dangerous = on }, 60);
        _dangerousWanted = on; // The list is being downloaded now. The switch says what was chosen.
    });

    [RelayCommand] Task ToggleLock() => Switch(async () =>
    {
        if (LockOn) { await Client.DoAsync("lock.set", new LockRequest(false)); return; }
        var ask = new LockVm();
        if (await AskAsync(ask)) await Client.DoAsync("lock.set", new LockRequest(true, ask.Minutes));
    });
    public Task LockAsync(double? minutes) => Switch(() => Client.DoAsync("lock.set", new LockRequest(true, minutes)));
    public Task UseSituationAsync(Guid? id) => Switch(() => Client.DoAsync("situations.set", new SituationRequest(id), 60));

    /// <summary>The choice is known before its list has arrived.</summary>
    async Task ReadSwitchesAsync()
    {
        try { _dangerousWanted = (await Client.GetAsync<AddressStatus>("addresses")).Settings.Dangerous; SwitchesChanged(); }
        catch (NexusException) { } // The next connection reads again.
    }
}

/// <summary>A program with its speed now. <paramref name="Most"/> is the speed of the fastest one, for the length of the bars.</summary>
public sealed record BusyProgram(AppTraffic Data, double Most) { public string Rate => Ui.Rate((Data.DownloadBps ?? 0) + (Data.UploadBps ?? 0)); }

public enum HomeState { Loading, Locked, Questions, Offline, Unprotected, Problems, Fine }

/// <summary>Home: one sentence that says how things are, one button for the next step, and the four switches.</summary>
public sealed partial class DashboardVm : PageVm
{
    public DashboardVm(ShellVm s) : base(s, "Dashboard", "\uE80F") => s.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(ShellVm.Snap) or nameof(ShellVm.Connected)) Judge(); };

    [ObservableProperty] IReadOnlyList<BusyProgram> _topApps = [];
    [ObservableProperty] IReadOnlyList<LanDevice>? _devices;
    [ObservableProperty] int? _devicesOnline, _devicesNew;
    [ObservableProperty] string? _devicesNote;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] IReadOnlyList<Notification>? _events;
    /// <summary>True: none. False: some. Null: not checked yet.</summary>
    [ObservableProperty] bool? _problems;
    [ObservableProperty] string _securityTitle = "", _securityNote = "";
    [ObservableProperty] HomeState _state;
    [ObservableProperty] string _headline = Loc.T("Loading…"), _sentence = "", _next = "";
    public bool? Good => State switch { HomeState.Fine => true, HomeState.Loading => null, _ => false };

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        var p = await Api.GetAsync<List<ThroughputSample>>("samples");
        Chart = [new(Loc.T("Download"), "NxDown", p.Select(x => new ChartPoint(x.At.LocalDateTime, x.DownloadBps)).ToList()), new(Loc.T("Upload"), "NxUp", p.Select(x => new ChartPoint(x.At.LocalDateTime, x.UploadBps)).ToList())];
        var apps = (await Api.GetAsync<List<AppTraffic>>("apps")).Where(a => a.ActiveConnections > 0).OrderByDescending(Speed).ThenByDescending(a => a.BytesReceived + a.BytesSent).Take(5).ToList();
        TopApps = [.. apps.Select(a => new BusyProgram(a, Math.Max(1, apps.Max(Speed))))];
        ShowDevices(await Api.GetAsync<List<LanDevice>>("lan.devices"));
        Events = await Api.GetAsync<List<Notification>>("history.notifications", new LimitRequest(6));
        ShowSecurity(await Api.GetAsync<SecurityStatus>("security"));
    }

    static double Speed(AppTraffic a) => (a.DownloadBps ?? 0) + (a.UploadBps ?? 0);

    /// <summary>What the last scan found. Home scans nothing by itself, and without a scan it says so instead of showing zero.</summary>
    void ShowDevices(List<LanDevice> all)
    {
        var online = all.Where(d => d.IsOnline).ToList();
        bool known = all.Count > 0;
        // On the first day every device is new, which tells nothing.
        bool compare = known && all.Min(d => d.FirstSeen) < DateTimeOffset.Now.AddDays(-1);
        DevicesOnline = known ? online.Count : null;
        DevicesNew = compare ? all.Count(d => d.FirstSeen > DateTimeOffset.Now.AddDays(-7)) : null;
        DevicesNote = known ? null : Loc.T("Nothing is known yet. Scan the network to see its devices.");
        Devices = [.. online.OrderByDescending(d => d.IsGateway).ThenByDescending(d => d.IsThisPc).ThenByDescending(d => d.FirstSeen).Take(4)];
    }

    void ShowSecurity(SecurityStatus x)
    {
        int bad = x.Checks.Count(c => c.Level == CheckLevel.Warning) + x.Alerts.Count(a => a is { Known: false, Level: CheckLevel.Warning }), tips = x.Checks.Count(c => c.Level == CheckLevel.Advice);
        Problems = x.ScannedAt is null ? null : bad == 0;
        SecurityTitle = x.ScannedAt is null ? Loc.T("Security: checking…") : bad == 0 ? Loc.T("No security problems found") : Loc.T("Security problems: {0}").Replace("{0}", bad.ToString(CultureInfo.InvariantCulture));
        SecurityNote = x.ScannedAt is null ? "" : x.Checks.FirstOrDefault(c => c.Level == CheckLevel.Warning) is { } first ? Loc.T(first.Title) : x.Alerts.FirstOrDefault(a => a is { Known: false, Level: CheckLevel.Warning }) is { } alert ? Loc.Name(alert.Kind) : tips > 0 ? Loc.T("Tips to improve: {0}").Replace("{0}", tips.ToString(CultureInfo.InvariantCulture)) : Loc.T("NEXUS checks this PC by itself.");
        Judge();
    }

    /// <summary>The most urgent thing decides. Everything else is below.</summary>
    void Judge()
    {
        var s = Shell.Snap;
        State = s is null || Problems is null ? HomeState.Loading : s.Lock is not null ? HomeState.Locked : s.Questions.Count > 0 ? HomeState.Questions : s.InternetUp == false ? HomeState.Offline : Shell.ProtectionOk == false ? HomeState.Unprotected : Problems == false ? HomeState.Problems : HomeState.Fine;
        (Headline, Sentence, Next) = State switch
        {
            HomeState.Loading => (Loc.T(Shell.Connected ? "Checking this PC…" : "Not connected to the service"), "", ""),
            HomeState.Locked => (Loc.T("The internet is locked"), Shell.LockText, Loc.T("Turn the internet on")),
            HomeState.Questions => (s!.Questions.Count == 1 ? Loc.T("A program waits for your answer") : Loc.T("{0} programs wait for your answer").Replace("{0}", s.Questions.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("They cannot go online until you decide."), Loc.T("Show the question")),
            HomeState.Offline => (Loc.T("No internet"), Loc.T("Windows reports no connection to the internet."), Loc.T("Find the problem")),
            HomeState.Unprotected => (Loc.T("Your protection does not work"), Shell.ProtectionNote, Loc.T("Look at it")),
            HomeState.Problems => (SecurityTitle, SecurityNote, Loc.T("Look at it")),
            _ => (Loc.T("Everything is fine"), Loc.T("The internet works, and NEXUS found no problem on this PC."), Loc.T("Check again")),
        };
        OnPropertyChanged(nameof(Good));
    }

    [RelayCommand] Task Go()
    {
        switch (State)
        {
            case HomeState.Locked: return Shell.ToggleLockCommand.ExecuteAsync(null);
            case HomeState.Questions: Shell.ShowQuestionsCommand.Execute(null); break;
            case HomeState.Offline: Shell.OpenPage(PageId.Smart); break;
            case HomeState.Unprotected: Shell.OpenPage(PageId.Vpn); break;
            case HomeState.Problems: Shell.OpenPage(PageId.Security); break;
            case HomeState.Fine: return Run(async () => ShowSecurity(await Api.GetAsync<SecurityStatus>("security.scan", null, 60)), "Checked just now.");
        }
        return Task.CompletedTask;
    }
    [RelayCommand] void OpenPage(string page) => Shell.OpenPage(Enum.Parse<PageId>(page));
    [RelayCommand] void OpenProgram(string key) => Shell.OpenProgram(key);
    [RelayCommand] Task RefreshIp() => Run(async () => { if (await Api.GetAsync<string?>("publicip.refresh") is null) throw new NexusException(Loc.T("The public address could not be read.")); });
}
