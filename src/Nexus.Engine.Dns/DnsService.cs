using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Dns;

/// <summary>Local DNS proxy: blocking, per-domain overrides, cache, encrypted upstreams and split DNS for local names.</summary>
public sealed class DnsService(ISystemDns system, IEgress egress, DomainMap domains, INotifier notifier, TimeProvider time, ILogger<DnsService> log) : IDnsService, IDisposable
{
    readonly DnsCache _cache = new(time);
    readonly ResolverPool _pool = new(time);
    readonly ConcurrentDictionary<string, Lazy<Task<byte[]>>> _inflight = new();
    readonly SemaphoreSlim _limit = new(512);
    volatile IReadOnlyDictionary<string, string> _overrides = new Dictionary<string, string>();
    volatile IReadOnlyList<string> _blocked = [];
    volatile IReadOnlyList<string> _suffixes = [];
    volatile IResolver? _networkResolver;
    CancellationTokenSource? _stop;
    readonly List<Socket> _sockets = [];
    NexusSettings _settings = new();
    long _queries, _hits, _blockedCount;
    double? _latency;
    bool _v6, _systemEnabled, _wasFallback;
    string? _error;
    Timer? _debounce;

    public event Action<DnsQueryRecord>? QueryServed;
    public IPEndPoint? Endpoint { get; private set; }
    /// <summary>Supplies port-53 flows that bypass the proxy; wired to the monitoring engine by the host.</summary>
    public Func<IReadOnlyList<ConnectionInfo>> PlainDnsFlows { get; set; } = () => [];

    static readonly string[] LocalZones = ["local", "lan", "home", "internal", "home.arpa", "localdomain", "corp", "intranet", "private", "10.in-addr.arpa", "168.192.in-addr.arpa", "254.169.in-addr.arpa", "docker.internal"];

    public void Configure(NexusSettings s)
    {
        _settings = s;
        RefreshNetwork();
        bool plain = s.AllowPlainDnsFallback && s.Mode != PrivacyMode.MaximumPrivacy;
        _pool.Configure(ResolverCatalog.Create(s.CustomResolvers, egress), s.ResolverOrder, plain ? _networkResolver : null);
        _cache.Clear();
    }

    /// <summary>For tests and special setups: use exactly these resolvers.</summary>
    public void ConfigureResolvers(IReadOnlyList<IResolver> all, IReadOnlyList<string> order) => _pool.Configure(all, order, null);

    void RefreshNetwork()
    {
        var servers = system.NetworkServers();
        _networkResolver = servers.Count == 0 ? null : new PlainResolver("system", "Network DNS (not encrypted)", servers.Take(3).Select(a => new IPEndPoint(a, 53)).ToArray(), egress);
        _suffixes = system.Suffixes();
    }

    public void Start(int port = 53)
    {
        if (_stop is not null) return;
        _stop = new CancellationTokenSource();
        try
        {
            // Windows reserves whole port ranges, for example for Docker, so a free TCP port can be closed for UDP. Only tests use port 0.
            for (int i = 0; Endpoint is null; i++)
                try { Endpoint = Listen(IPAddress.Loopback, i == 0 ? port : Random.Shared.Next(20_000, 48_000)); }
                catch (SocketException) when (port == 0 && i < 20) { }
            _v6 = false;
            if (Socket.OSSupportsIPv6)
                try { Listen(IPAddress.IPv6Loopback, Endpoint.Port); _v6 = true; }
                catch (SocketException e) { log.LogInformation("IPv6 loopback DNS is not available: {Reason}", e.Message); }
            _error = null;
        }
        catch (SocketException e)
        {
            Stop();
            _error = $"The local DNS proxy could not start on port {port}: {e.Message}";
            throw new NexusException(_error, e);
        }
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    IPEndPoint Listen(IPAddress ip, int port)
    {
        var tcp = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        var udp = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            tcp.Bind(new IPEndPoint(ip, port));
            udp.IOControl(unchecked((int)0x9800000C), [0], null); // SIO_UDP_CONNRESET off: a vanished client must not break the listener.
            udp.Bind(tcp.LocalEndPoint!);
            tcp.Listen(64);
        }
        catch { tcp.Dispose(); udp.Dispose(); throw; }
        _sockets.AddRange([tcp, udp]);
        var ep = (IPEndPoint)udp.LocalEndPoint!;
        var ct = _stop!.Token;
        _ = UdpLoop(udp, ct);
        _ = TcpLoop(tcp, ct);
        return ep;
    }

