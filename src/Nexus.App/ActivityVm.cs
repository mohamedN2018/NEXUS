using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

public enum SpeedUnit { Mbit, Megabyte, Kilobyte }
public enum ActivityZone { All, Internet, Local }
public enum ActivityOrder { Data, Speed, Name }

/// <summary>Speeds in the unit that the user chose, for reading and for typing.</summary>
public static class SpeedText
{
    static double Bits(SpeedUnit u) => u switch { SpeedUnit.Megabyte => 8 * 1024 * 1024, SpeedUnit.Kilobyte => 8 * 1024, _ => 1e6 };
    public static string Name(SpeedUnit u) => u switch { SpeedUnit.Megabyte => "MB/s", SpeedUnit.Kilobyte => "KB/s", _ => "Mbit/s" };
    public static string Show(double? bps, SpeedUnit u) => bps is not { } b ? "—" : b < 1 ? "0" : (b / Bits(u)) switch { < 10 and var x => x.ToString("0.0#", CultureInfo.InvariantCulture), < 100 and var x => x.ToString("0.#", CultureInfo.InvariantCulture), var x => x.ToString("0", CultureInfo.InvariantCulture) };
    /// <summary>What was typed must come back as the same number.</summary>
    public static string Text(long? bps, SpeedUnit u) => bps is { } b ? (b / Bits(u)).ToString("0.###", CultureInfo.InvariantCulture) : "";
    public static long? Parse(string text, SpeedUnit u) => Input.Number(text, "Enter a speed as a number, for example 5 or 0.5.") is { } v ? (long)Math.Round(v * Bits(u)) : null;
}

public sealed record UnitChoice(SpeedUnit Value) { public override string ToString() => SpeedText.Name(Value); }

/// <summary>A program, or one of its connections below it. The numbers and ticks in it are its speed rule.</summary>
public sealed partial class ActivityRow(string key, bool program, Func<ActivityRow, string, Task> save) : ObservableObject
{
    bool _reading;
    long? _shownDown = -1, _shownUp = -1;
    SpeedUnit _unit;

    public string Key => key;
    public bool IsProgram => program;
    public static PriorityChoice[] Priorities { get; } = [new(null), new(TrafficPriority.Critical), new(TrafficPriority.High), new(TrafficPriority.Normal), new(TrafficPriority.Low)];

    public string Name { get; init; } = "";
    public string? Path { get; init; }
    public ConnectionInfo? Connection { get; private set; }
    public TrafficPolicy? Rule { get; private set; }
    [ObservableProperty] string _title = "";
    [ObservableProperty] string? _hint;
    [ObservableProperty] bool _open;
    [ObservableProperty] int _count;
    [ObservableProperty] string _down = "", _up = "", _data = "";
    [ObservableProperty] bool _downOn, _upOn;
    [ObservableProperty] string _downLimit = "", _upLimit = "";
    [ObservableProperty] PriorityChoice _priority = Priorities[0];
    [ObservableProperty] bool _slowed;
    [ObservableProperty] bool _blocked;
    public double Speed { get; private set; }
    public double Bytes { get; private set; }
    /// <summary>Without a file there is nothing that a rule could name, the engine carries IPv4 only, and the service refuses to limit NEXUS itself.</summary>
    public bool CanLimit => Path is not null && !Own && (Connection is not { } c || !Local(c) && !c.RemoteAddress.Contains(':'));
    bool Own => System.IO.Path.GetFileName(Path)?.ToLowerInvariant() is "nexus.exe" or "nexus.service.exe" or "nexus.browserbridge.exe";
    public static bool Local(ConnectionInfo c) => GeoIp.Default.Find(c.RemoteAddress)?.Local != false;

