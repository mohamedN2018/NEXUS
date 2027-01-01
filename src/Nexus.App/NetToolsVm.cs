using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Browser;

namespace Nexus.App;

/// <summary>One router on the way. Without an address it did not answer, which is common and no fault.</summary>
public sealed record Hop(int Number, string? Address, double? Ms, string? Name, string Country, string Owner);
public sealed record Found(string Address, string Kind, string Country, string Owner);
public sealed record AdapterFacts(string Name, string Device, string Addresses, string Gateway, string Dns, string Speed, string? Mac, bool Wireless);
public sealed record PortChoice(int Port, string Name) { public override string ToString() => $"{Port} · {Name}"; }

/// <summary>
/// Everyday tools for one address. They run in this window with the rights of the user and need no service. Nothing is sent
/// before a button is pressed, and only to the address that was typed.
/// </summary>
public sealed partial class NetToolsVm : PageVm
{
    const int Kept = 120, MostHops = 30, Side = 6;
    readonly List<(DateTime At, double? Ms)> _pings = [];
    CancellationTokenSource? _run;

    [ObservableProperty] string _host = "";
    [ObservableProperty] string _port = "443";
    [ObservableProperty] bool _pinging, _tracing;
    [ObservableProperty] IReadOnlyList<ChartSeries>? _chart;
    [ObservableProperty] PingSummary? _pingResult;
    [ObservableProperty] string _pingTarget = "", _traceTarget = "";
    [ObservableProperty] IReadOnlyList<Hop>? _hops;
    [ObservableProperty] IReadOnlyList<Found>? _addresses;
    [ObservableProperty] string? _lookupNote, _portResult;
    [ObservableProperty] bool? _portOpen;
    [ObservableProperty] string _network = "192.168.1.0/24";
    [ObservableProperty] IReadOnlyList<AdapterFacts>? _adapters;
    /// <summary>Where the adapters are read. Pictures with sample data must not show this PC.</summary>
    public static Func<IReadOnlyList<AdapterFacts>> ReadAdapters { get; set; } = Mine;

    public SubnetFacts? Subnet => SubnetMath.Of(Network);
    partial void OnNetworkChanged(string value) => OnPropertyChanged(nameof(Subnet));

