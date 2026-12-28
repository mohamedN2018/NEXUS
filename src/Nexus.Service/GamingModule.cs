using System.Net;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Gaming;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;

namespace Nexus.Service;

/// <summary>Notices a running game, measures its connection, and asks Traffic Management to hold other programs back.</summary>
public sealed class GamingModule(NexusCore core, TrafficModule traffic, TunnelManager tunnel, MonitoringEngine monitor, IDnsService dns, IRepository repo, TimeProvider time, ILogger<GamingModule> log) : IServiceModule
{
    const string SettingsKind = "gaming", ChoiceKind = "game", SessionKind = "game-session", LabKind = "route-lab";
    const int MaxPoints = 300;
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    sealed class Session
    {
        public required Game Game;
        public required DateTimeOffset Start;
        public DateTimeOffset LastSeen, NextProbe;
        public HashSet<int> Pids = [];
        public readonly ServerFinder Finder = new();
        public readonly Dictionary<(TransportProtocol, IPEndPoint, IPEndPoint), long> Bytes = [];
        public GameFlow? Server;
        public (IPEndPoint Local, IPEndPoint Remote, TcpPath Path)? Tcp;
        public LatencySource Source;
        public string? Note;
        public int Unanswered;
        /// <summary>Samples of the server in use, and of the one that was used longest.</summary>
        public List<LatencySample> Points = [], Longest = [];
        public LatencySource LongestSource;
        public readonly List<LatencySample> Router = [];
        public long Total;
        public bool Reduced;
    }

    readonly object _gate = new();
    readonly GameCatalog _catalog = new();
    readonly ProcessResolver _processes = new();
    readonly Dictionary<string, Game?> _matches = new(StringComparer.OrdinalIgnoreCase);
    GamingSettings _settings = new();
    volatile Session? _session;
    DateTimeOffset _nextLook, _nextScan;
    string _applied = "";
    int _probing, _lab;
    LabState _labState = new();

    /// <summary>For tests: sees processes and files without starting a real game.</summary>
    internal Func<IEnumerable<(int Pid, string? Path)>>? Processes { get; set; }
    public (Game Game, GamingProfile Profile, DateTimeOffset Start)? Current => _session is { } s ? (s.Game, ProfileOf(s.Game), s.Start) : null;

    public void Register(IpcMethods m)
    {
        m.Read("gaming", Status);
        m.ReadArg<GameHistoryRequest>("gaming.history", r => repo.QueryRecords<GameSession>(SessionKind, time.GetUtcNow().AddDays(-Math.Clamp(r.Days, 1, 365)), 500));
        m.Do<GamingSettings>("gaming.settings", s => { lock (_gate) { _settings = s; repo.Upsert(SettingsKind, "current", s); } repo.AddAudit("Gaming", "Settings changed"); Refresh(); });
        m.Do<GameChoice>("gaming.choice", Choose);
        m.Act("gaming.rescan", async ct => { await Task.Run(Rescan, ct); return null; });
        m.Act<LabRequest>("gaming.lab", async (r, ct) => await RunLabAsync(r, ct));
    }

    public Task StartAsync(CancellationToken ct)
    {
        core.RunningGame = () => _session?.Game.Name;
        if (repo.LoadAll<GamingSettings>(SettingsKind).FirstOrDefault() is { } s) _settings = s;
        _catalog.Choices = repo.LoadAll<GameChoice>(ChoiceKind);
        if (repo.QueryRecords<LabReport>(LabKind, time.GetUtcNow().AddDays(-365), 1).FirstOrDefault() is { } last) _labState = new() { Last = last };
        return Task.CompletedTask;
    }

    void Rescan() { _catalog.Rescan(); lock (_gate) _matches.Clear(); }
    void Refresh() { lock (_gate) _matches.Clear(); _nextLook = default; _applied = ""; }

    void Choose(GameChoice c)
    {
        if (c.Validate() is { } err) throw new NexusException(err);
        if (c.Manual && !c.Ignored && !File.Exists(c.Path) && !Directory.Exists(c.Path)) throw new NexusException("The application file was not found.");
        c = c with { Path = c.Path.TrimEnd('\\') };
        lock (_gate)
        {
            var rest = _catalog.Choices.Where(x => !x.Path.Equals(c.Path, StringComparison.OrdinalIgnoreCase)).ToList();
            if (rest.Count >= 1000) throw new NexusException("At most 1000 games are supported.");
            // A choice that says nothing is no choice. Removing a game that the user added also ends here.
            bool empty = c is { Ignored: false, Manual: false, Profile: null, Name: null };
            _catalog.Choices = empty ? rest : [.. rest, c];
            var id = c.Path.ToLowerInvariant();
            if (empty) repo.Delete(ChoiceKind, id); else repo.Upsert(ChoiceKind, id, c);
        }
        repo.AddAudit("Gaming", $"{System.IO.Path.GetFileName(c.Path)}: {(c.Ignored ? "not a game" : c.Profile?.ToString() ?? "saved")}");
        Refresh();
    }

