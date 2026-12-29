using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

/// <summary>One of several ways, with its explanation. Exactly one of them is on.</summary>
public sealed partial class Way(object value, string name, string about) : ObservableObject
{
    public object Value => value;
    public string Name => name;
    public string About => about;
    [ObservableProperty] bool _on;
}

/// <summary>A program for a list to choose from. Null path: all programs.</summary>
public sealed record ProgramChoice(string? Path, string Name) { public override string ToString() => Name; public static ProgramChoice All => new(null, Loc.T("All programs")); }

public sealed partial class CountryChoice(string code) : ObservableObject
{
    public string Code => code;
    public string Name { get; } = GeoIp.Name(code, Loc.IsArabic);
    [ObservableProperty] bool _on;
}

public sealed record CountryRow(CountryRule Rule)
{
    public string Program => Rule.ApplicationPath is { } p ? Path.GetFileNameWithoutExtension(p) : Loc.T("All programs");
    public string Countries => string.Join(Loc.IsArabic ? "، " : ", ", Rule.Countries.Select(c => GeoIp.Name(c, Loc.IsArabic)));
}

/// <summary>Countries and dangerous networks that programs must not reach. Works on addresses, without Private DNS.</summary>
public sealed partial class AddressVm : PageVm
{
    public IReadOnlyList<CountryChoice> Countries { get; } = [.. GeoIp.Codes.Where(c => c.Length == 2).Select(c => new CountryChoice(c)).OrderBy(c => c.Name, StringComparer.CurrentCulture)];
    public ICollectionView CountryView { get; }
    [ObservableProperty] AddressStatus? _status;
    [ObservableProperty] IReadOnlyList<CountryRow>? _rules;
    [ObservableProperty] string _search = "", _allowed = "";
    [ObservableProperty] IReadOnlyList<ProgramChoice> _programs = [ProgramChoice.All];
    [ObservableProperty] ProgramChoice _program = ProgramChoice.All;

    public AddressVm(ShellVm s) : base(s, "Countries and addresses", "\uE774") => CountryView = new ListCollectionView(Countries.ToList()) { Filter = o => Search.Length == 0 || SearchVm.Plain(((CountryChoice)o).Name).Contains(SearchVm.Plain(Search), StringComparison.Ordinal) || ((CountryChoice)o).Code.Equals(Search.Trim(), StringComparison.OrdinalIgnoreCase) };
    partial void OnSearchChanged(string value) => CountryView.Refresh();
    public string Chosen => Countries.Where(c => c.On).Select(c => c.Name).ToList() is { Count: > 0 } l ? string.Join(Loc.IsArabic ? "، " : ", ", l) : Loc.T("No country chosen yet.");
    [RelayCommand] void Pick() => OnPropertyChanged(nameof(Chosen));

    public override async Task LoadAsync()
    {
        var apps = (await Api.GetAsync<List<AppTraffic>>("apps")).Where(a => a.ExecutablePath is not null).DistinctBy(a => a.ExecutablePath, StringComparer.OrdinalIgnoreCase).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
        var now = Program;
        Programs = [ProgramChoice.All, .. apps.Select(a => new ProgramChoice(a.ExecutablePath, a.Name))];
        Program = Programs.FirstOrDefault(p => p.Path == now.Path) ?? Programs[0];
        await TickAsync();
    }
    public override async Task TickAsync() => Show(await Api.GetAsync<AddressStatus>("addresses"));
    void Show(AddressStatus s) { var old = Status; Status = s; if (Rules is null || old is null || !old.Settings.Rules.SequenceEqual(s.Settings.Rules)) Rules = [.. s.Settings.Rules.Select(r => new CountryRow(r))]; }
    /// <summary>Reads first, because the switch on Home changes the same settings.</summary>
    async Task Save(Func<AddressSettings, AddressSettings> f)
    {
        try { await Api.DoAsync("addresses.save", f((await Api.GetAsync<AddressStatus>("addresses")).Settings), 90); }
        finally { Status = null; await TickAsync(); }
    }

