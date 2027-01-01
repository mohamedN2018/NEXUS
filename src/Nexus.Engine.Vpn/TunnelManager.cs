using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Vpn;

public sealed record TunnelPlan
{
    /// <summary>Default path. Null means local interception only: everything exits directly unless a rule says otherwise.</summary>
    public Guid? ProfileId { get; init; }
    public IReadOnlyList<RoutingRule> Rules { get; init; } = [];
    public bool KillSwitch { get; init; }
    public bool AllowLan { get; init; } = true;
    /// <summary>Runs the packet engine even without routing rules, because speed limits are enforced there.</summary>
    public bool Shape { get; init; }
    /// <summary>False when only speeds are controlled: name lookups then keep using the servers that Windows is set to.</summary>
    public bool AnswerDns { get; init; } = true;

    /// <summary>
    /// Whether this plan needs nothing else than the other one. Another plan builds the tunnel again, and that cuts every open
    /// connection, so a value that has no effect now, such as the local network without a kill switch, does not count.
    /// </summary>
    public bool SameAs(TunnelPlan? other) => other is not null && ProfileId == other.ProfileId && KillSwitch == other.KillSwitch && (!KillSwitch || AllowLan == other.AllowLan) && Shape == other.Shape && AnswerDns == other.AnswerDns &&
        Rules.Select(Key).SequenceEqual(other.Rules.Select(Key));
    static (RouteMatch, string, RouteTarget, Guid?) Key(RoutingRule r) => (r.Match, r.Pattern, r.Target, r.ProfileId);
}

public interface IProfileSource
{
    TunnelProfile? Find(Guid id);
    WireGuardConfig WireGuard(Guid id);
    ProxyCredentials Credentials(Guid id);
}

/// <summary>Undoes the one tunnel change that outlives the adapters: the server's host route.</summary>
public sealed class RouteRollback : IRollbackHandler
{
    public const string KindName = "route";
    public string Kind => KindName;

    public void Undo(JournalEntry e)
    {
        if (!Cidr.TryParse(e.Data["dest"], out var dest)) throw new FormatException("Journal entry is not valid.");
        NetConfig.DeleteRoute(ulong.Parse(e.Data["luid"]), dest, IPAddress.Parse(e.Data["gateway"]));
    }
}