    GamingProfile ProfileOf(Game g) => _catalog.ChoiceFor(g)?.Profile ?? (GameCatalog.IsCloud(g.Path) ? GamingProfile.Cloud : _settings.Profile);

    // ---- Detection -------------------------------------------------------------------------------------------------

    IEnumerable<(int, string?)> Running()
    {
        var ids = GameCatalog.ProcessIds();
        _processes.Retain([.. ids]);
        return ids.Select(p => (p, _processes.Resolve(p).Path));
    }

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now >= _nextScan) { _nextScan = now.AddMinutes(15); if (_settings.Detect && Processes is null) _ = Task.Run(() => { try { Rescan(); } catch (Exception e) { log.LogWarning("Game libraries could not be read: {Reason}", e.Message); } }, ct); }
        if (now < _nextLook) return Task.CompletedTask;
        _nextLook = now.AddSeconds(2);
        Look(now);
        if (_session is { } s)
        {
            Follow(s);
            if (_settings.Measure && now >= s.NextProbe && Interlocked.Exchange(ref _probing, 1) == 0)
            {
                s.NextProbe = now.AddSeconds(GamingPlan.For(ProfileOf(s.Game)).MeasureSeconds);
                _ = Task.Run(async () => { try { await MeasureAsync(s).ConfigureAwait(false); } catch (Exception e) { log.LogWarning("Game measurement failed: {Reason}", e.Message); } finally { Volatile.Write(ref _probing, 0); } }, CancellationToken.None);
            }
        }
        Apply();
        return Task.CompletedTask;
    }

    void Look(DateTimeOffset now)
    {
        if (!_settings.Detect) { if (_session is { } off) End(off, now); return; }
        var games = new Dictionary<string, (Game Game, HashSet<int> Pids)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, path) in Processes?.Invoke() ?? Running())
        {
            if (path is null) continue;
            Game? g;
            lock (_gate) if (!_matches.TryGetValue(path, out g)) { if (_matches.Count > 5000) _matches.Clear(); _matches[path] = g = _catalog.Find(path); }
            if (g is null) continue;
            if (!games.TryGetValue(g.Path, out var x)) games[g.Path] = x = (g, []);
            x.Pids.Add(pid);
        }
        if (_session is { } s)
        {
            if (games.TryGetValue(s.Game.Path, out var same)) { (s.Pids, s.LastSeen) = (same.Pids, now); return; }
            // Many games close and open again between their launcher and the match.
            if (now - s.LastSeen < Grace && games.Count == 0) { s.Pids = []; return; }
            End(s, now);
        }
        if (games.Count == 0) return;
        var (game, pids) = games.Values.OrderByDescending(x => monitor.FlowsOf(x.Pids).Sum(f => f.Bytes)).First();
        _session = new Session { Game = game, Start = now, LastSeen = now, Pids = pids };
        log.LogInformation("Game started: {Game}", game.Name);
    }

    void End(Session s, DateTimeOffset now)
    {
        _session = null;
        var profile = ProfileOf(s.Game);
        log.LogInformation("Game ended: {Game}", s.Game.Name);
        if (s.LastSeen - s.Start < TimeSpan.FromMinutes(1)) return; // Started and closed at once.
        var points = s.Points.Count >= s.Longest.Count ? s.Points : s.Longest;
        var busy = points.Where(p => p.Busy).ToList();
        var source = !points.Any(p => p.Ms is not null) ? LatencySource.None : ReferenceEquals(points, s.Points) ? s.Source : s.LongestSource;
        repo.AddRecord(SessionKind, now, new GameSession
        {
            Game = s.Game.Name, Path = s.Game.Path, Profile = profile, Start = s.Start, End = s.LastSeen, Source = source,
            Latency = LatencyStats.From(points, source != LatencySource.Connection), Busy = busy.Count >= LatencyStats.MinForLoss ? LatencyStats.From(busy) : null, Bytes = s.Total, BackgroundReduced = s.Reduced,
        });
    }

    /// <summary>Counts the game's traffic and picks its server.</summary>
    void Follow(Session s)
    {
        var flows = new List<GameFlow>();
        var alive = new HashSet<(TransportProtocol, IPEndPoint, IPEndPoint)>();
        foreach (var f in monitor.FlowsOf(s.Pids))
        {
            var k = (f.Protocol, f.Local, f.Remote);
            alive.Add(k);
            long delta = Math.Max(0, f.Bytes - s.Bytes.GetValueOrDefault(k));
            s.Bytes[k] = f.Bytes;
            s.Total += delta;
            flows.Add(new(f.Protocol, f.Local, f.Remote, delta));
        }
        foreach (var k in s.Bytes.Keys.Where(k => !alive.Contains(k)).ToList()) s.Bytes.Remove(k);
        s.Server = s.Finder.Update(flows);
    }

    // ---- Measurement -----------------------------------------------------------------------------------------------

    async Task MeasureAsync(Session s)
    {
        var now = time.GetUtcNow();
        bool busy = core.LineBusy == true;
        if (tunnel.Router is { } router)
        {
            var (_, own) = tunnel.ProbeSource(IEgress.Direct);
            var ms = await Icmp.PingAsync(router, own, 800).ConfigureAwait(false);
            lock (s) Add(s.Router, new(now, ms, busy));
        }
        if (s.Server is not { } server) { lock (s) { s.Note = monitor.HasEtw ? "No game traffic seen yet." : monitor.EtwError; } return; }
        IPEndPoint remote = server.Remote;
        lock (s) if (_lastServer is null || !_lastServer.Equals(remote.Address))
            {
                // Figures of two servers must not be mixed.
                if (s.Points.Count > s.Longest.Count) (s.Longest, s.LongestSource) = (s.Points, s.Source);
                (s.Points, s.Tcp, s.Unanswered, s.Source, s.Note) = ([], null, 0, LatencySource.None, null);
                _lastServer = remote.Address;
            }
        if (server.Protocol == TransportProtocol.Tcp && Connection(server) is { } c && TcpRtt.Read(c.Local, c.Remote) is { } path)
        {
            var before = s.Tcp;
            s.Tcp = (c.Local, c.Remote, path);
            if (before is { } b && b.Local.Equals(c.Local) && path.RttSince(b.Path) is { } rtt) lock (s) { (s.Source, s.Note) = (LatencySource.Connection, null); Add(s.Points, new(now, rtt, busy)); }
            return;
        }
        var (possible, source) = tunnel.ProbeSource(s.Game.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Game.Path : _processes.Resolve(s.Pids.FirstOrDefault()).Path);
        if (!possible) { lock (s) s.Note = "The game uses a proxy, which cannot carry pings."; return; }
        if (s.Unanswered >= 10 && s.Unanswered++ % 20 != 0) return; // Asks a silent server only now and then.
        var ping = await Icmp.PingAsync(remote.Address, source).ConfigureAwait(false);
        lock (s)
        {
            bool answered = ping is not null || s.Points.Any(p => p.Ms is not null);
            if (!answered) { s.Unanswered++; if (s.Unanswered >= 5) s.Note = "This server does not answer pings, so its latency cannot be measured from outside the game."; return; }
            (s.Source, s.Note, s.Unanswered) = (LatencySource.Ping, null, 0);
            Add(s.Points, new(now, ping, busy));
        }
    }
    IPAddress? _lastServer;

    static void Add(List<LatencySample> list, LatencySample x) { list.Add(x); if (list.Count > 20_000) list.RemoveRange(0, 1000); }

    /// <summary>With the packet engine in between, the game talks to NEXUS on this PC. The real distance is that of the connection NEXUS opened for it.</summary>
    (IPEndPoint Local, IPEndPoint Remote)? Connection(GameFlow f)
    {
        if (!tunnel.EngineRunning) return (f.Local, f.Remote);
        var own = IpHelper.TcpSockets().FirstOrDefault(r => r.Key.Pid == Environment.ProcessId && r.State == "Established" && r.Key.RemotePort == f.Remote.Port && FlowKey.ToAddress(r.Key.Remote).Equals(f.Remote.Address));
        return own.Key.Pid == 0 ? null : (new(FlowKey.ToAddress(own.Key.Local), own.Key.LocalPort), f.Remote);
    }

    // ---- Traffic ---------------------------------------------------------------------------------------------------

    void Apply()
    {
        IReadOnlyList<TrafficPolicy> next = [];
        if (_session is { } s && _settings.ReduceBackground)
            next = GamingPolicies.Build(s.Game, ProfileOf(s.Game), core.Settings.LinkDownBps, core.Settings.LinkUpBps, monitor.Applications().Where(a => a.ActiveConnections > 0).Select(a => a.ExecutablePath).OfType<string>(), s.Start);
        if (_session is { } x && next.Count > 0 && Reducing) x.Reduced = true;
        var key = string.Join('|', next.Select(p => $"{p.Target}>{p.Path}>{p.DownBps}>{p.UpBps}>{string.Join(';', p.Except)}"));
        if (key == _applied) return;
        _applied = key;
        traffic.SetSource(PolicySource.Gaming, next);
    }

    bool Reducing => traffic.Enforcing && core.Settings is { LinkDownBps: not null } or { LinkUpBps: not null };

    string? WhyNotReducing() => !_settings.ReduceBackground ? null
        : !core.Settings.TrafficControl ? "Traffic Management is off. Turn it on before the next game; turning it on now would cut the connection."
        : !traffic.Enforcing ? core.PendingReason ?? "Traffic Management is not working right now."
        : !Reducing ? "Enter the speed of your line under Traffic Management first." : null;

    // ---- Route lab -------------------------------------------------------------------------------------------------

    async Task<LabReport> RunLabAsync(LabRequest r, CancellationToken ct)
    {
        if (r.LoadBytes is < 0 or > 200_000_000) throw new NexusException("Choose a download size up to 200 MB.");
        if (_session is not null && r.LoadBytes > 0) throw new NexusException("A game is running. The test download would disturb it, so close the game first.");
        if (Interlocked.Exchange(ref _lab, 1) == 1) throw new NexusException("A comparison is already running.");
        try
        {
            bool fromGame = string.IsNullOrWhiteSpace(r.Target) && _lastServer is not null;
            IPAddress target;
            if (!string.IsNullOrWhiteSpace(r.Target))
            {
                if (!IPAddress.TryParse(r.Target.Trim(), out target!))
                {
                    if (!DomainPattern.TryNormalizeHost(r.Target.Trim(), out var host)) throw new NexusException("Enter an IP address or a host name.");
                    target = (await dns.ResolveAsync(host, ct)).FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? throw new NexusException("This name has no IPv4 address.");
                }
                if (target.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) throw new NexusException("Only IPv4 addresses can be compared.");
            }
            else target = fromGame && _lastServer!.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && await Icmp.PingAsync(_lastServer, tunnel.ProbeSource(IEgress.Direct).Source) is not null ? _lastServer : IPAddress.Parse("1.1.1.1");
            fromGame &= target.Equals(_lastServer);

            var vpn = (r.ProfileId ?? core.Settings.ActiveProfileId) is { } id ? core.Profiles.FirstOrDefault(p => p.Id == id) : null;
            var s = core.Settings;
            // The share that other programs would get while playing. This is what QoS means in this test.
            double part = GamingPlan.For(_settings.Profile).BackgroundDown ?? 0.9;
            Func<int, CancellationToken, ValueTask>? pace = null;
            if (s.LinkDownBps is { } link)
            {
                var shaper = new BandwidthShaper(time);
                shaper.Update([new TrafficPolicy { Name = "Route lab", Target = TrafficTarget.Device, DownBps = Math.Max(GamingPolicies.MinShareBps, (long)(link * part)) }], null, null);
                var flow = shaper.For(null);
                var one = new SemaphoreSlim(1);
                pace = async (n, c) => { await one.WaitAsync(c); try { await flow.PassAsync(FlowDirection.Down, n, c); } finally { one.Release(); } };
            }
            string? noQos = r.LoadBytes == 0 ? "QoS makes a difference only during a download." : pace is null ? "Enter the speed of your line under Traffic Management first." : null;
            var direct = tunnel.ProbeSource(IEgress.Direct);
            var via = vpn is null ? (false, null) : tunnel.ProbeSource(vpn.Id);
            string? noVpn = vpn is null ? "No VPN profile." : vpn.Kind != ProfileKind.WireGuard ? "Only WireGuard can be compared, because a proxy cannot carry pings." : !via.Possible ? "This VPN is not connected. Connect it first." : null;
            if (noVpn is null && via.Source is null) noVpn = "This VPN is not connected. Connect it first.";
            LabCase[] cases =
            [
                new(RouteCase.Direct, IEgress.Direct, direct.Source, null, direct.Possible ? null : "The direct route is not available."),
                new(RouteCase.DirectQos, IEgress.Direct, direct.Source, pace, direct.Possible ? noQos : "The direct route is not available."),
                new(RouteCase.Vpn, vpn?.Id ?? default, via.Source, null, noVpn),
                new(RouteCase.VpnQos, vpn?.Id ?? default, via.Source, pace, noVpn ?? noQos),
            ];
            var lab = new RouteLab(tunnel, dns.ResolveAsync);
            lab.Step += (c, load) => _labState = _labState with { Running = true, Case = c, UnderLoad = load };
            _labState = _labState with { Running = true };
            var results = await lab.RunAsync(target, cases, r.LoadBytes, ct);
            var (best, text) = RouteVerdict.Compare(results);
            var report = new LabReport(time.GetUtcNow(), target.ToString(), fromGame, vpn?.Name, results, best, text);
            repo.AddRecord(LabKind, report.At, report);
            repo.AddAudit("Route lab", $"{target}: {(best?.ToString() ?? "no clear difference")}");
            _labState = new() { Last = report };
            return report;
        }
        finally { _labState = _labState with { Running = false, Case = null, UnderLoad = false }; Volatile.Write(ref _lab, 0); }
    }

    // ---- Status ----------------------------------------------------------------------------------------------------

    public void OnTunnelChanged() => _applied = "";
    public void Stop() { if (_session is { } s) End(s, time.GetUtcNow()); }

    public IEnumerable<FeatureStatus> Features()
    {
        yield return !_settings.Detect ? new("gaming", FeatureState.Off) : _session is null ? new("gaming", FeatureState.Ready) : new("gaming", FeatureState.Active);
    }

    /// <summary>Latency of the running game, for the automation rules.</summary>
    public LatencyStats? CurrentLatency(TimeSpan window)
    {
        if (_session is not { } s) return null;
        var since = time.GetUtcNow() - window;
        lock (s) return LatencyStats.From([.. s.Points.Where(p => p.At >= since)], s.Source != LatencySource.Connection);
    }

    public LabReport? LastLab => _labState.Last;

    public GamingStatus Status()
    {
        var games = _catalog.Games;
        var s = _session;
        var rows = games.Concat(s is not null && !games.Any(g => Same(g, s.Game)) ? [s.Game] : [])
            .Select(g => new GameRow(g, _catalog.ChoiceFor(g)?.Profile, _catalog.ChoiceFor(g)?.Ignored == true, s is not null && Same(g, s.Game))).ToList();
        // Programs from the list of known names that the user has changed something about.
        rows.AddRange(_catalog.Choices.Where(c => !rows.Any(r => r.Game.Path.Equals(c.Path, StringComparison.OrdinalIgnoreCase))).Select(c => new GameRow(new Game(c.Path, c.Name ?? System.IO.Path.GetFileNameWithoutExtension(c.Path), GameSource.KnownList), c.Profile, c.Ignored, false)));
        ActiveGame? active = null;
        if (s is not null)
            lock (s)
            {
                var profile = ProfileOf(s.Game);
                var limit = traffic.Policies.FirstOrDefault(p => p is { Source: PolicySource.Gaming, Target: TrafficTarget.Background });
                bool reduced = limit is not null && Reducing;
                active = new ActiveGame
                {
                    Game = s.Game, Profile = profile, Since = s.Start, Server = s.Server?.Remote.ToString(), Protocol = s.Server?.Protocol, Source = s.Source, Note = _settings.Measure ? s.Note : null,
                    Latency = LatencyStats.From(s.Points, s.Source != LatencySource.Connection), Router = LatencyStats.From(s.Router), Points = [.. s.Points.TakeLast(MaxPoints)], RouterPoints = [.. s.Router.TakeLast(MaxPoints)],
                    BackgroundReduced = reduced, BackgroundDownBps = reduced ? limit!.DownBps : null, BackgroundUpBps = reduced ? limit!.UpBps : null, BackgroundNote = WhyNotReducing(),
                };
            }
        return new GamingStatus { Settings = _settings, Active = active, Games = rows, Lab = _labState };
        static bool Same(Game a, Game b) => a.Path.Equals(b.Path, StringComparison.OrdinalIgnoreCase);
    }
}