    public void Show(SpeedUnit unit, double? down, double? up, long? received, long? sent, TrafficPolicy? rule, bool slowed, ConnectionInfo? connection = null)
    {
        _reading = true;
        try
        {
            (Connection, Rule, Slowed) = (connection, rule, slowed);
            (Speed, Bytes) = ((down ?? 0) + (up ?? 0), (double)(received ?? 0) + (sent ?? 0));
            (Down, Up, Data) = (SpeedText.Show(down, unit), SpeedText.Show(up, unit), received is null && sent is null ? "—" : Ui.Bytes(Bytes));
            (DownOn, UpOn, Priority) = (rule?.LimitDown is not null, rule?.LimitUp is not null, Priorities.First(p => p.Value == rule?.Priority));
            // A number that is being typed stays until the rule really changed.
            if (rule?.DownBps != _shownDown || unit != _unit) (_shownDown, DownLimit) = (rule?.DownBps, SpeedText.Text(rule?.DownBps, unit));
            if (rule?.UpBps != _shownUp || unit != _unit) (_shownUp, UpLimit) = (rule?.UpBps, SpeedText.Text(rule?.UpBps, unit));
            _unit = unit;
        }
        finally { _reading = false; }
    }
    /// <summary>After a refusal the fields show the stored rule again.</summary>
    public void Reset() => (_shownDown, _shownUp) = (-1, -1);

    void Save(string what) { if (!_reading) _ = save(this, what); }
    partial void OnDownOnChanged(bool value) => Save("down.on");
    partial void OnUpOnChanged(bool value) => Save("up.on");
    partial void OnDownLimitChanged(string value) => Save("down");
    partial void OnUpLimitChanged(string value) => Save("up");
    // A list of choices has no selection for a moment while its row leaves the screen.
    partial void OnPriorityChanged(PriorityChoice value) { if (value is not null) Save("priority"); }
}

/// <summary>Every program and connection with its speed now, and its limits beside it.</summary>
public sealed partial class ActivityVm : PageVm
{
    const int MostConnections = 150, Kept = 90;
    readonly Dictionary<string, ActivityRow> _known = [];
    readonly Dictionary<string, Queue<(DateTime At, double Down, double Up)>> _past = [];
    readonly SemaphoreSlim _saving = new(1);
    List<AppTraffic> _apps = [];
    List<ConnectionInfo> _connections = [];

    public ObservableCollection<ActivityRow> Rows { get; } = [];
    public UnitChoice[] Units { get; } = [.. Enum.GetValues<SpeedUnit>().Select(u => new UnitChoice(u))];
    public ActivityZone[] Zones { get; } = Enum.GetValues<ActivityZone>();
    public ActivityOrder[] Orders { get; } = Enum.GetValues<ActivityOrder>();
    [ObservableProperty] UnitChoice _unit;
    [ObservableProperty] ActivityZone _zone;
    [ObservableProperty] ActivityOrder _order;
    [ObservableProperty] string _search = "";
    [ObservableProperty] ActivityRow? _selected;
    [ObservableProperty] TrafficStatus? _status;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    public string ChartUnit => Unit.Value == SpeedUnit.Mbit ? "mbit" : "rate";
    [ObservableProperty] string _chartTitle = "";
    [ObservableProperty] bool _showChart = true;
    [ObservableProperty] string? _about;
    /// <summary>Somebody types in the table. The rows keep their places until the field is left.</summary>
    [ObservableProperty] bool _typing;
    /// <summary>Limits are written down, but nothing carries them out.</summary>
    public bool Waiting => Status is { EngineRunning: false } s && s.Policies.Any(p => p.Policy.Enabled);

    public ActivityVm(ShellVm s) : base(s, "Live speed", "\uE9D2") => _unit = Units[(int)s.Prefs.Unit];