/// <summary>
/// Owns the tunnel lifecycle. A plain WireGuard tunnel uses kernel routing only. Per-application or per-domain rules
/// and proxies add the Wintun packet engine in front.
/// </summary>
public sealed class TunnelManager(IProfileSource profiles, IFirewallEngine firewall, INetworkJournal journal, INotifier notifier, TimeProvider time, string serviceExe, ILogger<TunnelManager> log)
    : IEgress, IRouteConnector, IAsyncDisposable
{
    static readonly Guid TunId = new("6f0b9a52-3d1c-4c7e-9a41-0e6b1f5a7c20"), ProbeId = new("6f0b9a52-3d1c-4c7e-9a41-0e6b1f5a7c22");
    static readonly IPAddress TunAddress = IPAddress.Parse("10.255.77.1");
    static readonly Cidr[] DefaultV4 = [new(IPAddress.Any, 1), new(IPAddress.Parse("128.0.0.0"), 1)];
    static readonly Cidr[] DefaultV6 = [new(IPAddress.IPv6Any, 1), new(IPAddress.Parse("8000::"), 1)];

    sealed class WgLink(WireGuardAdapter adapter, WireGuardConfig config, IPEndPoint endpoint)
    {
        public WireGuardAdapter Adapter => adapter;
        public WireGuardConfig Config => config;
        public IPEndPoint Endpoint => endpoint;
        public uint Index;
    }

    readonly SemaphoreSlim _op = new(1);
    readonly RouteRollback _rollback = new();
    readonly Dictionary<Guid, WgLink> _links = [];
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, IPAddress> _lastEndpoint = new(StringComparer.OrdinalIgnoreCase);
    WintunDevice? _tun;
    TunStack? _stack;
    PhysicalPath? _physical;
    /// <summary>Which of these adapters Windows uses for the internet. Null when none of them has a router.</summary>
    public static uint? InternetAdapter(IReadOnlyCollection<uint> among) => among.Count == 0 ? null : NetConfig.Best((index, _) => among.Contains(index))?.Index;
    TunnelPlan? _plan;
    CancellationTokenSource? _watch;
    TunnelState _state;
    TunnelNature _nature;
    DateTimeOffset? _since;
    string? _error;
    bool _killSwitch;

    public TunnelHooks? Hooks { get; set; }
    public BandwidthShaper Shaper { get; } = new(time);
    /// <summary>True while traffic passes the packet engine, which is where speed limits take effect.</summary>
    public bool EngineRunning => _stack is not null;
    /// <summary>Interfaces that lead to an external tunnel for traffic of the given program; empty when there is none.</summary>
    public IReadOnlyList<ulong> TunnelInterfacesFor(string app)
    {
        if (_plan is not { } plan || _state is not (TunnelState.Up or TunnelState.Degraded)) return [];
        // Without a domain, because only a decision that holds for every destination is safe here.
        if (_tun is null) return _nature == TunnelNature.ExternalWireGuard ? [.. _links.Values.Select(l => l.Adapter.Luid)] : [];
        if (plan.Rules.Any(r => r is { Match: RouteMatch.Domain, Target: RouteTarget.Direct }) && !plan.Rules.Any(r => r.Match == RouteMatch.Application && r.Pattern.Equals(app, StringComparison.OrdinalIgnoreCase))) return [];
        return RoutePolicy.Decide(plan.Rules, plan.ProfileId, app, null).Target == RouteTarget.Profile ? [_tun.Luid] : [];
    }
    /// <summary>
    /// The local address from which an echo request takes the same way as the program's traffic. Echo requests do not pass
    /// the packet engine, so they must name their way. Possible is false when that way cannot carry them, as with a proxy.
    /// </summary>
    public (bool Possible, IPAddress? Source) ProbeSource(string? app)
    {
        if (_plan is not { } plan || _tun is null) return (true, null);
        var d = RoutePolicy.Decide(plan.Rules, plan.ProfileId, app, null);
        return d.Target switch { RouteTarget.Direct => ProbeSource(IEgress.Direct), RouteTarget.Profile => ProbeSource(d.ProfileId!.Value), _ => (false, null) };
    }
    public (bool Possible, IPAddress? Source) ProbeSource(Guid path)
    {
        if (path != IEgress.Direct) return _links.TryGetValue(path, out var l) && l.Config.Addresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Address is { } own ? (true, own) : (false, null);
        return !IsActive || _physical is not { } p ? (true, null) : NetConfig.AddressOf(p.Index) is { } ip ? (true, ip) : (false, null);
    }
    /// <summary>The router of the network this PC is connected to.</summary>
    public IPAddress? Router => (_physical ?? NetConfig.Physical([]))?.Gateway;
    /// <summary>Servers whose packets carry the traffic of other programs.</summary>
    public IReadOnlyList<IPEndPoint> CarrierEndpoints => [.. _links.Values.Select(l => l.Endpoint)];
    public event Action? Changed;
    public bool IsActive => _plan is not null;
    public TunnelPlan? Plan => _plan;
    public bool Uses(Guid profile) => _plan is { } p && (p.ProfileId == profile || p.Rules.Any(r => r.ProfileId == profile));

    public TunnelStatus Status
    {
        get
        {
            var id = _plan?.ProfileId;
            WireGuardStats? wg = null;
            if (id is { } g && _links.TryGetValue(g, out var link)) try { wg = link.Adapter.Stats(); } catch (Win32Exception) { }
            return new TunnelStatus
            {
                State = _state, Nature = _nature, ProfileId = id, ProfileName = id is { } p ? profiles.Find(p)?.Name : null, Since = _since,
                LastHandshake = wg?.LastHandshake, BytesSent = (long?)wg?.TxBytes ?? _stack?.BytesUp ?? 0, BytesReceived = (long?)wg?.RxBytes ?? _stack?.BytesDown ?? 0,
                KillSwitchArmed = _killSwitch, Error = _error, ActiveFlows = _stack?.ActiveFlows ?? 0,
            };
        }
    }

    public async Task StartAsync(TunnelPlan plan, CancellationToken ct)
    {
        await _op.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            TearDown(releaseKillSwitch: !plan.KillSwitch);
            Set(TunnelState.Starting);
            try
            {
                await BuildAsync(plan, ct).ConfigureAwait(false);
                _plan = plan;
                _since = time.GetUtcNow();
                _error = null;
                Set(TunnelState.Up);
                _watch = new CancellationTokenSource();
                _ = WatchAsync(plan, _watch.Token);
            }
            catch (Exception e)
            {
                // A failed start returns to the normal network, kill switch included: the user never had a working tunnel to protect.
                TearDown(releaseKillSwitch: true);
                _error = Describe(e);
                Set(TunnelState.Off);
                throw e is NexusException or OperationCanceledException ? e : new NexusException(_error, e);
            }
        }
        finally { _op.Release(); }
    }

    public async Task StopAsync()
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try { Set(TunnelState.Stopping); TearDown(releaseKillSwitch: true); _error = null; Set(TunnelState.Off); }
        finally { _op.Release(); }
    }

    /// <summary>
    /// Builds the running tunnel again with the present settings of its profiles. The kill switch stays on, and failures
    /// are repeated as after a lost connection, so this never falls back to the normal network by itself.
    /// </summary>
    public async Task RebuildAsync()
    {
        await _op.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_plan is not { } plan) return;
            _watch?.Cancel();
            _watch = new CancellationTokenSource();
            var token = _watch.Token;
            _ = Task.Run(() => RecoverAsync(plan, token), CancellationToken.None);
        }
        finally { _op.Release(); }
    }

    static string Describe(Exception e) => e is Win32Exception { NativeErrorCode: 5 } ? "The tunnel needs the NEXUS service to run with administrator rights." : e.Message;
    void Set(TunnelState s) { _state = s; Changed?.Invoke(); }

    async Task BuildAsync(TunnelPlan plan, CancellationToken ct)
    {
        _physical = NetConfig.Physical(OwnLuids()) ?? throw new NexusException("No active network connection was found.");
        var needed = plan.Rules.Where(r => r.Target == RouteTarget.Profile).Select(r => r.ProfileId!.Value).Append(plan.ProfileId ?? Guid.Empty).Where(g => g != Guid.Empty).Distinct()
            .Select(g => profiles.Find(g) ?? throw new NexusException("The selected profile no longer exists.")).ToList();
        var main = plan.ProfileId is { } id ? needed.First(p => p.Id == id) : null;
        bool direct = main?.Kind == ProfileKind.WireGuard && plan.Rules.Count == 0 && !plan.Shape;
        _nature = main is null ? TunnelNature.LocalInterception : main.Kind == ProfileKind.WireGuard ? TunnelNature.ExternalWireGuard : TunnelNature.ExternalProxy;

        foreach (var p in needed.Where(p => p.Kind == ProfileKind.WireGuard)) await AddLinkAsync(p, direct, ct).ConfigureAwait(false);
        // The kill switch of the tunnel before still names the old server. It must let the new one answer, or no change would ever succeed.
        if (_killSwitch) Protect(plan, direct);
        if (main?.Kind == ProfileKind.WireGuard) await WaitHandshakeAsync(_links[main.Id], ct).ConfigureAwait(false);
        else if (main is not null) await ProbeProxyAsync(main.Id, ct).ConfigureAwait(false);

        var luids = _links.Values.Select(l => l.Adapter.Luid).ToList();
        if (!direct) { await StartPacketEngineAsync(plan, ct).ConfigureAwait(false); luids.Add(_tun!.Luid); }

        bool v6 = direct && _links[main!.Id].Config is var c && c.Addresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6) && c.AllowedIps.Any(a => a.Address.Equals(IPAddress.IPv6Any) && a.PrefixLength == 0);
        // Interception without a tunnel must not take IPv6 away. A tunnel without IPv6 must, or traffic would bypass it.
        if (main is not null && !v6) firewall.SetIpv6Block(true);
        if (plan.KillSwitch && main is not null)
        {
            Protect(plan, direct);
            _killSwitch = true;
        }
    }

    /// <summary>Replaces the filters of the kill switch in one step, so nothing gets out in between.</summary>
    void Protect(TunnelPlan plan, bool direct)
    {
        // Programs with a "Direct" rule are outside the tunnel by the user's choice. A proxy that runs on this PC needs that to reconnect.
        string[] exempt = [.. plan.Rules.Where(r => r is { Match: RouteMatch.Application, Target: RouteTarget.Direct }).Select(r => r.Pattern)];
        firewall.EngageKillSwitch(new KillSwitchPlan([.. OwnLuids()], direct ? [] : [serviceExe, .. exempt], _links.Values.Select(l => l.Endpoint).ToList(), plan.AllowLan));
    }

    IReadOnlyCollection<ulong> OwnLuids() => [.. _links.Values.Select(l => l.Adapter.Luid), .. _tun is null ? Array.Empty<ulong>() : [_tun.Luid]];

    async Task<IPEndPoint> EndpointAsync(WireGuardConfig c, CancellationToken ct)
    {
        if (IPAddress.TryParse(c.EndpointHost, out var ip)) return new IPEndPoint(ip, c.EndpointPort);
        IPAddress[] all;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try { all = await Dns.GetHostAddressesAsync(c.EndpointHost, limit.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // While the kill switch is on, no DNS can leave this PC. Reconnect to the address that worked before.
            if (_lastEndpoint.TryGetValue(c.EndpointHost, out var known)) return new IPEndPoint(known, c.EndpointPort);
            throw new NexusException($"The tunnel server name {c.EndpointHost} could not be resolved.", e);
        }
        var chosen = all.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).First();
        _lastEndpoint[c.EndpointHost] = chosen;
        return new IPEndPoint(chosen, c.EndpointPort);
    }

    /// <summary>The address of a tunnel server that may be needed when names cannot be resolved.</summary>
    public void Remember(string host, IPAddress ip) => _lastEndpoint[host] = ip;

    async Task AddLinkAsync(TunnelProfile p, bool ownsDefaultRoute, CancellationToken ct)
    {
        var config = profiles.WireGuard(p.Id);
        var endpoint = await EndpointAsync(config, ct).ConfigureAwait(false);
        var adapter = await Adapters.CreateAsync(() => new WireGuardAdapter(AdapterName(p), p.Id), log, ct).ConfigureAwait(false);
        var link = new WgLink(adapter, config, endpoint);
        _links[p.Id] = link;
        adapter.Configure(config, endpoint);
        adapter.SetUp(true);
        link.Index = NetConfig.IndexOf(adapter.Luid);
        uint mtu = (uint)(config.Mtu ?? 1420);
        foreach (bool v6 in new[] { false, true })
        {
            var family = v6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
            var addresses = config.Addresses.Where(a => a.Address.AddressFamily == family).ToList();
            if (addresses.Count == 0) continue;
            NetConfig.SetInterface(adapter.Luid, v6, ownsDefaultRoute ? 1u : 9000u, Math.Max(mtu, v6 ? 1280u : 576u));
            foreach (var a in addresses) NetConfig.AddAddress(adapter.Luid, a.Address, a.PrefixLength);
            foreach (var r in config.AllowedIps.Where(r => r.Address.AddressFamily == family))
            {
                // Two halves beat the existing default route without deleting it, so nothing needs to be put back later.
                var routes = r.PrefixLength == 0 && ownsDefaultRoute ? v6 ? DefaultV6 : DefaultV4 : [r];
                foreach (var x in routes) NetConfig.AddRoute(adapter.Luid, x, NetConfig.OnLink(x), 0);
            }
        }
        if (!ownsDefaultRoute && endpoint.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(endpoint.Address))
        {
            // With Wintun holding the default route, WireGuard's own packets need an explicit way out.
            var host = new Cidr(endpoint.Address, 32);
            journal.Begin(new JournalEntry($"route:{host}", RouteRollback.KindName, new() { ["luid"] = _physical!.Luid.ToString(), ["dest"] = host.ToString(), ["gateway"] = _physical.Gateway.ToString() }, time.GetUtcNow()));
            NetConfig.AddRoute(_physical.Luid, host, _physical.Gateway, 0);
        }
    }

    static string AdapterName(TunnelProfile p) => "NEXUS " + new string(p.Name.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '-' or '_').Take(40).ToArray()).Trim();

    static async Task WaitHandshakeAsync(WgLink link, CancellationToken ct)
    {
        // WireGuard shakes hands only when there is something to send.
        using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        SetInterface(udp, link.Index);
        var target = new IPEndPoint(link.Config.AllowedIps.Any(a => a.PrefixLength == 0 && a.Address.AddressFamily == AddressFamily.InterNetwork) ? IPAddress.Parse("1.1.1.1")
            : link.Config.AllowedIps.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address).FirstOrDefault() ?? IPAddress.Parse("1.1.1.1"), 9);
        for (int i = 0; i < 40; i++)
        {
            if (i % 10 == 0) try { udp.SendTo([0], target); } catch (SocketException) { }
            if (link.Adapter.Stats().LastHandshake is not null) return;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
        throw new NexusException("The WireGuard server did not answer. Check the server address, the keys, and that UDP is not blocked on this network.");
    }

    async Task StartPacketEngineAsync(TunnelPlan plan, CancellationToken ct)
    {
        var hooks = Hooks ?? throw new InvalidOperationException("Tunnel hooks are not configured.");
        _tun = await Adapters.CreateAsync(() => new WintunDevice("NEXUS Local Tunnel", TunId), log, ct).ConfigureAwait(false);
        NetConfig.SetInterface(_tun.Luid, false, 1, 1500);
        NetConfig.AddAddress(_tun.Luid, TunAddress, 30);
        _stack = new TunStack(_tun, TunAddress, (app, domain) => RoutePolicy.Decide(plan.Rules, plan.ProfileId, app, domain), ConnectAsync, OpenUdpAsync, hooks, log, Shaper, plan.AnswerDns);
        _stack.Start();
        _tun.Start(_stack.OnPacket);
        foreach (var r in DefaultV4) NetConfig.AddRoute(_tun.Luid, r, IPAddress.Any, 0);
    }

    void TearDown(bool releaseKillSwitch)
    {
        _watch?.Cancel();
        _watch = null;
        // The kill switch goes last on a real stop and stays on during a reconnect, so there is no gap.
        void Try(string what, Action a) { try { a(); } catch (Exception e) { log.LogError(e, "Tunnel cleanup failed: {What}", what); } }
        Try("packet engine", () => { _stack?.Dispose(); _tun?.Dispose(); });
        (_stack, _tun) = (null, null);
        foreach (var l in _links.Values) Try("WireGuard adapter", l.Adapter.Dispose);
        _links.Clear();
        foreach (var e in journal.Pending().Where(e => e.Kind == RouteRollback.KindName)) Try(e.Key, () => { _rollback.Undo(e); journal.Complete(e.Key); });
        Try("IPv6 filter", () => firewall.SetIpv6Block(false));
        if (releaseKillSwitch) { Try("kill switch", firewall.ReleaseKillSwitch); _killSwitch = false; }
        (_plan, _since, _nature) = (null, null, TunnelNature.None);
    }

    /// <summary>Checks the path every few seconds and rebuilds it with growing pauses when it stops working.</summary>
    async Task WatchAsync(TunnelPlan plan, CancellationToken ct)
    {
        int failures = 0;
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                string? problem = await ProblemAsync(plan, ct).ConfigureAwait(false);
                if (problem is null)
                {
                    if (_state == TunnelState.Degraded) Set(TunnelState.Up);
                    failures = 0;
                    continue;
                }
                _error = problem;
                if (++failures < 2) { Set(TunnelState.Degraded); continue; }
                break;
            }
        }
        catch (OperationCanceledException) { return; }

        // Local interception protects nothing, so there is nothing to warn about: traffic just takes the normal way meanwhile.
        if (plan.ProfileId is not null) notifier.Publish(NotificationKind.TunnelDown, "Tunnel connection lost", plan.KillSwitch ? "The kill switch is blocking traffic while NEXUS reconnects." : "NEXUS is reconnecting. Traffic may use the normal connection until then.");
        _ = Task.Run(() => RecoverAsync(plan, ct), CancellationToken.None);
    }

    async Task RecoverAsync(TunnelPlan plan, CancellationToken stopped)
    {
        for (int attempt = 0; !stopped.IsCancellationRequested; attempt++)
        {
            await _op.WaitAsync().ConfigureAwait(false);
            try
            {
                if (stopped.IsCancellationRequested) return; // The user stopped or changed the tunnel meanwhile.
                var watch = _watch;
                _watch = null; // TearDown must not cancel the token that marks this recovery as current.
                TearDown(releaseKillSwitch: !plan.KillSwitch);
                _watch = watch;
                _plan = plan;
                Set(TunnelState.Down);
                try
                {
                    await BuildAsync(plan, stopped).ConfigureAwait(false);
                    _since = time.GetUtcNow();
                    _error = null;
                    Set(TunnelState.Up);
                    if (plan.ProfileId is not null) notifier.Publish(NotificationKind.TunnelUp, "Tunnel reconnected", "Traffic is using the tunnel again.");
                    _ = WatchAsync(plan, stopped);
                    return;
                }
                catch (Exception e) when (e is not OperationCanceledException) { _error = Describe(e); log.LogWarning("Tunnel recovery attempt {Attempt} failed: {Reason}", attempt + 1, e.Message); }
            }
            finally { _op.Release(); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 2 * Math.Pow(2, attempt))), stopped).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    async Task<string?> ProblemAsync(TunnelPlan plan, CancellationToken ct)
    {
        try
        {
            var now = NetConfig.Physical(OwnLuids());
            if (now is null) return "The network connection was lost.";
            if (now.Index != _physical?.Index || !now.Gateway.Equals(_physical.Gateway)) return "The network changed.";
            if (plan.ProfileId is not { } id) return null;
            if (_links.TryGetValue(id, out var link))
            {
                // Healthy sessions renew keys every two minutes while there is traffic; the probe provides some.
                var hs = link.Adapter.Stats().LastHandshake;
                if (hs is not null && time.GetUtcNow() - hs < TimeSpan.FromSeconds(200)) return null;
                await WaitHandshakeAsync(link, ct).ConfigureAwait(false);
                return time.GetUtcNow() - link.Adapter.Stats().LastHandshake < TimeSpan.FromSeconds(200) ? null : "The WireGuard server stopped answering.";
            }
            await ProbeProxyAsync(id, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested) { return Describe(e); }
    }

    async Task<double> ProbeProxyAsync(Guid id, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));
        long t = Stopwatch.GetTimestamp();
        try { using var s = await ((IRouteConnector)this).ConnectAsync(id, "1.1.1.1", 443, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new NexusException("The proxy did not answer in time."); }
        catch (Exception e) when (e is SocketException or IOException) { throw new NexusException($"The proxy could not be reached: {e.Message}", e); }
        return Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    }

    /// <summary>Tests one profile without changing any route. WireGuard needs a short-lived adapter for that.</summary>
    public async Task<double> TestProfileAsync(Guid id, CancellationToken ct)
    {
        var p = profiles.Find(id) ?? throw new NexusException("The profile no longer exists.");
        if (p.Kind != ProfileKind.WireGuard) return await ProbeProxyAsync(id, ct).ConfigureAwait(false);
        if (_links.TryGetValue(id, out var active))
            return active.Adapter.Stats().LastHandshake is not null ? 0 : throw new NexusException("The WireGuard server has not answered yet.");
        var config = profiles.WireGuard(id);
        var ep = await EndpointAsync(config, ct).ConfigureAwait(false);
        long t = Stopwatch.GetTimestamp();
        using var adapter = await Adapters.CreateAsync(() => new WireGuardAdapter("NEXUS Test", ProbeId), log, ct).ConfigureAwait(false);
        // Keepalive makes the driver start a handshake by itself, without any address or route.
        adapter.Configure(config with { KeepAlive = 1 }, ep);
        adapter.SetUp(true);
        for (int i = 0; i < 100; i++)
        {
            if (adapter.Stats().LastHandshake is not null) return Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            await Task.Delay(80, ct).ConfigureAwait(false);
        }
        throw new NexusException("The WireGuard server did not answer.");
    }

    static void SetInterface(Socket s, uint index)
    {
        if (s.AddressFamily == AddressFamily.InterNetwork) s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, IPAddress.HostToNetworkOrder((int)index));
        else s.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)31, (int)index);
    }

    public void Bind(Socket socket, Guid? profileId = null)
    {
        if (_tun is null && profileId is null) return; // Normal routing is already right.
        var id = profileId ?? _plan?.ProfileId ?? IEgress.Direct;
        if (_links.TryGetValue(id, out var link)) SetInterface(socket, link.Index);
        else if (IsActive && _physical is { } p) SetInterface(socket, p.Index);
    }

    public async Task<Stream> OpenAsync(IPAddress address, int port, CancellationToken ct)
    {
        if (_plan?.ProfileId is { } id && profiles.Find(id) is { Kind: not ProfileKind.WireGuard }) return await ((IRouteConnector)this).ConnectAsync(id, address.ToString(), port, ct).ConfigureAwait(false);
        return await DialAsync(new IPEndPoint(address, port), null, ct).ConfigureAwait(false);
    }

    async Task<Stream> DialAsync(IPEndPoint ep, Guid? path, CancellationToken ct)
    {
        var s = new Socket(ep.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { if (!IPAddress.IsLoopback(ep.Address)) Bind(s, path); await s.ConnectAsync(ep, ct).ConfigureAwait(false); return new NetworkStream(s, ownsSocket: true); }
        catch { s.Dispose(); throw; }
    }

    async Task<Stream> DialProxyAsync(TunnelProfile p, CancellationToken ct)
    {
        IPAddress[] ips = IPAddress.TryParse(p.Host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(p.Host, ct).ConfigureAwait(false);
        return await DialAsync(new IPEndPoint(ips.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).First(), p.Port), IEgress.Direct, ct).ConfigureAwait(false);
    }

    async Task<Stream> IRouteConnector.ConnectAsync(Guid profileId, string host, int port, CancellationToken ct)
    {
        var p = profiles.Find(profileId) ?? throw new NexusException("The selected profile no longer exists.");
        if (p.Kind == ProfileKind.WireGuard)
        {
            if (!_links.ContainsKey(profileId)) throw new NexusException($"The tunnel {p.Name} is not connected.");
            var ips = IPAddress.TryParse(host, out var ip) ? [ip] : await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            return await DialAsync(new IPEndPoint(ips[0], port), profileId, ct).ConfigureAwait(false);
        }
        var s = await DialProxyAsync(p, ct).ConfigureAwait(false);
        try
        {
            var cred = profiles.Credentials(profileId);
            if (p.Kind == ProfileKind.Socks5) { await Socks5.RequestAsync(s, 1, host, port, cred, ct).ConfigureAwait(false); return s; }
            if (p.UseTls) s = await HttpConnect.WrapTlsAsync(s, p.Host, ct).ConfigureAwait(false);
            await HttpConnect.RequestAsync(s, host, port, cred, ct).ConfigureAwait(false);
            return s;
        }
        catch (Exception e) { s.Dispose(); if (e is EndOfStreamException) throw new NexusException("The proxy closed the connection.", e); throw; }
    }

    Task<Stream> ConnectAsync(RouteDecision d, IPEndPoint dest, CancellationToken ct) =>
        d.Target == RouteTarget.Profile ? ((IRouteConnector)this).ConnectAsync(d.ProfileId!.Value, dest.Address.ToString(), dest.Port, ct) : DialAsync(dest, IEgress.Direct, ct);

    async Task<IUdpChannel?> OpenUdpAsync(RouteDecision d, CancellationToken ct)
    {
        if (d.Target == RouteTarget.Direct) return new DirectUdp(s => Bind(s, IEgress.Direct));
        var p = profiles.Find(d.ProfileId!.Value) ?? throw new NexusException("The selected profile no longer exists.");
        if (p.Kind == ProfileKind.WireGuard) return new DirectUdp(s => Bind(s, p.Id));
        if (p.Kind == ProfileKind.HttpProxy) return null;
        var control = await DialProxyAsync(p, ct).ConfigureAwait(false);
        try
        {
            var relay = await Socks5.RequestAsync(control, 3, "0.0.0.0", 0, profiles.Credentials(p.Id), ct).ConfigureAwait(false);
            if (relay.Address.Equals(IPAddress.Any)) relay.Address = ((IPEndPoint)((NetworkStream)control).Socket.RemoteEndPoint!).Address;
            return new SocksUdp(control, new DirectUdp(s => { if (!IPAddress.IsLoopback(relay.Address)) Bind(s, IEgress.Direct); }), relay);
        }
        catch { control.Dispose(); throw; }
    }

    /// <summary>Checks which interface Windows would really use, without sending anything.</summary>
    public (bool? Leak, List<string> Findings) CheckRoutes()
    {
        if (_plan?.ProfileId is null) return (null, ["No external tunnel is active, so websites and your provider see your normal address."]);
        var own = OwnLuids();
        var f = new List<string>();
        bool leak = false;
        foreach (var t in new[] { "1.1.1.1", "200.1.1.1" })
            if (NetConfig.RouteTo(IPAddress.Parse(t)) is { } luid && !own.Contains(luid)) { leak = true; f.Add($"Traffic to {t} would bypass the tunnel."); }
        bool v6Out = NetConfig.RouteTo(IPAddress.Parse("2606:4700:4700::1111")) is { } l6 && !own.Contains(l6);
        if (v6Out) f.Add("This network offers IPv6 outside the tunnel. NEXUS blocks it while the tunnel is active.");
        if (!leak) f.Add("All internet routes lead into the tunnel.");
        return (leak, f);
    }

    public static bool RemoveDrivers()
    {
        bool a = WintunDevice.RemoveDriver(), b = WireGuardAdapter.RemoveDriver();
        return a && b;
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
