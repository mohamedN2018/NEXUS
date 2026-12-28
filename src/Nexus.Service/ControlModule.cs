using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.ControlPlane;
using Nexus.Engine.Gaming;
using Nexus.Engine.Vpn;

namespace Nexus.Service;

/// <param name="Authority">Certificate file of a private authority for the panel, from "--panel-ca". Null: the ones Windows trusts.</param>
public sealed record ControlOptions(string? Authority);

/// <summary>
/// Registers this PC at a control panel and keeps the profile of its gateway up to date. While the panel is away
/// everything stays as it is: the tunnel, its kill switch and all local rules. Site names, addresses and programs never
/// leave this PC; the panel learns the name and the public keys of the PC, its NEXUS version and when it asked.
/// </summary>
public sealed class ControlModule(NexusCore core, TunnelManager tunnel, IRepository repo, ISecretProtector protector, INotifier notifier, TimeProvider time, ControlOptions options, ILogger<ControlModule> log) : IServiceModule, IDisposable
{
    const string Kind = "control", KeySecret = "control-device", TokenSecret = "control-admin", ProfilePrefix = "Gateway";

    /// <param name="NextWireGuard">A new key whose arrival at the panel has not been confirmed.</param>
    sealed record Keys(string Signing, string WireGuard, string? NextWireGuard = null);

    sealed record State
    {
        public string? Panel { get; init; }
        public Guid? DeviceId { get; init; }
        public Guid ProfileId { get; init; } = Guid.NewGuid();
        public ManagedDevice? Device { get; init; }
        public bool Removed { get; init; }
        public DateTimeOffset? LastContact { get; init; }
        public string? AdminPanel { get; init; }
        /// <summary>Addresses that worked, because names cannot be resolved while the kill switch blocks a broken tunnel.</summary>
        public Dictionary<string, string> Known { get; init; } = [];
    }

    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<string, PanelClient> _clients = [];
    volatile State _state = new();
    volatile string? _error;
    DateTimeOffset _next;
    DateTimeOffset _nextNames;
    int _busy;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, IPAddress> _dialed = [];

    public void Register(IpcMethods m)
    {
        m.Read("control", Status);
        m.Act<EnrollRequest>("control.enroll", async (r, ct) => { await EnrollAsync(r, ct); return Status(); });
        m.Act("control.refresh", async ct => { await Locked(() => RefreshAsync(ct), ct); return Status(); });
        m.Act("control.gateways", async ct => await GatewaysAsync(ct));
        m.Act<IdRequest>("control.gateway", async (r, ct) => { await Locked(() => ChooseAsync(r.Id, ct), ct); return Status(); });
        m.Act("control.rotate", async ct => { await Locked(() => RotateAsync(ct), ct); return Status(); });
        m.Act<LeaveRequest>("control.leave", async (r, ct) => { await Locked(() => LeaveAsync(r.Force, ct), ct); return Status(); });
        m.Act<PanelAdminRequest>("control.admin", async (r, ct) => { await Locked(() => SetAdminAsync(r, ct), ct); return Status(); });
        m.Act("control.overview", async ct => await Admin<PanelOverview>(HttpMethod.Get, "/api/v1/manage", null, ct));
        m.Act<PanelDeviceRequest>("control.device", async (r, ct) => { await Admin<JsonElement>(HttpMethod.Post, $"/api/v1/manage/devices/{r.Id}", new { action = r.Action }, ct); repo.AddAudit("Panel", $"{r.Action} {r.Id}"); return null; });
        m.Act<PanelCodeRequest>("control.code", async (r, ct) => { var c = await Admin<PanelCode>(HttpMethod.Post, "/api/v1/manage/codes", new { account = r.Account, approve = r.Approve }, ct); repo.AddAudit("Panel", "Created an enrolment code"); return c; });
    }

    public Task StartAsync(CancellationToken ct)
    {
        if (repo.LoadAll<State>(Kind).FirstOrDefault() is { } s) _state = s;
        ShowPanel();
        return Task.CompletedTask;
    }

    ControlStatus Status() => _state is var s && s.DeviceId is null ? new() { AdminPanel = s.AdminPanel } : new()
    {
        Panel = s.Panel, Device = s.Device, Removed = s.Removed, ProfileId = core.HasProfile(s.ProfileId) ? s.ProfileId : null, LastContact = s.LastContact, Error = _error, AdminPanel = s.AdminPanel,
        Connected = tunnel.Plan?.ProfileId == s.ProfileId && tunnel.Status.State == TunnelState.Up,
    };