    [RelayCommand] Task ToggleDangerous() => Run(async () =>
    {
        if (Status is null) return;
        bool on = !Status.Settings.Dangerous;
        if (on && !await Preview("dangerous")) { await TickAsync(); return; }
        await Save(s => s with { Dangerous = on });
    });
    [RelayCommand] Task PickProgram() => Run(() =>
    {
        if (PickExe() is not { } p) return Task.CompletedTask;
        if (Programs.All(x => !p.Equals(x.Path, StringComparison.OrdinalIgnoreCase))) Programs = [.. Programs, new ProgramChoice(p, Path.GetFileNameWithoutExtension(p))];
        Program = Programs.First(x => p.Equals(x.Path, StringComparison.OrdinalIgnoreCase));
        return Task.CompletedTask;
    });
    [RelayCommand] Task Add() => Run(async () =>
    {
        var codes = Countries.Where(c => c.On).Select(c => c.Code).ToList();
        if (codes.Count == 0) throw new NexusException(Loc.T("Choose at least one country."));
        // What would be cut now, measured on the connections that are open.
        var open = (await Api.GetAsync<List<ConnectionInfo>>("connections")).Where(c => (Program.Path is null || Program.Path.Equals(c.ExecutablePath, StringComparison.OrdinalIgnoreCase)) && GeoIp.Default.Find(c.RemoteAddress) is { Country: { } x } && codes.Contains(x)).Select(c => c.ProcessName).ToList();
        var facts = new List<string> { $"{Program.Name}: {Chosen}" };
        if (open.Count > 0) facts.Add(Loc.T("{0} connections go there now. Programs: {1}").Replace("{0}", open.Count.ToString(CultureInfo.InvariantCulture)).Replace("{1}", string.Join(", ", open.Distinct().Take(5))));
        if (!await Preview("country", false, [.. facts])) return;
        await Save(s => s with { Rules = [.. s.Rules, new CountryRule(Guid.NewGuid(), Program.Path, codes)] });
        foreach (var c in Countries) c.On = false;
        OnPropertyChanged(nameof(Chosen));
    }, "Saved.");
    [RelayCommand] Task ToggleRule(CountryRow r) => Run(() => Save(s => s with { Rules = [.. s.Rules.Select(x => x.Id == r.Rule.Id ? x with { Enabled = !x.Enabled } : x)] }));
    [RelayCommand] Task Remove(CountryRow r) => Run(() => Save(s => s with { Rules = [.. s.Rules.Where(x => x.Id != r.Rule.Id)] }));
    [RelayCommand] Task Allow() => Run(async () =>
    {
        if (!Cidr.TryParse(Allowed, out var c)) throw new NexusException(Loc.T("IP address or range is not valid."));
        await Save(s => s with { Allowed = [.. s.Allowed.Where(a => a != c.ToString()), c.ToString()] });
        Allowed = "";
    }, "Saved.");
    [RelayCommand] Task Forbid(string a) => Run(() => Save(s => s with { Allowed = [.. s.Allowed.Where(x => x != a)] }));
}

/// <summary>One site or company that a program talked to.</summary>
public sealed record TalkRow(string Program, string? Path, string Target, string? CountryCode, string Country, string Owner, string Kind, bool Tracker, long Connections, long Sent, long Received, DateTimeOffset Last, IReadOnlyList<string> Addresses);

/// <summary>Who talks to whom: every destination of a program within a day or a week, from the history on this PC.</summary>
public sealed partial class TalksVm(ShellVm s) : PageVm(s, "Who talks to whom", "\uE716")
{
    public IReadOnlyList<SettingChoice> Periods { get; } = [new(24, Loc.T("Last 24 hours")), new(168, Loc.T("Last 7 days")), new(1, Loc.T("Last hour"))];
    [ObservableProperty] SettingChoice? _period;
    [ObservableProperty] IReadOnlyList<ProgramChoice> _programs = [ProgramChoice.All];
    [ObservableProperty] ProgramChoice? _program;
    [ObservableProperty] IReadOnlyList<TalkRow>? _rows;
    [ObservableProperty] TalkRow? _selected;
    [ObservableProperty] bool _trackersOnly;
    [ObservableProperty] int _companies, _countries, _trackers;
    [ObservableProperty] long _sent, _received;
    IReadOnlyList<TalkRow> _all = [];

    public override async Task LoadAsync()
    {
        Period ??= Periods[0];
        Program ??= Programs[0];
        await ReadAsync();
    }
    partial void OnPeriodChanged(SettingChoice? value) { if (_ready) _ = Run(ReadAsync); }
    partial void OnProgramChanged(ProgramChoice? value) { if (_ready && value is not null) _ = Run(ReadAsync); }
    partial void OnTrackersOnlyChanged(bool value) => Filter();
    bool _ready;

