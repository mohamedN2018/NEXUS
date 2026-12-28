using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>This PC at a control panel: registering, its tunnel, its allowance and the choice of a gateway.</summary>
public sealed partial class GatewayVm(ShellVm s) : PageVm(s, "Gateway", "\uE753")
{
    const int VpnPage = 5;
    public ObservableCollection<Row<ManagedGateway>> Gateways { get; } = [];
    [ObservableProperty] ControlStatus? _status;
    [ObservableProperty] string _panel = "", _code = "", _name = Environment.MachineName;
    [ObservableProperty] string _state = "", _advice = "", _speed = "", _allowance = "";
    [ObservableProperty] double _used;
    [ObservableProperty] bool _enrolled, _active;

    public override Task LoadAsync() => TickAsync();
    public override async Task TickAsync() => Show(await Api.GetAsync<ControlStatus>("control"));

    void Show(ControlStatus x)
    {
        Status = x;
        Enrolled = x.Panel is not null;
        var d = x.Device;
        Active = !x.Removed && d is { Status: ManagedStatus.Active, Tunnel: not null };
        (State, Advice) = x switch
        {
            { Removed: true } => ("Removed", "This PC was removed in the panel. Leave it here too, or register again."),
            { Device: null } => ("No contact yet", ""),
            { Device.Status: ManagedStatus.Pending } => ("Waiting for approval", "Somebody with rights in the panel has to approve this PC. NEXUS asks every 20 seconds."),
            { Device.Status: ManagedStatus.Suspended } => ("Suspended", "The tunnel does not work until the panel allows this PC again."),
            { Device.Tunnel: null } => ("No gateway available", "The panel has no working gateway at the moment."),
            { Connected: true } => ("Connected", ""),
            _ => ("Ready", "Select its profile under Local VPN to send your traffic through the gateway."),
        };
        static string Mbit(double? v) => v is { } m ? Ui.Mbit((long)(m * 1_000_000)) : "∞";
        Speed = d is null ? "" : $"↓ {Mbit(d.DownMbit)}   ↑ {Mbit(d.UpMbit)}";
        Allowance = d?.Allowance is not { } a ? "" : a.Limit is { } limit ? $"{Ui.Bytes(a.Used)} / {Ui.Bytes(limit)}" : Ui.Bytes(a.Used);
        Used = d?.Allowance is { Limit: > 0 } b ? Math.Min(100, b.Used * 100.0 / b.Limit.Value) : 0;
        if (!Active) Gateways.Clear();
    }

    [RelayCommand] Task Enroll() => Run(async () =>
    {
        Show(await Api.GetAsync<ControlStatus>("control.enroll", new EnrollRequest(Panel, Code, Name), 60));
        Code = "";
    }, "This PC is registered.");
    [RelayCommand] Task Refresh() => Run(async () => { try { Show(await Api.GetAsync<ControlStatus>("control.refresh", null, 60)); } catch { await TickAsync(); throw; } }, "Up to date.");
    [RelayCommand] Task Measure() => Run(async () => Gateways.Sync(await Api.GetAsync<List<ManagedGateway>>("control.gateways", null, 60), g => g.Id));
    [RelayCommand] Task Use(ManagedGateway g) => Run(async () =>
    {
        if (Status?.Connected == true && !Confirm("The tunnel is built again through the other gateway, which cuts open connections. Go on?")) return;
        Show(await Api.GetAsync<ControlStatus>("control.gateway", new IdRequest(g.Id), 60));
    }, "Done.");
    [RelayCommand] Task Rotate() => Run(async () =>
    {
        if (!Confirm("NEXUS makes a new key for this PC, and the old one ends within a minute. A running tunnel is built again. Go on?")) return;
        Show(await Api.GetAsync<ControlStatus>("control.rotate", null, 60));
    }, "The new key is in force.");
    [RelayCommand] Task Leave() => Run(async () =>
    {
        if (!Confirm("This removes the PC from the panel and deletes its keys here. To come back, you need a new code. Go on?")) return;
        try { Show(await Api.GetAsync<ControlStatus>("control.leave", new LeaveRequest(false), 60)); }
        catch (NexusException e) when (e.Message != Loc.T("The tunnel to this gateway is in use. Disconnect it first."))
        {
            if (!Confirm("The panel did not confirm this, so this PC may stay in its list. Delete the keys here anyway?")) return;
            Show(await Api.GetAsync<ControlStatus>("control.leave", new LeaveRequest(true), 60));
        }
    });
    [RelayCommand] void OpenVpn() => Shell.OpenPage(VpnPage);
}