    public IEnumerable<FeatureStatus> Features()
    {
        var s = _state;
        if (s.DeviceId is null) return [new("gateway", FeatureState.NeedsSetup)];
        if (s.Removed) return [new("gateway", FeatureState.Error, Gone)];
        if (_error is { } e) return [new("gateway", FeatureState.Attention, e)];
        return [s.Device switch
        {
            { Status: ManagedStatus.Pending } => new("gateway", FeatureState.Attention, "This PC waits for approval in the panel."),
            { Status: ManagedStatus.Suspended } => new("gateway", FeatureState.Attention, "This PC is suspended in the panel."),
            { Allowance: { UsedUp: true, Action: not QuotaAction.Notify } } => new("gateway", FeatureState.Attention, UsedUp),
            _ => tunnel.Plan?.ProfileId == s.ProfileId ? new("gateway", FeatureState.Active) : new FeatureStatus("gateway", FeatureState.Ready),
        }];
    }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_state is not { DeviceId: not null, Removed: false } || now < _next || Interlocked.Exchange(ref _busy, 1) == 1) return Task.CompletedTask;
        _next = now.AddMinutes(1);
        _ = Task.Run(async () =>
        {
            try { await Locked(async () => { await RefreshAsync(ct); await LearnAsync(ct); }, ct); }
            catch (NexusException e) { _error = e.Message; }
            catch (OperationCanceledException) { }
            catch (Exception e) { log.LogError(e, "Contact with the panel failed"); }
            finally
            {
                // A broken tunnel to the gateway asks more often, because the panel may name another one.
                bool broken = tunnel.Plan?.ProfileId == _state.ProfileId && tunnel.Status.State is TunnelState.Down or TunnelState.Degraded;
                _next = time.GetUtcNow().AddSeconds(broken ? 10 : _error is not null || _state.Device?.Status == ManagedStatus.Pending ? 20 : 60);
                Volatile.Write(ref _busy, 0);
            }
        }, ct);
        return Task.CompletedTask;
    }

    async Task Locked(Func<Task> f, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { await f(); } finally { _gate.Release(); }
    }

    // ---- This PC -------------------------------------------------------------------------------------------------------

    Task EnrollAsync(EnrollRequest r, CancellationToken ct) => Locked(async () =>
    {
        if (_state.DeviceId is not null) throw new NexusException("This PC is registered at a panel already. Leave it first.");
        string panel = AddressOf(r.Panel), name = r.Name.Trim();
        if (name.Length is 0 or > 80 || name.Any(c => char.IsControl(c) || c is '<' or '>')) throw new NexusException("Enter a name with 1-80 characters.");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wg = Curve25519.NewKeyPair();
        // Stored before the request, so that an answer that arrives always finds its keys.
        Save(new Keys(Convert.ToBase64String(key.ExportPkcs8PrivateKey()), wg.Private));
        var d = await Ask(panel, c => c.OpenAsync<ManagedDevice>(HttpMethod.Post, "/api/v1/enroll", new { code = r.Code.Trim(), name, signing_key = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), wg_public_key = wg.Public, version = Version }, ct), ct);
        Update(s => s with { Panel = panel, DeviceId = d.Id, ProfileId = Guid.NewGuid(), Device = null, Removed = false });
        ShowPanel();
        repo.AddAudit("Panel", $"Registered at {new Uri(panel).Host}");
        await FollowAsync(d, ct);
    }, ct);

    async Task RefreshAsync(CancellationToken ct) => await FollowAsync(await Device<ManagedDevice>(HttpMethod.Get, "/api/v1/device", null, ct), ct);

    /// <summary>Takes over what the panel says now.</summary>
    async Task FollowAsync(ManagedDevice d, CancellationToken ct)
    {
        var keys = Load() ?? throw new NexusException("The saved keys for the gateway are missing. Leave the panel and register again.");
        // The answer to a change of keys may have been lost. The panel's word decides which one is in force.
        if (keys.NextWireGuard is { } next && Curve25519.PublicKey(next) == d.WgPublicKey) Save(keys = keys with { WireGuard = next, NextWireGuard = null });
        var old = _state.Device;
        if (d is { Status: ManagedStatus.Active, Tunnel: { } t })
        {
            string config;
            try { config = t.ToConfig(keys.WireGuard); } catch (FormatException e) { throw new NexusException(e.Message, e); }
            if (_state.Known.TryGetValue(HostOf(t.Endpoint), out var known) && IPAddress.TryParse(known, out var ip)) tunnel.Remember(HostOf(t.Endpoint), ip);
            // While a game runs over a working tunnel, the change waits.
            if (!(core.RunningGame?.Invoke() is not null && tunnel.Status.State == TunnelState.Up && tunnel.Uses(_state.ProfileId))) await core.SetManagedProfileAsync(_state.ProfileId, $"{ProfilePrefix} {t.GatewayName}", config, ct);
        }
        Update(s => s with { Device = d, LastContact = time.GetUtcNow() });
        _error = null;
        if (old is null) return;
        if (old.Status != d.Status) notifier.Publish(NotificationKind.Gateway, d.Status switch { ManagedStatus.Active => "This PC may use the gateway", ManagedStatus.Suspended => "This PC is suspended in the panel.", _ => "This PC waits for approval in the panel." }, "");
        if (!old.Allowance.UsedUp && d.Allowance.UsedUp) notifier.Publish(NotificationKind.QuotaReached, UsedUp, "");
        if (old.Tunnel is { } a && d.Tunnel is { } b && a.Gateway != b.Gateway) notifier.Publish(NotificationKind.Gateway, "Another gateway carries your traffic now", b.GatewayName);
    }

    async Task ChooseAsync(Guid gateway, CancellationToken ct)
    {
        // The old gateway stops serving this PC, so the change could not wait for the end of the game.
        if (core.RunningGame?.Invoke() is not null && tunnel.Uses(_state.ProfileId)) throw new NexusException(NexusCore.GameRuns);
        await FollowAsync(await Device<ManagedDevice>(HttpMethod.Post, "/api/v1/device/gateways", new { gateway }, ct), ct);
    }

    static string HostOf(string endpoint) => endpoint.LastIndexOf(':') is > 0 and var i ? endpoint[..i].Trim('[', ']') : endpoint;

    /// <summary>
    /// Looks up the names of all gateways while that is possible. When one fails under the kill switch, no name can be
    /// resolved until the tunnel stands again, and the tunnel needs the address of the next gateway.
    /// </summary>
    async Task LearnAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now < _nextNames || _state.Device?.Status != ManagedStatus.Active || (tunnel.IsActive && tunnel.Status.State != TunnelState.Up)) return;
        _nextNames = now.AddMinutes(15);
        var all = await Device<List<ManagedGateway>>(HttpMethod.Get, "/api/v1/device/gateways", null, ct);
        foreach (var host in all.Take(50).Select(g => HostOf(g.Endpoint)).Where(h => Uri.CheckHostName(h) == UriHostNameType.Dns).Distinct())
            if ((await ResolveAsync(host, ct)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) is { } ip) Learn(host, ip);
    }

    void Learn(string host, IPAddress ip) { if (_state.Known.GetValueOrDefault(host) != ip.ToString()) Update(x => x with { Known = new(x.Known) { [host] = ip.ToString() } }); }

    async Task RotateAsync(CancellationToken ct)
    {
        if (core.RunningGame?.Invoke() is not null) throw new NexusException(NexusCore.GameRuns);
        var keys = Load() ?? throw new NexusException("The saved keys for the gateway are missing. Leave the panel and register again.");
        // A key whose answer was lost may be in force already, so it is offered again and never replaced by a third one.
        string next = keys.NextWireGuard ?? Curve25519.NewKeyPair().Private;
        Save(keys with { NextWireGuard = next });
        await FollowAsync(await Device<ManagedDevice>(HttpMethod.Post, "/api/v1/device/key", new { wg_public_key = Curve25519.PublicKey(next) }, ct), ct);
        repo.AddAudit("Panel", "Changed the key of this PC");
    }

    async Task LeaveAsync(bool force, CancellationToken ct)
    {
        var s = _state;
        if (s.DeviceId is null) return;
        if (tunnel.Uses(s.ProfileId)) throw new NexusException("The tunnel to this gateway is in use. Disconnect it first.");
        if (!s.Removed && Load() is not null)
            try { await Device<JsonElement>(HttpMethod.Delete, "/api/v1/device", null, ct); }
            catch (NexusException) when (force || _state.Removed) { }
        await core.RemoveManagedProfileAsync(s.ProfileId, ct);
        repo.DeleteSecret(KeySecret);
        Update(x => new State { AdminPanel = x.AdminPanel, Known = x.Known });
        ShowPanel();
        _error = null;
        repo.AddAudit("Panel", "Left the panel");
    }

    async Task<IReadOnlyList<ManagedGateway>> GatewaysAsync(CancellationToken ct)
    {
        var all = await Device<List<ManagedGateway>>(HttpMethod.Get, "/api/v1/device/gateways", null, ct);
        var (possible, source) = tunnel.ProbeSource(IEgress.Direct);
        return await Task.WhenAll(all.Take(50).Select(async g =>
        {
            if (!possible || !g.Online) return g;
            var ip = (await ResolveAsync(HostOf(g.Endpoint), ct)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ip is null) return g;
            double? best = null;
            for (int i = 0; i < 4; i++) if (await Icmp.PingAsync(ip, source) is { } ms) best = Math.Min(best ?? ms, ms);
            return g with { DelayMs = best };
        }));
    }

    // ---- Administration ------------------------------------------------------------------------------------------------

    async Task SetAdminAsync(PanelAdminRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Token))
        {
            repo.DeleteSecret(TokenSecret);
            Update(s => s with { AdminPanel = null });
            return;
        }
        string panel = AddressOf(r.Panel), token = r.Token.Trim();
        if (token.Length is < 20 or > 200 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')) throw new NexusException("This is not an access token. Create one in the panel under App tokens.");
        await Ask(panel, c => c.AdminAsync<PanelOverview>(HttpMethod.Get, "/api/v1/manage", null, token, ct), ct); // Stored only if it works.
        repo.SaveSecret(TokenSecret, protector.Protect(panel + "\n" + token)); // Together, so that a token never goes to another panel.
        Update(s => s with { AdminPanel = panel });
        repo.AddAudit("Panel", $"Stored an access token for {new Uri(panel).Host}");
    }

    Task<T> Admin<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (repo.LoadSecret(TokenSecret) is not { } secret || protector.Unprotect(secret).Split('\n') is not [var panel, var token]) throw new NexusException("Enter an access token of the panel first.");
        return Ask(panel, c => c.AdminAsync<T>(method, path, body, token, ct), ct);
    }

    // ---- Transport -----------------------------------------------------------------------------------------------------

    const string Gone = "This PC was removed in the panel. Leave it here too, or register again.", UsedUp = "The data allowance of your account is used up.";
    static readonly string Version = typeof(ControlModule).Assembly.GetName().Version?.ToString(3) ?? "0";

    static string AddressOf(string text) { try { return PanelClient.Address(text); } catch (FormatException e) { throw new NexusException(e.Message, e); } }

    async Task<T> Device<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var s = _state;
        if (s is not { Panel: { } panel, DeviceId: { } id } || Load() is not { } keys) throw new NexusException("This PC is not registered at a panel.");
        if (s.Removed) throw new NexusException(Gone);
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(keys.Signing), out _);
        try { return await Ask(panel, c => c.DeviceAsync<T>(method, path, body, id, key, ct), ct); }
        catch (NexusException e)
        {
            if (e.InnerException is PanelException { Code: "revoked" or "device" })
            {
                // The kill switch stays as it is: only the user decides that traffic may take the normal way.
                Update(x => x with { Removed = true });
                notifier.Publish(NotificationKind.Gateway, "This PC was removed in the panel", "Its tunnel does not work any more. Your other settings did not change.");
            }
            _error = e.Message;
            throw;
        }
    }

    async Task<T> Ask<T>(string panel, Func<PanelClient, Task<T>> f, CancellationToken ct)
    {
        try { var x = await f(Client(panel)).ConfigureAwait(false); Trust(panel); return x; }
        catch (PanelException e) { Trust(panel); log.LogInformation("The panel answered {Status} {Code}", e.Status, e.Code); throw new NexusException(Text(e), e); }
        catch (HttpRequestException e) when (e.InnerException is AuthenticationException) { throw new NexusException("The certificate of the panel is not valid, so nothing was sent.", e); }
        catch (Exception e) when (e is HttpRequestException or IOException or SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { throw new NexusException("The panel cannot be reached. Everything stays as it is until it answers.", e); }
    }

    /// <summary>Only an address that proved to be the panel, with its certificate, is remembered and allowed past the kill switch.</summary>
    void Trust(string panel)
    {
        string host = new Uri(panel).IdnHost;
        if (!_dialed.TryGetValue(host, out var ip) || _state.Known.GetValueOrDefault(host) == ip.ToString()) return;
        Learn(host, ip);
        ShowPanel();
    }

    static string Text(PanelException e) => e.Code switch
    {
        "code" => "This code is wrong, used already, or no longer valid.",
        "devices" => "This account has no room for another device.",
        "device" or "revoked" => Gone,
        "clock" => "The clock of this PC is wrong by more than five minutes. Correct it in the Windows settings.",
        "busy" => "The panel is busy for a moment. NEXUS tries again.",
        "throttled" => "Too many requests. Wait a minute.",
        "token" or "not_authenticated" => "The panel does not accept this access token any more.",
        "permission_denied" => "Your role in the panel does not allow this.",
        "status" => "This PC is not active in the panel.",
        "offline" or "full" or "gateway" => "This gateway is not available now.",
        "answer" => "This address does not answer like a NEXUS panel.",
        _ => $"The panel refused this: {e.Message}",
    };

    PanelClient Client(string panel)
    {
        lock (_clients)
            return _clients.TryGetValue(panel, out var c) ? c : _clients[panel] = new PanelClient(panel, Version, time, ConnectAsync, options.Authority is { } file ? X509CertificateLoader.LoadCertificateFromFile(file) : null);
    }

    /// <summary>
    /// Goes past any tunnel, so that a gateway that died or blocks this PC cannot keep it from asking for help. If a kill
    /// switch does not allow that, the tunnel itself may still lead there.
    /// </summary>
    async ValueTask<Stream> ConnectAsync(string host, int port, CancellationToken ct)
    {
        Exception? last = null;
        var ips = (await ResolveAsync(host, ct)).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(3).ToList();
        foreach (var ip in ips)
        {
            var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                if (!IPAddress.IsLoopback(ip)) tunnel.Bind(s, IEgress.Direct);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(4));
                await s.ConnectAsync(new IPEndPoint(ip, port), limit.Token);
                if (!IPAddress.TryParse(host, out _)) _dialed[host] = ip;
                return new NetworkStream(s, ownsSocket: true);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { s.Dispose(); last = e; ct.ThrowIfCancellationRequested(); }
        }
        if (tunnel.Status.State == TunnelState.Up && tunnel.Plan?.ProfileId is not null && ips.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)) is { } far)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                var s = await tunnel.OpenAsync(far, port, limit.Token);
                if (!IPAddress.TryParse(host, out _)) _dialed[host] = far;
                return s;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or IOException) { last = e; ct.ThrowIfCancellationRequested(); }
        }
        throw new IOException("No address of the panel answers.", last);
    }

    async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var ip)) return [ip];
        IPAddress[] all = [];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try { all = await Dns.GetHostAddressesAsync(host, limit.Token); }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
        // A wrong or outdated address does no harm: the certificate must still match the name.
        return IPAddress.TryParse(_state.Known.GetValueOrDefault(host), out var known) && !all.Contains(known) ? [.. all, known] : all;
    }

    /// <summary>Tells the kill switch where the service alone may go outside of the tunnel.</summary>
    void ShowPanel()
    {
        var s = _state;
        tunnel.ServiceEndpoint = s is { DeviceId: not null, Panel: { } p } && new Uri(p) is var u && IPAddress.TryParse(u.HostNameType == UriHostNameType.Dns ? s.Known.GetValueOrDefault(u.IdnHost) : u.Host.Trim('[', ']'), out var ip) ? new IPEndPoint(ip, u.Port) : null;
    }

    Keys? Load() { try { return repo.LoadSecret(KeySecret) is { } c ? JsonSerializer.Deserialize<Keys>(protector.Unprotect(c)) : null; } catch (Exception e) when (e is CryptographicException or JsonException) { log.LogError(e, "The keys for the panel cannot be read"); return null; } }
    void Save(Keys k) => repo.SaveSecret(KeySecret, protector.Protect(JsonSerializer.Serialize(k)));
    void Update(Func<State, State> f) { lock (_clients) { var s = f(_state); _state = s; repo.Upsert(Kind, "current", s); } }

    public void Dispose() { lock (_clients) { foreach (var c in _clients.Values) c.Dispose(); _clients.Clear(); } _gate.Dispose(); }
}