    async Task ReadAsync()
    {
        _ready = false;
        try
        {
            var talks = await Api.GetAsync<List<Talk>>("talks", new TalkRequest(Program?.Path, (int)(Period ?? Periods[0]).Value), 60);
            var now = Program;
            if (now?.Path is null) Programs = [ProgramChoice.All, .. talks.Where(t => t.Path is not null).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Select(t => new ProgramChoice(t.Path, t.Application)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
            Program = Programs.FirstOrDefault(p => p.Path == now?.Path) ?? Programs[0];
            // Thousands of addresses take a moment to look up, and the window goes on meanwhile.
            _all = await Task.Run(() => Group(talks));
            Filter();
        }
        finally { _ready = true; }
    }

    /// <summary>A site, or the owner of an address without a name, is one line, however many servers it uses.</summary>
    public static IReadOnlyList<TalkRow> Group(IEnumerable<Talk> talks) =>
    [
        .. talks.Select(t => (t, geo: GeoIp.Default.Find(t.Address))).GroupBy(x => (x.t.Path?.ToLowerInvariant() ?? x.t.Application, Target: x.t.Domain is { } d ? Sites.Of(d) : x.geo?.Owner ?? x.t.Address)).Select(g =>
        {
            var main = g.MaxBy(x => x.t.Sent + x.t.Received);
            // A site can have ordinary and measuring names. One measuring name is enough to say so.
            var kinds = g.Select(x => x.t.Domain is { } d ? Sites.Category(d) : SiteCategory.Unclassified).ToList();
            bool tracker = kinds.Any(k => k is SiteCategory.Advertising or SiteCategory.Analytics);
            var kind = tracker ? kinds.First(k => k is SiteCategory.Advertising or SiteCategory.Analytics) : kinds.FirstOrDefault(k => k != SiteCategory.Unclassified);
            return new TalkRow(main.t.Application, main.t.Path, g.Key.Target, main.geo?.Country, main.geo switch { { Local: true } => Loc.T("Local network"), { Country: { } c } => GeoIp.Name(c, Loc.IsArabic), _ => "—" }, main.geo?.Owner ?? "—",
                kind == SiteCategory.Unclassified ? "—" : Loc.Name(kind), tracker, g.Sum(x => x.t.Connections), g.Sum(x => x.t.Sent), g.Sum(x => x.t.Received), g.Max(x => x.t.Last), [.. g.Where(x => x.geo?.Local != true).Select(x => x.t.Address).Distinct()]);
        }).OrderByDescending(r => r.Sent + r.Received),
    ];

    void Filter()
    {
        Rows = [.. _all.Where(r => !TrackersOnly || r.Tracker).Take(2000)];
        Companies = _all.Where(r => r.Owner != "—").Select(r => r.Owner).Distinct().Count();
        Countries = _all.Where(r => r.CountryCode is not null).Select(r => r.CountryCode).Distinct().Count();
        Trackers = _all.Where(r => r.Tracker).Select(r => r.Target).Distinct().Count();
        (Sent, Received) = (_all.Sum(r => r.Sent), _all.Sum(r => r.Received));
    }

    [RelayCommand] Task Refresh() => Run(ReadAsync);
    TalkRow Picked => Selected ?? throw new NexusException(Loc.T("Select a line first."));
    string PathOf(TalkRow r) => r.Path ?? throw new NexusException(Loc.T("The file of this program is not known."));
    const int MostAddresses = 20;
    [RelayCommand] Task BlockTarget() => Run(async () =>
    {
        var r = Picked;
        string path = PathOf(r);
        if (r.Addresses.Count == 0) throw new NexusException(Loc.T("This is in your own network. Use a rule on the page Firewall for it."));
        if (r.Addresses.Count > MostAddresses) throw new NexusException(Loc.T("This destination uses too many addresses. Block its country or the program instead."));
        if (!await Preview("talk.block", false, $"{r.Program} → {r.Target}")) return;
        foreach (var a in r.Addresses) await Api.DoAsync("rule.save", new FirewallRule { Name = $"{r.Program} → {r.Target}", ApplicationPath = path, RemoteCidr = a });
    }, "Saved.");
    [RelayCommand] Task BlockCountry() => Run(async () =>
    {
        var r = Picked;
        string path = PathOf(r);
        if (r.CountryCode is not { } code) throw new NexusException(Loc.T("The country of this destination is not known."));
        if (!await Preview("country", false, $"{r.Program}: {r.Country}")) return;
        var now = (await Api.GetAsync<AddressStatus>("addresses")).Settings;
        await Api.DoAsync("addresses.save", now with { Rules = [.. now.Rules, new CountryRule(Guid.NewGuid(), path, [code])] }, 90);
    }, "Saved.");
    [RelayCommand] Task BlockProgram() => Run(async () => { var r = Picked; if (await Preview("app.block", false, r.Program)) await Api.DoAsync("app.access", new SetAccessRequest(PathOf(r), AppAccess.Blocked, null)); });
    [RelayCommand] void Export() { if (Rows is { } rows && Ui.ExportCsv("nexus-talks", ["Program", "File", "Destination", "Country", "Owner", "Kind", "Connections", "Sent", "Received", "Last seen"], rows.Select(r => new object?[] { r.Program, r.Path, r.Target, r.Country, r.Owner, r.Kind, r.Connections, r.Sent, r.Received, r.Last }))) Info = Loc.T("Exported."); }
}

public sealed partial class NamedSwitch(object value, string name, bool on) : ObservableObject
{
    public object Value => value;
    public string Name => name;
    [ObservableProperty] bool _on = on;
}

/// <summary>A mode while it is being changed.</summary>
public sealed partial class SituationEdit : ObservableObject
{
    readonly Situation _from;
    public Guid Id => _from.Id;
    public SituationKind Kind => _from.Kind;
    public bool IsOwn => Kind == SituationKind.Own;
    public string Glyph => Kind switch { SituationKind.Home => "\uE80F", SituationKind.Public => "\uEC32", SituationKind.Game => "\uE7FC", SituationKind.Work => "\uE821", _ => "\uE734" };
    [ObservableProperty] string _name;
    [ObservableProperty] SettingChoice _policy, _privacy;
    [ObservableProperty] bool _blockIncoming, _quiet, _onPublic, _withGame, _timed;
    [ObservableProperty] string _from1, _to1;
    /// <summary>This mode is in force now.</summary>
    [ObservableProperty] bool _active;
    public IReadOnlyList<NamedSwitch> Networks { get; }
    public IReadOnlyList<NamedSwitch> Days { get; }
    public IReadOnlyList<NamedSwitch> SpeedRules { get; }
    public bool HasSpeedRules => SpeedRules.Count > 0;

    static object Keep => "keep";
    public IReadOnlyList<SettingChoice> Policies { get; } = [new(Keep, Loc.T("Leave as it is")), .. Enum.GetValues<FirewallPolicy>().Select(p => new SettingChoice(p, Loc.Name(p)))];
    public IReadOnlyList<SettingChoice> Levels { get; } = [new(Keep, Loc.T("Leave as it is")), .. Enum.GetValues<PrivacyLevel>().Where(l => l != PrivacyLevel.Own).Select(l => new SettingChoice(l, Loc.Name(l)))];

    public SituationEdit(Situation s, IReadOnlyList<NetworkName> networks, IReadOnlyList<TrafficPolicy> rules)
    {
        _from = s;
        _name = Loc.T(s.Name);
        _policy = Policies.FirstOrDefault(p => p.Value.Equals(s.Policy)) ?? Policies[0];
        _privacy = Levels.FirstOrDefault(p => p.Value.Equals(s.Privacy)) ?? Levels[0];
        (_blockIncoming, _quiet, _onPublic, _withGame, _timed) = (s.BlockIncoming, s.Quiet, s.OnPublicNetworks, s.WithGame, s.Schedule is not null);
        var t = s.Schedule ?? new RuleSchedule(127, new(9, 0), new(17, 0));
        (_from1, _to1) = (t.From.ToString("HH:mm", CultureInfo.InvariantCulture), t.To.ToString("HH:mm", CultureInfo.InvariantCulture));
        Networks = [.. networks.Select(n => n.Name).Union(s.Networks, StringComparer.OrdinalIgnoreCase).Select(n => new NamedSwitch(n, n, s.Networks.Contains(n, StringComparer.OrdinalIgnoreCase)))];
        Days = [.. Enum.GetValues<DayOfWeek>().Select(d => new NamedSwitch(d, (Loc.IsArabic ? CultureInfo.GetCultureInfo("ar-EG") : CultureInfo.GetCultureInfo("en-US")).DateTimeFormat.GetDayName(d), (t.DaysMask & 1 << (int)d) != 0))];
        SpeedRules = [.. rules.Select(r => new NamedSwitch(r.Id, r.Name, s.SpeedRules.Contains(r.Id)))];
    }

    public Situation Result()
    {
        RuleSchedule? time = null;
        if (Timed) time = TimeOnly.TryParseExact(From1.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) && TimeOnly.TryParseExact(To1.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var b) ? new RuleSchedule(Days.Where(d => d.On).Sum(d => 1 << (int)(DayOfWeek)d.Value), a, b) : throw new NexusException(Loc.T("Enter times as HH:mm."));
        return _from with
        {
            Name = Name.Trim() == Loc.T(_from.Name) ? _from.Name : Name.Trim(), // A name that was not touched stays translatable.
            Policy = Policy.Value as FirewallPolicy?, Privacy = Privacy.Value as PrivacyLevel?, BlockIncoming = BlockIncoming, Quiet = Quiet, OnPublicNetworks = OnPublic, WithGame = WithGame, Schedule = time,
            Networks = [.. Networks.Where(n => n.On).Select(n => (string)n.Value)], SpeedRules = [.. SpeedRules.Where(r => r.On).Select(r => (Guid)r.Value)],
        };
    }
}

/// <summary>Modes for situations: what each one does, when it starts by itself, and which one is in force.</summary>
public sealed partial class SituationVm(ShellVm s) : PageVm(s, "Modes", "\uE771")
{
    [ObservableProperty] SituationStatus? _status;
    [ObservableProperty] IReadOnlyList<SituationEdit>? _modes;
    [ObservableProperty] SituationEdit? _selected;
    public string NowText => Status?.Now is { } n ? $"{Loc.T(n.Name)} · {Loc.Name(n.Reason)}" : Loc.T("No mode is in force. Your own settings apply.");
    public string? NowError => Status?.Now?.Error is { } e ? Loc.T(e) : null;
    public bool Chosen => Status?.Settings.Manual is not null;

    public override async Task LoadAsync() => await Show(await Api.GetAsync<SituationStatus>("situations"), Modes is null);
    /// <summary>Only the state is renewed, so that a mode that is being changed keeps what was typed.</summary>
    public override async Task TickAsync() => await Show(await Api.GetAsync<SituationStatus>("situations"), false);
    async Task Show(SituationStatus x, bool rows)
    {
        Status = x;
        if (rows)
        {
            var rules = (await Api.GetAsync<TrafficStatus>("traffic")).Policies.Select(p => p.Policy).Where(p => p.Source == PolicySource.User).ToList();
            var id = Selected?.Id;
            Modes = [.. x.Settings.Modes.Select(m => new SituationEdit(m, x.Networks, rules))];
            Selected = Modes.FirstOrDefault(m => m.Id == id) ?? Modes.FirstOrDefault(m => m.Id == x.Now?.Id) ?? Modes.FirstOrDefault();
        }
        foreach (var m in Modes ?? []) m.Active = m.Id == x.Now?.Id;
        foreach (var p in new[] { nameof(NowText), nameof(NowError), nameof(Chosen) }) OnPropertyChanged(p);
    }
    async Task Save(Func<SituationSettings, SituationSettings> f) => await Show(await Api.GetAsync<SituationStatus>("situations.save", f((await Api.GetAsync<SituationStatus>("situations")).Settings), 90), true);

    [RelayCommand] Task ToggleAutomatic() => Run(async () =>
    {
        bool on = Status?.Settings.Automatic != true;
        if (on && !await Preview("modes.auto")) { await LoadAsync(); return; }
        await Save(s => s with { Automatic = on });
    });
    [RelayCommand] Task SaveMode() => Run(async () => { if (Selected is not { } m) return; var r = m.Result(); await Save(s => s with { Modes = [.. s.Modes.Select(x => x.Id == r.Id ? r : x)] }); }, "Saved.");
    [RelayCommand] Task Use() => Run(async () => { if (Selected is not { } m) return; try { await Api.DoAsync("situations.set", new SituationRequest(m.Id), 90); } finally { await LoadAsync(); } });
    [RelayCommand] Task Release() => Run(async () => { await Api.DoAsync("situations.set", new SituationRequest(null), 90); await LoadAsync(); });
    [RelayCommand] Task Add() => Run(async () =>
    {
        var m = new Situation { Name = Loc.T("My mode") };
        await Save(s => s with { Modes = [.. s.Modes, m] });
        Selected = Modes!.First(x => x.Id == m.Id);
    });
    [RelayCommand] Task Delete() => Run(async () => { if (Selected is not { IsOwn: true } m) return; await Save(s => s with { Modes = [.. s.Modes.Where(x => x.Id != m.Id)] }); });
}