/// <summary>For people who manage a panel: the devices of all its users.</summary>
public sealed partial class VpnDevicesVm(ShellVm s) : PageVm(s, "VPN Devices", "\uE772")
{
    public ObservableCollection<Row<PanelDevice>> Devices { get; } = [];
    public ObservableCollection<Row<PanelAccount>> Accounts { get; } = [];
    public ObservableCollection<Row<PanelGateway>> Gateways { get; } = [];
    [ObservableProperty] string? _adminPanel;
    [ObservableProperty] string _panel = "", _token = "", _code = "";
    [ObservableProperty] bool _mayChange, _approve;
    [ObservableProperty] Row<PanelAccount>? _account;
    DateTime _next;

    public override async Task LoadAsync()
    {
        var x = await Api.GetAsync<ControlStatus>("control");
        AdminPanel = x.AdminPanel;
        if (Panel.Length == 0) Panel = x.AdminPanel ?? x.Panel ?? "";
        _next = default;
        await TickAsync();
    }

    public override async Task TickAsync()
    {
        if (AdminPanel is null || Busy || DateTime.UtcNow < _next) return;
        _next = DateTime.UtcNow.AddSeconds(15);
        await ReadAsync();
    }

    async Task ReadAsync()
    {
        var x = await Api.GetAsync<PanelOverview>("control.overview", null, 60);
        MayChange = x.Role == "change";
        Devices.Sync(x.Devices.OrderBy(d => d.Status != ManagedStatus.Pending).ThenBy(d => d.Name), d => d.Id);
        Accounts.Sync(x.Accounts, a => a.Id);
        Gateways.Sync(x.Gateways, g => g.Id);
        Account ??= Accounts.FirstOrDefault();
    }

    [RelayCommand] Task SaveToken() => Run(async () =>
    {
        AdminPanel = (await Api.GetAsync<ControlStatus>("control.admin", new PanelAdminRequest(Panel, Token), 60)).AdminPanel;
        Token = "";
        await ReadAsync();
    }, "The access token works and is stored encrypted.");
    [RelayCommand] Task RemoveToken() => Run(async () =>
    {
        AdminPanel = (await Api.GetAsync<ControlStatus>("control.admin", new PanelAdminRequest(Panel, null))).AdminPanel;
        (Code, Account) = ("", null);
        Devices.Clear(); Accounts.Clear(); Gateways.Clear();
    });
    [RelayCommand] Task ApproveDevice(PanelDevice d) => Act(d, PanelAction.Approve);
    [RelayCommand] Task SuspendDevice(PanelDevice d) => Act(d, PanelAction.Suspend);
    [RelayCommand] async Task RevokeDevice(PanelDevice d) { if (Confirm("This device loses its access for ever. It can only come back with a new code. Go on?")) await Act(d, PanelAction.Revoke); }
    Task Act(PanelDevice d, PanelAction a) => Run(async () => { await Api.DoAsync("control.device", new PanelDeviceRequest(d.Id, a), 60); await ReadAsync(); }, "Done. The gateway follows within a minute.");
    [RelayCommand] Task NewCode() => Run(async () =>
    {
        if (Account is null) return;
        Code = (await Api.GetAsync<PanelCode>("control.code", new PanelCodeRequest(Account.Data.Id, Approve), 60)).Code;
    }, "The code works once and for 24 hours. It is shown only now.");
    [RelayCommand] void CopyCode() { if (Code.Length == 0) return; try { System.Windows.Clipboard.SetText(Code); Info = Loc.T("Copied."); } catch (System.Runtime.InteropServices.COMException) { Error = Loc.T("The clipboard is in use. Try again."); } }
    [RelayCommand] void OpenPanel() { if (AdminPanel is { } p && Uri.TryCreate(p, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true })?.Dispose(); }
}