    public NetToolsVm(ShellVm s) : base(s, "Network tools", "\uE90F") =>
        s.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellVm.Current) && s.Current != this) Stop(); };

    public override async Task LoadAsync() => Adapters = await Task.Run(ReadAdapters);

    // ---- The target ---------------------------------------------------------------------------------------------------

    string Target => IPAddress.TryParse(Host.Trim(), out var ip) ? ip.ToString() : DomainPattern.TryNormalizeHost(Host, out var h) ? h : throw new NexusException(Loc.T("Enter a name or an address, for example example.com or 192.168.1.1."));

    static async Task<IPAddress[]> ResolveAsync(string target, CancellationToken stop)
    {
        try { return await Dns.GetHostAddressesAsync(target, stop); }
        catch (SocketException) { throw new NexusException(Loc.T("This name has no address. Check the spelling, or the internet connection.")); }
    }
    static async Task<IPAddress> OneAsync(string target, CancellationToken stop) { var all = await ResolveAsync(target, stop); return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault() ?? throw new NexusException(Loc.T("This name has no address. Check the spelling, or the internet connection.")); }

    void Stop() { _run?.Cancel(); _run = null; }
    [RelayCommand] void StopAll() => Stop();

    // ---- Ping ---------------------------------------------------------------------------------------------------------

    /// <summary>One ping each second until it is stopped or another page opens.</summary>
    [RelayCommand] async Task Ping()
    {
        if (Pinging) { Stop(); return; }
        Stop();
        (Error, Info) = (null, null);
        var run = _run = new CancellationTokenSource();
        try
        {
            string target = Target;
            Pinging = true;
            var ip = await OneAsync(target, run.Token);
            _pings.Clear();
            (PingResult, Chart) = (null, null);
            PingTarget = target == ip.ToString() ? target : $"{target} ({ip})";
            while (!run.IsCancellationRequested)
            {
                var (_, ms, from) = await Task.Run(() => ProbeAsync(ip, 128, 2000));
                if (run.IsCancellationRequested) break;
                _pings.Add((DateTime.Now, from is not null && from.Equals(ip) ? ms : null));
                if (_pings.Count > Kept) _pings.RemoveAt(0);
                ShowPings();
                await Task.Delay(Math.Max(100, 1000 - (int)(ms ?? 1000)), run.Token);
            }
        }
        catch (NexusException e) { Error = e.Message; }
        catch (OperationCanceledException) { }
        finally { Pinging = false; if (_run == run) _run = null; }
    }

    void ShowPings()
    {
        PingResult = PingSummary.Of([.. _pings.Select(p => p.Ms)]);
        Chart = [new(Loc.T("Round trip"), "NxDown", [.. _pings.Select(p => new ChartPoint(p.At, p.Ms))])];
    }

    /// <summary>
    /// One question with a limited number of steps. Windows gives no time for an answer that comes from a router on the way, so
    /// the time is measured here.
    /// </summary>
    static async Task<(IPStatus Status, double? Ms, IPAddress? From)> ProbeAsync(IPAddress to, int steps, int wait)
    {
        try
        {
            using var ping = new Ping();
            var t = Stopwatch.StartNew();
            var r = await ping.SendPingAsync(to, wait, new byte[32], new PingOptions(steps, true)).ConfigureAwait(false);
            double ms = t.Elapsed.TotalMilliseconds;
            return r.Status is IPStatus.Success ? (r.Status, r.RoundtripTime > 0 ? r.RoundtripTime : Math.Min(ms, 1), r.Address) : r.Status is IPStatus.TtlExpired or IPStatus.TimeExceeded ? (r.Status, ms, r.Address) : (r.Status, null, null);
        }
        catch (Exception e) when (e is PingException or SocketException or NotSupportedException) { return (IPStatus.Unknown, null, null); }
    }

    // ---- Route --------------------------------------------------------------------------------------------------------

    [RelayCommand] async Task Trace()
    {
        if (Tracing) { Stop(); return; }
        Stop();
        (Error, Info) = (null, null);
        var run = _run = new CancellationTokenSource();
        try
        {
            string target = Target;
            Tracing = true;
            var ip = await OneAsync(target, run.Token);
            TraceTarget = target == ip.ToString() ? target : $"{target} ({ip})";
            Hops = [];
            var all = new List<Hop>();
            bool there = false;
            // Some steps at the same time, because silent routers would otherwise make it slow.
            for (int n = 1; n <= MostHops && !there; n += Side)
            {
                var step = await Task.Run(() => Task.WhenAll(Enumerable.Range(n, Math.Min(Side, MostHops - n + 1)).Select(async k => { var r = await ProbeAsync(ip, k, 1500); return (k, r: r.From is null ? await ProbeAsync(ip, k, 1500) : r); })));
                run.Token.ThrowIfCancellationRequested();
                foreach (var (k, r) in step) { all.Add(Describe(k, r.From, r.Ms)); if (r.Status == IPStatus.Success) { there = true; break; } }
                Hops = [.. all];
            }
            if (!there)
            {
                // The silent rest says nothing. One line is enough to show that it goes on.
                while (all.Count > 1 && all[^1].Address is null && all[^2].Address is null) all.RemoveAt(all.Count - 1);
                Hops = [.. all];
                Info = Loc.T("The target does not answer pings. The way was followed as far as routers answer.");
            }
            var names = await Task.Run(() => Task.WhenAll(all.Select(h => NameAsync(h.Address))));
            run.Token.ThrowIfCancellationRequested();
            Hops = [.. all.Zip(names, (h, name) => h with { Name = name })];
        }
        catch (NexusException e) { Error = e.Message; }
        catch (OperationCanceledException) { }
        finally { Tracing = false; if (_run == run) _run = null; }
    }

    static (string Country, string Owner) Place(string address)
    {
        var g = GeoIp.Default.Find(address);
        return g is null ? ("—", "—") : g.Local ? (Loc.T("Local network"), "—") : (g.Country is { } c ? GeoIp.Name(c, Loc.IsArabic) : "—", g.Owner ?? "—");
    }
    static Hop Describe(int number, IPAddress? a, double? ms) { if (a is null) return new(number, null, null, null, "—", "—"); var (c, o) = Place(a.ToString()); return new(number, a.ToString(), ms, null, c, o); }

    static async Task<string?> NameAsync(string? address)
    {
        if (address is null) return null;
        using var limit = new CancellationTokenSource(2000);
        try { return (await Dns.GetHostEntryAsync(address, limit.Token).WaitAsync(limit.Token)).HostName is { } n && n != address ? n : null; }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException) { return null; }
    }

    // ---- Name and port ------------------------------------------------------------------------------------------------

    [RelayCommand] Task LookUp() => Run(async () =>
    {
        (Addresses, LookupNote) = (null, null);
        string target = Target;
        using var limit = new CancellationTokenSource(10_000);
        if (IPAddress.TryParse(target, out _)) LookupNote = await NameAsync(target) is { } n ? $"{Loc.T("Name")}: {Loc.Ltr(n)}" : Loc.T("This address has no name.");
        var t = Stopwatch.StartNew();
        IPAddress[] all;
        try { all = await ResolveAsync(target, limit.Token); } catch (OperationCanceledException) { throw new NexusException(Loc.T("No DNS server answered in time.")); }
        LookupNote ??= Loc.T("Answered in {0} by the DNS that Windows uses.").Replace("{0}", Ui.Ms(t.Elapsed.TotalMilliseconds));
        Addresses = [.. all.Select(a => { var (c, o) = Place(a.ToString()); return new Found(a.ToString(), a.AddressFamily == AddressFamily.InterNetwork ? "IPv4" : "IPv6", c, o); })];
    });

    public IReadOnlyList<PortChoice> Common { get; } = [new(443, "HTTPS"), new(80, "HTTP"), new(53, "DNS"), new(22, "SSH"), new(3389, Loc.T("Remote Desktop")), new(445, Loc.T("Shared folders")), new(9100, Loc.T("Printer")), new(25565, "Minecraft")];
    [ObservableProperty] PortChoice? _chosen;
    partial void OnChosenChanged(PortChoice? value) { if (value is not null) Port = value.Port.ToString(CultureInfo.InvariantCulture); }

    [RelayCommand] Task TestPort() => Run(async () =>
    {
        (PortResult, PortOpen) = (null, null);
        string target = Target;
        if (Input.Number(Port, "Enter a port from 1 to 65535.") is not { } n || n is < 1 or > 65535 || n % 1 != 0) throw new NexusException(Loc.T("Enter a port from 1 to 65535."));
        int port = (int)n;
        string name = Loc.Ltr($"{target}:{port}");
        using var limit = new CancellationTokenSource(8000);
        var ip = await OneAsync(target, limit.Token);
        using var tcp = new TcpClient(ip.AddressFamily);
        var t = Stopwatch.StartNew();
        try { await tcp.ConnectAsync(ip, port, limit.Token); (PortOpen, PortResult) = (true, Loc.T("{0} is open. It answered in {1}.").Replace("{0}", name).Replace("{1}", Ui.Ms(t.Elapsed.TotalMilliseconds))); }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused) { (PortOpen, PortResult) = (false, Loc.T("{0} is closed. The device is there, but no program answers at this port.").Replace("{0}", name)); }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { (PortOpen, PortResult) = (false, Loc.T("{0} does not answer. A firewall may hide it, or the device is off.").Replace("{0}", name)); }
    });

    // ---- This PC ------------------------------------------------------------------------------------------------------

    static IReadOnlyList<AdapterFacts> Mine() =>
        [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)).Select(n =>
        {
            var p = n.GetIPProperties();
            string Join(IEnumerable<string> x) => string.Join("\n", x.Distinct()) is { Length: > 0 } s ? s : "—";
            var mac = n.GetPhysicalAddress().GetAddressBytes();
            return new AdapterFacts(n.Name, n.Description, Join(p.UnicastAddresses.Where(a => !a.Address.IsIPv6LinkLocal).Select(a => $"{a.Address}/{a.PrefixLength}")), Join(p.GatewayAddresses.Select(g => g.Address.ToString()).Where(a => a is not ("0.0.0.0" or "::"))),
                Join(p.DnsAddresses.Where(a => !a.IsIPv6SiteLocal).Select(a => a.ToString())), n.Speed > 0 ? Ui.Mbit(n.Speed) : "—", mac.Length == 6 ? string.Join(":", mac.Select(b => b.ToString("x2", CultureInfo.InvariantCulture))) : null, n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        }).Where(a => a.Addresses != "—")];
    [RelayCommand] void UseGateway(AdapterFacts a) { if (a.Gateway != "—") Host = a.Gateway.Split('\n')[0]; }

    /// <summary>For pictures with sample data.</summary>
    public void Show(IReadOnlyList<(DateTime At, double? Ms)> pings, string target, IReadOnlyList<Hop> hops) { _pings.Clear(); _pings.AddRange(pings); ShowPings(); (Host, PingTarget, TraceTarget, Hops) = (target, target, target, hops); }
}