    partial void OnUnitChanged(UnitChoice value) { if (value is null) return; Shell.SetUnit(value.Value); OnPropertyChanged(nameof(ChartUnit)); Arrange(); }
    partial void OnZoneChanged(ActivityZone value) => Arrange();
    partial void OnOrderChanged(ActivityOrder value) => Arrange();
    partial void OnSearchChanged(string value) => Arrange();
    partial void OnSelectedChanged(ActivityRow? value) => Draw();

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        _apps = await Api.GetAsync<List<AppTraffic>>("apps");
        _connections = await Api.GetAsync<List<ConnectionInfo>>("connections");
        Status = await Api.GetAsync<TrafficStatus>("traffic");
        OnPropertyChanged(nameof(Waiting));
        var now = DateTime.Now;
        foreach (var a in _apps) Remember(a.Key, now, a.DownloadBps, a.UploadBps);
        foreach (var g in _connections.GroupBy(Id)) Remember(g.Key, now, g.Sum(c => c.DownloadBps ?? 0), g.Sum(c => c.UploadBps ?? 0));
        foreach (var k in _past.Where(p => (now - p.Value.Last().At).TotalSeconds > 30).Select(p => p.Key).ToList()) { _past.Remove(k); _known.Remove(k); }
        Arrange();
        Draw();
    }
    void Remember(string key, DateTime at, double? down, double? up)
    {
        if (!_past.TryGetValue(key, out var q)) _past[key] = q = new();
        q.Enqueue((at, down ?? 0, up ?? 0));
        while (q.Count > Kept) q.Dequeue();
    }

    static string Id(ConnectionInfo c) => $"{c.ProcessId}|{c.Protocol}|{c.LocalAddress}|{c.LocalPort}|{c.RemoteAddress}|{c.RemotePort}";
    static string Owner(ConnectionInfo c) => c.ExecutablePath ?? c.ProcessName;
    ActivityRow Get(string key, bool program, string name, string? path) => _known.TryGetValue(key, out var r) ? r : _known[key] = new ActivityRow(key, program, SaveAsync) { Name = name, Path = path };

    /// <summary>The rule that the fields of a row stand for. Rules with ports or a protocol are changed on the page of the rules.</summary>
    TrafficPolicyStatus? RuleFor(string? path, ConnectionInfo? c) => path is null ? null : Status?.Policies.FirstOrDefault(s => s.Policy is { Source: PolicySource.User, Target: TrafficTarget.Application, Ports: null, Protocol: null } p && string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase) &&
        (c is null ? !p.Filtered : c.Domain is { } d ? p.Addresses.Count == 0 && p.Hosts.Count == 1 && p.Hosts[0].Equals(d, StringComparison.OrdinalIgnoreCase) : p.Hosts.Count == 0 && p.Addresses.Count == 1 && p.Addresses[0] == c.RemoteAddress));

    void Arrange()
    {
        var unit = Unit.Value;
        string q = Search.Trim();
        bool InZone(ConnectionInfo c) => Zone == ActivityZone.All || ActivityRow.Local(c) == (Zone == ActivityZone.Local);
        bool Found(ConnectionInfo c) => q.Length == 0 || Has(c.Domain, q) || Has(c.RemoteAddress, q) || c.RemotePort.ToString(CultureInfo.InvariantCulture) == q;
        var byApp = _connections.Where(InZone).GroupBy(Owner, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var programs = new List<(ActivityRow Row, List<ConnectionInfo> Below)>();
        foreach (var a in _apps)
        {
            var below = byApp.GetValueOrDefault(a.ExecutablePath ?? a.Name) ?? byApp.GetValueOrDefault(a.Key) ?? [];
            var rule = RuleFor(a.ExecutablePath, null);
            if (below.Count == 0 && (Zone != ActivityZone.All || a.ActiveConnections == 0 && (a.DownloadBps ?? 0) + (a.UploadBps ?? 0) < 1 && rule is null)) continue;
            bool named = q.Length == 0 || Has(a.Name, q) || Has(a.ExecutablePath, q);
            if (!named) { below = [.. below.Where(Found)]; if (below.Count == 0) continue; }
            var r = Get(a.Key, true, a.Name, a.ExecutablePath);
            (r.Title, r.Hint, r.Count, r.Blocked) = (a.Name, a.ExecutablePath, below.Count, a.Access != AppAccess.Allowed);
            r.Show(unit, a.DownloadBps, a.UploadBps, a.BytesReceived, a.BytesSent, rule?.Policy, rule?.Limiting == true);
            programs.Add((r, below));
        }
        IEnumerable<(ActivityRow Row, List<ConnectionInfo> Below)> sorted = programs;
        // While somebody types, a row that jumps would take the field away.
        if (Typing) { var place = Rows.Select((r, i) => (r.Key, i)).ToDictionary(x => x.Key, x => x.i); sorted = programs.OrderBy(p => place.GetValueOrDefault(p.Row.Key, int.MaxValue)); }
        else sorted = Order switch { ActivityOrder.Name => programs.OrderBy(p => p.Row.Title, StringComparer.CurrentCultureIgnoreCase), ActivityOrder.Speed => programs.OrderByDescending(p => p.Row.Speed).ThenByDescending(p => p.Row.Bytes), _ => programs.OrderByDescending(p => p.Row.Bytes) };
        var wanted = new List<ActivityRow>();
        foreach (var (row, below) in sorted)
        {
            wanted.Add(row);
            if (!row.Open) continue;
            foreach (var c in below.DistinctBy(Id).OrderBy(c => c.FirstSeen).ThenBy(c => c.RemoteAddress, StringComparer.Ordinal).ThenBy(c => c.LocalPort).Take(MostConnections))
            {
                var r = Get(Id(c), false, row.Name, c.ExecutablePath);
                var rule = RuleFor(c.ExecutablePath, c);
                (r.Title, r.Hint) = (c.Domain ?? c.RemoteAddress, $"{c.RemoteAddress}:{c.RemotePort} {c.Protocol.ToString().ToUpperInvariant()}");
                r.Show(unit, c.DownloadBps, c.UploadBps, c.BytesReceived, c.BytesSent, rule?.Policy, rule?.Limiting == true, c);
                wanted.Add(r);
            }
        }
        var keep = wanted.ToHashSet();
        for (int i = Rows.Count - 1; i >= 0; i--) if (!keep.Contains(Rows[i])) Rows.RemoveAt(i);
        for (int i = 0; i < wanted.Count; i++)
        {
            int at = i < Rows.Count && Rows[i] == wanted[i] ? i : Rows.IndexOf(wanted[i]);
            if (at < 0) Rows.Insert(i, wanted[i]); else if (at != i) Rows.Move(at, i);
        }
    }

    void Draw()
    {
        if (Selected is { } r && !_past.ContainsKey(r.Key)) Selected = null;
        var points = Selected is { } s ? _past[s.Key].ToList() : [.. _past.Where(p => _apps.Any(a => a.Key == p.Key)).SelectMany(p => p.Value).GroupBy(p => p.At).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(x => x.Down), g.Sum(x => x.Up)))];
        ChartTitle = Selected switch { null => Loc.T("All programs"), { IsProgram: true } p => p.Title, { } c => $"{c.Name} · {c.Title}" };
        Chart = [new(Loc.T("Download"), "NxDown", [.. points.Select(p => new ChartPoint(p.At, p.Down))]), new(Loc.T("Upload"), "NxUp", [.. points.Select(p => new ChartPoint(p.At, p.Up))])];
        About = Selected switch
        {
            null => null,
            { Connection: { } c } => string.Join("  ·  ", new[] { Loc.Ltr($"{c.RemoteAddress}:{c.RemotePort}"), Place(c), GeoIp.Default.Find(c.RemoteAddress)?.Owner, Loc.T($"Process {c.ProcessId}"), Loc.T(c.State) }.Where(x => !string.IsNullOrEmpty(x))),
            { Path: { } p } => Loc.Ltr(p),
            _ => Loc.T("Windows does not tell where this program is, so it cannot get a rule."),
        };
    }
    static string? Place(ConnectionInfo c) => GeoIp.Default.Find(c.RemoteAddress) switch { { Local: true } => Loc.T("Local network"), { Country: { } x } => GeoIp.Name(x, Loc.IsArabic), _ => null };

    /// <summary>Writes one changed field into the rule of the row. A rule that says nothing any more is removed.</summary>
    async Task SaveAsync(ActivityRow row, string what)
    {
        var (down, up, downOn, upOn, priority, unit) = (row.DownLimit, row.UpLimit, row.DownOn, row.UpOn, row.Priority.Value, Unit.Value);
        await _saving.WaitAsync();
        try
        {
            (Error, Info) = (null, null);
            if (!row.CanLimit) throw new NexusException(Loc.T("Only internet connections over IPv4 of a program with a known file can be limited."));
            // The stored rule is read again: another field of this row may have been saved a moment ago.
            Status = await Api.GetAsync<TrafficStatus>("traffic");
            var old = RuleFor(row.Path, row.Connection)?.Policy;
            var p = old ?? new TrafficPolicy { Name = System.IO.Path.GetFileName(row.Path!), Path = row.Path, Hosts = row.Connection?.Domain is { } d ? [d] : [], Addresses = row.Connection is { Domain: null } c ? [c.RemoteAddress] : [] };
            const string first = "Type the speed beside the tick first.";
            p = what switch
            {
                "down" => SpeedText.Parse(down, unit) is var v ? p with { DownBps = v, DownOff = false, Exempt = p.Exempt && v is null } : p,
                "up" => SpeedText.Parse(up, unit) is var v ? p with { UpBps = v, UpOff = false, Exempt = p.Exempt && v is null } : p,
                "down.on" => p.DownBps is null && downOn ? throw new NexusException(Loc.T(first)) : p with { DownOff = !downOn && p.DownBps is not null },
                "up.on" => p.UpBps is null && upOn ? throw new NexusException(Loc.T(first)) : p with { UpOff = !upOn && p.UpBps is not null },
                "full" => p with { Exempt = !p.Exempt, DownBps = null, UpBps = null, DownOff = false, UpOff = false },
                _ => p with { Priority = priority },
            };
            if (p.DownBps is null && p.UpBps is null && p.Priority is null && !p.Exempt) { if (old is not null) await Api.DoAsync("traffic.delete", new IdRequest(old.Id)); }
            else
            {
                if (p.Validate() is { } err) throw new NexusException(Loc.T(err));
                await Api.DoAsync("traffic.save", p with { Enabled = true });
            }
        }
        catch (NexusException e) { Error = e.Message; row.Reset(); }
        finally { _saving.Release(); }
        try { await TickAsync(); } catch (NexusException e) { Error ??= e.Message; }
    }

    [RelayCommand] void Expand(ActivityRow r) { r.Open = !r.Open; Arrange(); }
    [RelayCommand] void ShowAll() => Selected = null;
    [RelayCommand] Task Switch() => Run(async () =>
    {
        bool on = Status?.Enabled != true;
        if (!await Preview(on ? "traffic.on" : "traffic.off", true) || (on && !await DriverConsent())) return;
        try { await Api.DoAsync("traffic.enable", new EnableRequest(on), 60); } finally { await TickAsync(); }
    });
    ActivityRow Chosen => Selected is { Path: not null } r ? r : throw new NexusException(Loc.T("Select an application with a known file path."));
    [RelayCommand] Task Block() => Run(async () =>
    {
        var r = Chosen;
        var access = _apps.FirstOrDefault(a => a.ExecutablePath == r.Path)?.Access ?? AppAccess.Allowed;
        if (access == AppAccess.Allowed && !await Preview("app.block", false, System.IO.Path.GetFileName(r.Path!))) return;
        await Api.DoAsync("app.access", new SetAccessRequest(r.Path!, access == AppAccess.Allowed ? AppAccess.Blocked : AppAccess.Allowed, null));
        await TickAsync();
    });
    [RelayCommand] Task Full() => Run(() => SaveAsync(Chosen, "full"));
    [RelayCommand] void Details() { try { var r = Chosen; Shell.EditRule(r.Rule, r.Path!, r.Connection); } catch (NexusException e) { Error = e.Message; } }
}
