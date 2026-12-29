using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>A priority, or none. A combo box cannot select null.</summary>
public sealed record PriorityChoice(TrafficPriority? Value) { public override string ToString() => Value is { } v ? Loc.Name(v) : Loc.T("No priority"); }

public sealed record ProtocolChoice(TransportProtocol? Value) { public override string ToString() => Value is { } v ? v.ToString().ToUpperInvariant() : Loc.T("TCP and UDP"); }

public sealed partial class TrafficVm : PageVm
{
    public ObservableCollection<Row<TrafficPolicyStatus>> Rules { get; } = [];
    public TrafficTarget[] Targets { get; } = [TrafficTarget.Application, TrafficTarget.Folder, TrafficTarget.Device];
    public PriorityChoice[] Priorities { get; } = ActivityRow.Priorities;
    public ProtocolChoice[] Protocols { get; } = [new(null), new(TransportProtocol.Tcp), new(TransportProtocol.Udp)];
    [ObservableProperty] IReadOnlyList<NamedSwitch> _days;
    [ObservableProperty] ProtocolChoice _protocol;
    [ObservableProperty] string _hosts = "", _addresses = "", _ports = "";
    [ObservableProperty] bool _each, _full, _more;
    static List<NamedSwitch> NewDays(int mask) => [.. Enum.GetValues<DayOfWeek>().Select(d => new NamedSwitch(d, CultureInfo.GetCultureInfo(Loc.IsArabic ? "ar-EG" : "en-US").DateTimeFormat.GetDayName(d), (mask & 1 << (int)d) != 0))];
    static string[] Parts(string text) => text.Split([',', '،', ';', ' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    [ObservableProperty] TrafficStatus? _status;
    [ObservableProperty] Row<TrafficPolicyStatus>? _selected;
    [ObservableProperty] string _linkDown = "", _linkUp = "", _peak = "";

    [ObservableProperty] TrafficTarget _target = TrafficTarget.Application;
    [ObservableProperty] PriorityChoice _priority;
    [ObservableProperty] string _path = "", _down = "", _up = "", _from = "", _to = "";
    Guid? _editing;
    bool _linkRead;

    public TrafficVm(ShellVm s) : base(s, "Traffic Management", "\uEC4A") => (_priority, _protocol, Days) = (Priorities[0], Protocols[0], NewDays(127));
    public bool Editing => _editing is not null;
    /// <summary>A priority changes nothing until the speed of the line is known.</summary>
    public bool NeedsLink => Status is { Enabled: true, LinkDownBps: null, LinkUpBps: null } && Rules.Any(r => r.Data.Policy.Priority is not null);

    public override Task LoadAsync() { _linkRead = false; return TickAsync(); }
    public override async Task TickAsync()
    {
        var s = await Api.GetAsync<TrafficStatus>("traffic");
        Rules.Sync(s.Policies, p => p.Policy.Id);
        Status = s;
        if (!_linkRead) { (LinkDown, LinkUp, _linkRead) = (Input.Text(s.LinkDownBps / 1e6), Input.Text(s.LinkUpBps / 1e6), true); }
        Peak = s.PeakDownBps is null && s.PeakUpBps is null ? "" : Loc.T("Fastest seen on this PC so far: {0} down, {1} up. The real line can be faster.").Replace("{0}", Ui.Mbit(s.PeakDownBps ?? 0)).Replace("{1}", Ui.Mbit(s.PeakUpBps ?? 0));
        OnPropertyChanged(nameof(NeedsLink));
    }

    [RelayCommand] Task Switch() => Run(async () =>
    {
        bool on = Status?.Enabled != true;
        if (!await Preview(on ? "traffic.on" : "traffic.off", true) || (on && !await DriverConsent())) return;
        try { await Api.DoAsync("traffic.enable", new EnableRequest(on), 60); } finally { await TickAsync(); }
    });
    [RelayCommand] Task SaveLink() => Run(async () => { await Api.DoAsync("traffic.link", new LinkSpeedRequest(Input.Mbit(LinkDown), Input.Mbit(LinkUp))); await LoadAsync(); }, "Saved.");

    [RelayCommand] void Pick() { if ((Target == TrafficTarget.Folder ? PickFolder() : PickExe()) is not { } p) return; Path = p; if (Target == TrafficTarget.Device) Target = TrafficTarget.Application; }
    public void Prefill(string path) { Clear(); (Target, Path) = (TrafficTarget.Application, path); Info = Loc.T("Enter the limit for this program below, then save the rule."); }
    [RelayCommand] void Clear() { _editing = null; (Path, Down, Up, From, To, Priority) = ("", "", "", "", "", Priorities[0]); (Hosts, Addresses, Ports, Protocol, Each, Full, Days) = ("", "", "", Protocols[0], false, false, NewDays(127)); OnPropertyChanged(nameof(Editing)); }
    [RelayCommand] void Edit()
    {
        if (Selected?.Data.Policy is { Source: PolicySource.User } p) Show(p);
    }
    public void Open(TrafficPolicy? rule, string path, ConnectionInfo? c)
    {
        Clear();
        if (rule is not null) { Show(rule); return; }
        (Target, Path) = (TrafficTarget.Application, path);
        if (c is not null) (Hosts, Addresses, Ports, More) = (c.Domain ?? "", c.Domain is null ? c.RemoteAddress : "", c.RemotePort.ToString(CultureInfo.InvariantCulture), true);
    }
    void Show(TrafficPolicy p)
    {
        _editing = p.Id;
        (Target, Path, Down, Up, Priority) = (p.Target, p.Path ?? "", Input.Text(p.DownBps / 1e6), Input.Text(p.UpBps / 1e6), Priorities.First(x => x.Value == p.Priority));
        // The same time twice means the whole day.
        (From, To) = p.Schedule is { } s && s.From != s.To ? (s.From.ToString("HH:mm", CultureInfo.InvariantCulture), s.To.ToString("HH:mm", CultureInfo.InvariantCulture)) : ("", "");
        (Hosts, Addresses, Ports, Protocol, Each, Full, Days) = (string.Join(", ", p.Hosts), string.Join(", ", p.Addresses), p.Ports ?? "", Protocols.First(x => x.Value == p.Protocol), p.Share == LimitShare.Connection, p.Exempt, NewDays(p.Schedule?.DaysMask ?? 127));
        More = p.Filtered || Each || p.Schedule is { DaysMask: not 127 };
        OnPropertyChanged(nameof(Editing));
    }
    [RelayCommand] Task Save() => Run(async () =>
    {
        RuleSchedule? schedule = null;
        int days = Days.Where(d => d.On).Sum(d => 1 << (int)(DayOfWeek)d.Value);
        if (days == 0) throw new NexusException(Loc.T("Choose at least one day."));
        if (From.Length + To.Length == 0 && days != 127) schedule = new RuleSchedule(days, default, default);
        if (From.Length + To.Length > 0) schedule = TimeOnly.TryParse(From, CultureInfo.InvariantCulture, out var f) && TimeOnly.TryParse(To, CultureInfo.InvariantCulture, out var t) ? new RuleSchedule(days, f, t) : throw new NexusException(Loc.T("Enter times as HH:mm."));
        var p = new TrafficPolicy
        {
            Id = _editing ?? Guid.NewGuid(), Name = Target == TrafficTarget.Device ? Loc.T("This PC") : System.IO.Path.GetFileName(Path.Trim().TrimEnd('\\')), Target = Target, Path = Target == TrafficTarget.Device ? null : Path.Trim(),
            DownBps = Input.Mbit(Down), UpBps = Input.Mbit(Up), Priority = Priority.Value, Schedule = schedule,
            Hosts = Parts(Hosts), Addresses = Parts(Addresses), Ports = Ports.Trim().Length == 0 ? null : Ports.Trim(), Protocol = Protocol.Value, Share = Each ? LimitShare.Connection : LimitShare.Together, Exempt = Full,
        };
        if (p.Validate() is { } err) throw new NexusException(Loc.T(err));
        await Api.DoAsync("traffic.save", p);
        Clear();
        await TickAsync();
        Info = Loc.T(Status?.EngineRunning == true ? "The rule is active." : "The rule is saved. It starts working when Traffic Management is on.");
    });
    Task Change(Func<TrafficPolicy, Task> f) => Run(async () =>
    {
        if (Selected?.Data.Policy is not { } p) throw new NexusException(Loc.T("Select a rule first."));
        if (p.Source != PolicySource.User) throw new NexusException(Loc.T("This rule was made automatically. Change it where it comes from."));
        await f(p);
        await TickAsync();
    });
    [RelayCommand] Task Boost(string minutes) => Change(p => Api.DoAsync("traffic.boost", new BoostRequest(p.Id, int.Parse(minutes, CultureInfo.InvariantCulture))));
    [RelayCommand] Task Toggle() => Change(p => Api.DoAsync("traffic.save", p with { Enabled = !p.Enabled }));
    [RelayCommand] Task Delete() => Change(p => Api.DoAsync("traffic.delete", new IdRequest(p.Id)));
}

public sealed record VpnOnlyRow(string Path, bool Online);

public sealed partial class VpnOnlyVm(ShellVm s) : PageVm(s, "VPN-only", "\uE72E")
{
    public ObservableCollection<Row<VpnOnlyRow>> Programs { get; } = [];
    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync()
    {
        var s = await Api.GetAsync<TrafficStatus>("traffic");
        Programs.Sync(s.VpnOnlyApps.Select(a => new VpnOnlyRow(a, !s.OfflineApps.Contains(a, StringComparer.OrdinalIgnoreCase))), a => a.Path);
    }
    [RelayCommand] Task Add() => Run(async () => { if (PickExe() is not { } p || !await Preview("vpnonly", false, System.IO.Path.GetFileName(p))) return; await Api.DoAsync("vpnonly.set", new VpnOnlyRequest(p, true)); await TickAsync(); });
    [RelayCommand] Task Remove(string path) => Run(async () => { await Api.DoAsync("vpnonly.set", new VpnOnlyRequest(path, false)); await TickAsync(); });
}