    public void Stop()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _debounce?.Dispose();
        _debounce = null;
        _stop?.Cancel();
        _stop = null;
        foreach (var s in _sockets) s.Dispose();
        _sockets.Clear();
        Endpoint = null;
    }

    /// <summary>Points Windows at the proxy, but only after the proxy has proven that it can resolve a name.</summary>
    public async Task EnableSystemAsync(CancellationToken ct)
    {
        if (Endpoint?.Port != 53) throw new NexusException("The local DNS proxy is not running on port 53.");
        if ((await ResolveAsync("example.com", ct).ConfigureAwait(false)).Count == 0)
            throw new NexusException("Private DNS was not turned on because no DNS provider could be reached. Your DNS settings were not changed.");
        system.UseLocalProxy(_v6);
        _enabledAt = _systemEnabled ? _enabledAt : time.GetUtcNow();
        _systemEnabled = true;
    }

    /// <summary>The host restores the original servers through the journal, then calls this.</summary>
    DateTimeOffset _enabledAt;
    public void SystemRestored() => _systemEnabled = false;

    void OnNetworkChanged(object? sender, EventArgs e) => (_debounce ??= new Timer(_ =>
    {
        try
        {
            Configure(_settings);
            _pool.ResetConnections();
            if (_systemEnabled) system.UseLocalProxy(_v6);
        }
        catch (Exception ex) { log.LogError(ex, "DNS refresh after a network change failed"); }
    })).Change(1500, Timeout.Infinite);

    async Task UdpLoop(Socket s, CancellationToken ct)
    {
        var any = new IPEndPoint(s.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        var buf = new byte[4096];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await s.ReceiveFromAsync(buf, SocketFlags.None, any, ct).ConfigureAwait(false);
                var query = buf[..r.ReceivedBytes];
                if (!_limit.Wait(0, ct)) continue; // Overloaded: dropping is what a UDP client expects and retries.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (answer, max) = await HandleAsync(query, ct).ConfigureAwait(false);
                        if (answer.Length > max) answer = DnsMessage.BuildReply(query, DnsRcode.NoError, truncated: true);
                        await s.SendToAsync(answer, SocketFlags.None, r.RemoteEndPoint, ct).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }
                    finally { _limit.Release(); }
                }, ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { }
        }
    }

    async Task TcpLoop(Socket listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket c;
            try { c = await listener.AcceptAsync(ct).ConfigureAwait(false); }
            catch (Exception e) when (ct.IsCancellationRequested || e is ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            _ = Task.Run(async () =>
            {
                using var stream = new NetworkStream(c, ownsSocket: true);
                try
                {
                    while (true)
                    {
                        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        idle.CancelAfter(TimeSpan.FromSeconds(10));
                        if (await DnsStream.ReadAsync(stream, idle.Token).ConfigureAwait(false) is not { } q) return;
                        var (answer, _) = await HandleAsync(q, ct).ConfigureAwait(false);
                        await stream.WriteAsync(DnsStream.Frame(answer), ct).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
            }, ct);
        }
    }

    /// <summary>Answers one query. Always returns a valid reply, never throws for bad input.</summary>
    public async Task<(byte[] Answer, int MaxUdp)> HandleAsync(byte[] query, CancellationToken ct)
    {
        DnsMessage m;
        try { m = DnsMessage.Parse(query); }
        catch (FormatException) { return (query.Length < 12 ? new byte[12] : DnsMessage.BuildReply(query, DnsRcode.FormErr), 512); }
        if (m.IsResponse) return (DnsMessage.BuildReply(query, DnsRcode.FormErr), 512);
        Interlocked.Increment(ref _queries);
        var q = m.Question;

        string? list = null;
        if (IsRuleBlocked(q.Name) || (list = ListOf(q.Name)) is not null)
        {
            Interlocked.Increment(ref _blockedCount);
            Report(q, "BLOCKED", null, list, null, false);
            if (list is not null) ListBlocked?.Invoke(q.Name, list);
            return (DnsMessage.BuildReply(query, DnsRcode.NxDomain), m.UdpPayloadSize);
        }
        var cached = _cache.Get(q, m.Id);
        if (cached is { Stale: false })
        {
            Interlocked.Increment(ref _hits);
            Report(q, "OK", cached.Response, "cache", 0, true);
            return (cached.Response, m.UdpPayloadSize);
        }
        try
        {
            // Identical simultaneous questions share one upstream query.
            var key = DnsCache.Key(q);
            var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<byte[]>>(() => UpstreamAsync(query, q, ct)));
            byte[] answer;
            try
            {
                answer = cached is null ? await lazy.Value.ConfigureAwait(false)
                    : await lazy.Value.WaitAsync(TimeSpan.FromSeconds(1.8), ct).ConfigureAwait(false);
            }
            finally { if (lazy.Value.IsCompleted) _inflight.TryRemove(new(key, lazy)); else _ = lazy.Value.ContinueWith(_ => _inflight.TryRemove(new(key, lazy)), TaskScheduler.Default); }
            return (DnsMessage.Reissue(answer, [], m.Id, 0), m.UdpPayloadSize);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is NexusException or TimeoutException or FormatException)
        {
            if (cached is not null) { Report(q, "OK", cached.Response, "cache (expired)", 0, true); return (cached.Response, m.UdpPayloadSize); }
            Report(q, "SERVFAIL", null, null, null, false);
            return (DnsMessage.BuildReply(query, DnsRcode.ServFail), m.UdpPayloadSize);
        }
    }

    async Task<byte[]> UpstreamAsync(byte[] query, DnsQuestion q, CancellationToken ct)
    {
        if (IsLocalName(q.Name))
        {
            // Private names never go to public resolvers: they cannot answer, and it would reveal internal host names.
            if (_networkResolver is not { } net) return DnsMessage.BuildReply(query, DnsRcode.NxDomain);
            var (local, ms) = await _pool.MeasureAsync(net, query, ct).ConfigureAwait(false);
            return Accept(local, q, net.Name, ms);
        }
        var a = await _pool.QueryAsync(query, OverrideFor(q.Name), ct).ConfigureAwait(false);
        if (a.Fallback != _wasFallback)
        {
            _wasFallback = a.Fallback;
            if (a.Fallback) notifier.Publish(NotificationKind.DnsFallback, "DNS provider changed", $"The preferred provider is not answering. Using {a.Resolver.Name}.", a.Resolver.Id);
        }
        return Accept(a.Response, q, a.Resolver.Name, a.Ms);
    }

    byte[] Accept(byte[] answer, DnsQuestion q, string resolver, double ms)
    {
        var m = DnsMessage.Parse(answer);
        if (m.Question.Name != q.Name || m.Question.Type != q.Type) throw new FormatException("The DNS answer is for another question.");
        _cache.Put(answer, m);
        domains.Learn(q.Name, m.Addresses);
        _latency = _latency is { } l ? l * 0.9 + ms * 0.1 : ms;
        Report(q, m.Rcode switch { DnsRcode.NoError => m.Answers.Count > 0 ? "OK" : "NODATA", DnsRcode.NxDomain => "NXDOMAIN", var r => r.ToString().ToUpperInvariant() }, answer, resolver, ms, false);
        return answer;
    }

    void Report(DnsQuestion q, string status, byte[]? response, string? resolver, double? ms, bool cache)
    {
        if (QueryServed is not { } h) return;
        string? answers = null;
        if (response is not null) { var ips = DnsMessage.Parse(response).Addresses; if (ips.Count > 0) answers = string.Join(", ", ips); }
        h(new DnsQueryRecord { At = time.GetUtcNow(), Name = q.Name, Type = q.TypeName, Status = status, Answers = answers, Source = "nexus", Resolver = resolver, LatencyMs = ms, FromCache = cache });
    }

    public bool IsLocalName(string name) => !name.Contains('.') || LocalZones.Concat(_suffixes).Any(z => DomainPattern.Matches(z, name)) || IsPrivate172(name);
    static bool IsPrivate172(string n) => n.EndsWith(".172.in-addr.arpa", StringComparison.Ordinal) && n.Split('.') is { Length: >= 5 } p && int.TryParse(p[^4], out var o) && o is >= 16 and < 32;

    string? OverrideFor(string name)
    {
        foreach (var (d, r) in _overrides) if (DomainPattern.Matches(d, name)) return r;
        return null;
    }

    public void SetOverrides(IReadOnlyDictionary<string, string> map) { _overrides = map; _cache.Clear(); }
    public void SetBlockedDomains(IReadOnlyList<string> patterns) => _blocked = patterns;
    /// <summary>Name of the blocklist that contains a host. Local names are never looked up in it.</summary>
    public Func<string, string?>? Blocklist { get; set; }
    public event Action<string, string>? ListBlocked;
    string? ListOf(string host) => Blocklist is { } f && !IsLocalName(host) ? f(host) : null;
    public bool IsBlocked(string host) => IsRuleBlocked(host) || ListOf(host) is not null;
    bool IsRuleBlocked(string host) { foreach (var p in _blocked) if (DomainPattern.Matches(p, host)) return true; return false; }
    public void FlushCache() { _cache.Clear(); system.FlushCache(); }
    public void ResetConnections() => _pool.ResetConnections();

    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return [literal];
        async Task<IReadOnlyList<IPAddress>> One(DnsType t)
        {
            var (a, _) = await HandleAsync(DnsMessage.BuildQuery(host, t), ct).ConfigureAwait(false);
            return DnsMessage.Parse(a).Addresses;
        }
        var v4 = One(DnsType.A);
        var v6 = One(DnsType.AAAA);
        return [.. await v4.ConfigureAwait(false), .. await v6.ConfigureAwait(false)];
    }

    /// <summary>Asks the network's own DNS and every enabled encrypted resolver the same question.</summary>
    public async Task<IReadOnlyList<DnsAnswerInfo>> CompareAsync(string host, CancellationToken ct)
    {
        var list = _pool.Ordered.Where(r => r.Kind != ResolverKind.Plain).ToList();
        if (_networkResolver is { } net) list.Insert(0, net);
        return await Task.WhenAll(list.Select(async r =>
        {
            bool enc = r.Kind != ResolverKind.Plain;
            try
            {
                var (a, ms) = await _pool.MeasureAsync(r, DnsMessage.BuildQuery(host, DnsType.A), ct).ConfigureAwait(false);
                var m = DnsMessage.Parse(a);
                return new DnsAnswerInfo(r.Id, enc, Outcome(m), m.Addresses.Select(x => x.ToString()).ToList(), ms, null);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                return new DnsAnswerInfo(r.Id, enc, e is OperationCanceledException ? DnsOutcome.Timeout : DnsOutcome.ServerFailure, [], 0, e.GetBaseException().Message);
            }
        })).ConfigureAwait(false);
    }

    public static DnsOutcome Outcome(DnsMessage m)
    {
        if (m.Rcode == DnsRcode.NxDomain) return DnsOutcome.NxDomain;
        if (m.Rcode != DnsRcode.NoError) return DnsOutcome.ServerFailure;
        if (m.Addresses.Count == 0) return DnsOutcome.NoAddress;
        return m.Addresses.All(IsSinkhole) ? DnsOutcome.Sinkhole : DnsOutcome.Answered;
    }

    /// <summary>Addresses that no public website uses; resolvers return them to block a name.</summary>
    static bool IsSinkhole(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] is 0 or 10 or 127 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 169 && b[1] == 254));
    }

    public async Task CheckHealthAsync(CancellationToken ct)
    {
        var q = DnsMessage.BuildQuery("example.com", DnsType.A);
        await Task.WhenAll(_pool.Ordered.Select(async r => { try { await _pool.MeasureAsync(r, q, ct).ConfigureAwait(false); } catch (Exception) when (!ct.IsCancellationRequested) { } })).ConfigureAwait(false);
    }

    /// <summary>Programs that sent unencrypted queries although Private DNS is on. Queries from before it was turned on are not leaks.</summary>
    IEnumerable<ConnectionInfo> LeakFlows() => PlainDnsFlows().Where(f => !_systemEnabled || f.FirstSeen > _enabledAt.AddSeconds(3));
    public bool LeakSeen => _systemEnabled && LeakFlows().Any();

    public async Task<LeakReport> TestLeaksAsync(CancellationToken ct)
    {
        var findings = new List<string>();
        bool leak = false;
        var plain = system.CurrentServers().Where(a => !IPAddress.IsLoopback(a)).ToList();
        if (plain.Count > 0) { leak = true; findings.Add($"Windows sends DNS queries unencrypted to {string.Join(", ", plain)}."); }
        else findings.Add("Windows sends all DNS queries to the NEXUS proxy on this PC.");
        foreach (var g in LeakFlows().GroupBy(f => (f.ProcessName, f.RemoteAddress)).Take(10))
        {
            leak = true;
            findings.Add($"{g.Key.ProcessName} recently used unencrypted DNS at {g.Key.RemoteAddress}.");
        }
        try
        {
            // Google's authoritative server echoes the address of whichever resolver asks it.
            var a = await _pool.QueryAsync(DnsMessage.BuildQuery("o-o.myaddr.l.google.com", DnsType.TXT), null, ct).ConfigureAwait(false);
            var exit = DnsMessage.Parse(a.Response).Answers.FirstOrDefault(r => r.Type == (ushort)DnsType.TXT)?.Text;
            findings.Add($"Active provider: {a.Resolver.Name}. Websites see DNS queries coming from {exit ?? "an unknown address"}.");
            if (a.Resolver.Kind == ResolverKind.Plain) { leak = true; findings.Add("The active provider is not encrypted."); }
        }
        catch (NexusException) { findings.Add("No configured DNS provider could be reached for the exit test."); }
        return new LeakReport { At = time.GetUtcNow(), DnsLeak = leak, Findings = findings };
    }

    public DnsStatus Status
    {
        get
        {
            var resolvers = _pool.Status();
            var cur = resolvers.FirstOrDefault(r => r.Current);
            var servers = system.CurrentServers();
            return new DnsStatus
            {
                ProxyRunning = Endpoint is not null, SystemUsesProxy = servers.Count > 0 && servers.All(IPAddress.IsLoopback),
                CurrentResolver = _systemEnabled ? cur?.Name : null, Encrypted = _systemEnabled ? cur is null ? null : cur.Kind != ResolverKind.Plain : false,
                SystemServers = servers.Select(s => s.ToString()).ToList(), Queries = _queries, CacheHits = _hits, Blocked = _blockedCount,
                AverageLatencyMs = _latency, Error = _error, Resolvers = resolvers,
            };
        }
    }

    public void Dispose() => Stop();
}
