using System.Net;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Monitoring;

public readonly record struct AdapterRate(uint Index, string Name, double DownBps, double UpBps)
{
    public static AdapterRate Of(in InterfaceCounters i, ulong down, ulong up, double seconds) => seconds > 0.05 ? new(i.Index, i.Alias, down * 8 / seconds, up * 8 / seconds) : new(i.Index, i.Alias, 0, 0);
}

/// <summary>
/// Joins the Windows socket tables (who is connected) with ETW byte counts (how much was transferred).
/// Driven by <see cref="Tick"/>, so tests can run it without timers.
/// </summary>
public sealed class MonitoringEngine(DomainMap domains, INotifier notifier, TimeProvider time, ILogger<MonitoringEngine> log) : IDisposable
{
    sealed class Flow
    {
        public required FlowKey Key;
        public required ProcessIdentity Process;
        public string State = "Active";
        public DateTimeOffset First, Last;
        public long Sent, Received, LastSent, LastReceived;
        public double Up, Down;
        public bool InTable;
        /// <summary>Remote end is on the internet, not on the local network.</summary>
        public bool Internet;
    }

    sealed class App
    {
        public required string Key, Name;
        public string? Path;
        public long Sent, Received, LastSent, LastReceived;
        public double Up, Down;
        public long NetSent, NetReceived, StoredSent, StoredReceived;
        public int Active;
        public DateTimeOffset First, Last;
    }

    static readonly TimeSpan UdpIdle = TimeSpan.FromSeconds(60);
    const int MaxFlows = 20_000, MaxApps = 2_000, MaxPendingHistory = 20_000;

    readonly object _gate = new();
    readonly Dictionary<FlowKey, Flow> _flows = [];
    readonly Dictionary<string, App> _apps = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    readonly List<ConnectionInfo> _closed = [];
    readonly List<DnsQueryRecord> _dns = [];
    readonly List<KnownApp> _newApps = [];
    readonly Queue<ThroughputSample> _samples = new();
    readonly ProcessResolver _processes = new();
    EtwNetworkTrace? _trace;
    HashSet<UInt128> _localAddresses = [];
    int? _relayPid;
    HashSet<(UInt128, ushort)> _carriers = [];
    Dictionary<uint, (ulong In, ulong Out)> _interfaces = [];
    IReadOnlyList<AdapterRate> _adapters = [];
    DateTimeOffset _lastTick, _lastInterfaceScan;
    long _segments, _retransmits, _lastSegments, _lastRetransmits;

    public string TraceSession { get; init; } = EtwNetworkTrace.DefaultSession;
    public bool HasEtw => _trace is not null && !_silent;
    public string? EtwError { get; private set; }
    /// <summary>The speed of every hardware adapter that is up.</summary>
    public IReadOnlyList<AdapterRate> Adapters => _adapters;
    public double DownloadBps { get; private set; }
    public double UploadBps { get; private set; }
    public long TotalDownloaded { get; private set; }
    public long TotalUploaded { get; private set; }
    /// <summary>TCP segments resent as a share of segments sent: the best packet-loss signal visible without probing.</summary>
    public double? RetransmitPercent { get; private set; }
    /// <summary>While true, applications are remembered silently, so first start does not raise dozens of alerts.</summary>
    public bool Learning { get; set; } = true;
    public bool NotifyNewApps { get; set; } = true;
    public Func<string, (AppAccess Access, DateTimeOffset? Until)> AccessLookup { get; set; } = _ => (AppAccess.Allowed, null);

    public void Start(IEnumerable<KnownApp> known)
    {
        foreach (var k in known) _known.Add(k.Key);
        StartTrace();
    }

    void StartTrace()
    {
        try { if (EtwNetworkTrace.StopLeftBehind(TraceSession) is { Count: > 0 } old) log.LogInformation("Ended {Count} traces that were left behind", old.Count); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogInformation("Old traces were not looked for: {Reason}", e.Message); }
        var trace = new EtwNetworkTrace(OnFlow, OnDns, TraceSession, OnProcessStart);
        try { trace.Start(); _trace = trace; EtwError = null; }
        catch (System.ComponentModel.Win32Exception ex)
        {
            EtwError = ex.NativeErrorCode == 5 ? "Per-application traffic needs the NEXUS service to run with administrator rights." : ex.Message;
            log.LogWarning("ETW unavailable: {Reason}", ex.Message);
        }
    }

    /// <summary>
    /// A trace can be deaf without any error. Traffic on the adapters while not one event arrives shows it. It is then started again,
    /// and if that does not help, the figures are missing instead of wrong.
    /// </summary>
    public sealed class DeafCheck
    {
        const long Enough = 300_000;
        static readonly TimeSpan Patience = TimeSpan.FromSeconds(12), Pause = TimeSpan.FromMinutes(5);
        DateTimeOffset _since;
        long _bytes;
        int _tries;

        public enum Verdict { Fine, Restart, GiveUp }

        public Verdict Look(DateTimeOffset now, long bytes, bool heard)
        {
            if (heard) { (_since, _bytes, _tries) = (now, 0, 0); return Verdict.Fine; }
            if (_since == default) _since = now;
            _bytes += bytes;
            if (_bytes < Enough || now - _since < (_tries < 2 ? Patience : Pause)) return Verdict.Fine;
            (_since, _bytes) = (now, 0);
            return ++_tries == 2 ? Verdict.GiveUp : Verdict.Restart;
        }
    }

    readonly DeafCheck _deaf = new();
    bool _heard, _silent;
    long _moved;

    void CheckTrace(DateTimeOffset now)
    {
        if (_trace is not { } trace) return;
        DeafCheck.Verdict v;
        lock (_gate)
        {
            v = _deaf.Look(now, _moved, _heard);
            if (_heard && _silent) { _silent = false; EtwError = null; }
            (_moved, _heard) = (0, false);
            if (v == DeafCheck.Verdict.GiveUp) { _silent = true; EtwError = Deaf; }
        }
        if (v == DeafCheck.Verdict.Fine) return;
        log.LogWarning("Windows reports no traffic of programs. The trace starts again.");
        trace.Dispose(); // Not under the lock: it waits for the thread that delivers events.
        _trace = null;
        string? error = EtwError;
        StartTrace();
        if (_silent && _trace is not null) EtwError = error;
    }
    public const string Deaf = "Windows does not report the traffic of programs at the moment. Another monitoring program may use all its places. Restarting Windows helps.";

    /// <summary>Events arrive up to a second late. A program that has already ended by then can only be named from its start.</summary>
    public void OnProcessStart(ProcessStartEvent e) => _processes.Started(e.Pid, e.Path);

    public void OnFlow(FlowEvent e)
    {
        var k = e.Key;
        lock (_gate)
        {
            // UDP receive events can carry the peer as source; normalise so that Local is always this PC.
            if (_localAddresses.Contains(k.Remote) && !_localAddresses.Contains(k.Local))
                k = k with { Local = k.Remote, LocalPort = k.RemotePort, Remote = k.Local, RemotePort = k.LocalPort };
            var now = time.GetUtcNow();
            _heard = true;
            if (e.Kind == FlowEventKind.Retransmitted) { _retransmits++; return; }
            if (!_flows.TryGetValue(k, out var f))
            {
                if (e.Kind == FlowEventKind.Disconnected || _flows.Count >= MaxFlows) return;
                _flows[k] = f = new Flow { Key = k, Process = _processes.Resolve(k.Pid), First = now, Internet = IsInternet(k.Remote) };
            }
            f.Last = now;
            switch (e.Kind)
            {
                case FlowEventKind.Sent:
                    f.Sent += e.Bytes;
                    if (k.Protocol == TransportProtocol.Tcp) _segments += Math.Max(1, e.Bytes / 1460);
                    Count(f, now, e.Bytes, 0);
                    break;
                case FlowEventKind.Received:
                    f.Received += e.Bytes;
                    Count(f, now, 0, e.Bytes);
                    break;
                case FlowEventKind.Disconnected:
                    Close(f, now);
                    _flows.Remove(k);
                    break;
            }
        }
    }

    void Count(Flow f, DateTimeOffset now, uint sent, uint received)
    {
        if (IsLocalOnly(f.Key) || IsCarrier(f.Key)) return;
        var a = AppFor(f.Process, now);
        a.Sent += sent;
        a.Received += received;
        if (!f.Internet) return;
        a.NetSent += sent;
        a.NetReceived += received;
    }

    /// <summary>
    /// Names the connections that carry other programs' traffic. Those bytes were already counted for the program that
    /// sent them, and would otherwise appear twice.
    /// </summary>
    public void SetCarriers(int? relayPid, IEnumerable<IPEndPoint> tunnelServers)
    {
        lock (_gate) (_relayPid, _carriers) = (relayPid, tunnelServers.Select(e => (FlowKey.FromAddress(e.Address), (ushort)e.Port)).ToHashSet());
    }

    bool IsCarrier(in FlowKey k) => k.Pid == _relayPid || (_carriers.Count > 0 && _carriers.Contains((k.Remote, k.RemotePort)));

    public static bool IsInternet(UInt128 remote)
    {
        if (remote == 0) return false;
        var ip = FlowKey.ToAddress(remote);
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return !IPAddress.IsLoopback(ip) && !ip.IsIPv6LinkLocal && !ip.IsIPv6UniqueLocal && !ip.IsIPv6Multicast;
        uint v = (uint)remote;
        return v >> 24 is not (0 or 10 or 127 or >= 224) && v >> 20 != 0xAC1 && v >> 16 is not (0xC0A8 or 0xA9FE);
    }

    /// <summary>Internet traffic of every program since the last call, for storage.</summary>
    public List<AppUsage> DrainUsage()
    {
        lock (_gate)
        {
            var list = new List<AppUsage>();
            foreach (var a in _apps.Values)
            {
                if (a.NetReceived == a.StoredReceived && a.NetSent == a.StoredSent) continue;
                // Programs that ended before Windows could name them have no useful identity of their own.
                list.Add(new AppUsage(a.Path ?? (a.Name.StartsWith("PID ", StringComparison.Ordinal) ? "Unknown" : a.Name), a.NetReceived - a.StoredReceived, a.NetSent - a.StoredSent));
                (a.StoredReceived, a.StoredSent) = (a.NetReceived, a.NetSent);
            }
            return list.GroupBy(x => x.App, StringComparer.OrdinalIgnoreCase).Select(g => new AppUsage(g.Key, g.Sum(x => x.Down), g.Sum(x => x.Up))).ToList();
        }
    }

    public void OnDns(DnsClientEvent e)
    {
        var ips = e.Results.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => IPAddress.TryParse(s, out var ip) ? ip : null).OfType<IPAddress>().ToList();
        if (e.Status == 0) domains.Learn(e.Name, ips);
        lock (_gate)
        {
            if (_dns.Count >= MaxPendingHistory) return;
            _dns.Add(new DnsQueryRecord
            {
                At = time.GetUtcNow(), Name = e.Name.TrimEnd('.').ToLowerInvariant(), Type = DnsTypeName(e.Type),
                ProcessName = _processes.Resolve(e.Pid).Name, Status = e.Status switch { 0 => "OK", 9003 => "NXDOMAIN", 9501 => "NODATA", 1460 => "TIMEOUT", 9002 => "SERVFAIL", var s => $"ERROR {s}" },
                Answers = ips.Count > 0 ? string.Join(", ", ips) : null, Source = "windows",
            });
        }
    }

    public static string DnsTypeName(uint t) => t switch { 1 => "A", 2 => "NS", 5 => "CNAME", 6 => "SOA", 12 => "PTR", 15 => "MX", 16 => "TXT", 28 => "AAAA", 33 => "SRV", 64 => "SVCB", 65 => "HTTPS", _ => $"TYPE{t}" };

    /// <summary>Polls the socket tables and interface counters once.</summary>
    public void Tick()
    {
        var tcp = IpHelper.TcpSockets();
        var udp = IpHelper.UdpSockets();
        lock (_gate)
        {
            var now = time.GetUtcNow();
            UpdateInterfaces(now);
            Merge(tcp, udp, now);
        }
        CheckTrace(time.GetUtcNow());
    }

    void UpdateInterfaces(DateTimeOffset now)
    {
        if (now - _lastInterfaceScan > TimeSpan.FromSeconds(15))
        {
            _lastInterfaceScan = now;
            // Hardware adapters only: virtual switches and tunnels would count the same bytes twice.
            var next = new Dictionary<uint, (ulong, ulong)>();
            foreach (var i in IpHelper.Interfaces())
                if (i.Hardware && i.Up) next[i.Index] = _interfaces.TryGetValue(i.Index, out var old) ? old : (i.InOctets, i.OutOctets);
            _interfaces = next;
            _localAddresses = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => FlowKey.FromAddress(a.Address)).ToHashSet();
        }
        ulong down = 0, up = 0;
        double seconds = (now - _lastTick).TotalSeconds;
        var adapters = new List<AdapterRate>(_interfaces.Count);
        foreach (var index in _interfaces.Keys.ToList())
            if (IpHelper.Interface(index) is { } i)
            {
                var (d, u) = Moved(_interfaces[index], i);
                down += d;
                up += u;
                _interfaces[index] = (i.InOctets, i.OutOctets);
                if (i.Up) adapters.Add(AdapterRate.Of(i, d, u, _lastTick == default ? 0 : seconds));
            }
        _adapters = adapters;
        _moved += (long)(down + up);
        if (_lastTick != default && seconds > 0.05)
        {
            DownloadBps = down * 8 / seconds;
            UploadBps = up * 8 / seconds;
            foreach (var a in _apps.Values)
            {
                a.Down = (a.Received - a.LastReceived) * 8 / seconds;
                a.Up = (a.Sent - a.LastSent) * 8 / seconds;
                (a.LastReceived, a.LastSent) = (a.Received, a.Sent);
            }
            foreach (var f in _flows.Values)
            {
                (f.Down, f.Up) = ((f.Received - f.LastReceived) * 8 / seconds, (f.Sent - f.LastSent) * 8 / seconds);
                (f.LastReceived, f.LastSent) = (f.Received, f.Sent);
            }
            _samples.Enqueue(new ThroughputSample(now, DownloadBps, UploadBps));
            while (_samples.Count > 600) _samples.Dequeue();
        }
        TotalDownloaded += (long)down;
        TotalUploaded += (long)up;
        if (_segments - _lastSegments >= 200) // Below this a single resend would look like heavy loss.
        {
            RetransmitPercent = Math.Min(100, (_retransmits - _lastRetransmits) * 100.0 / (_segments - _lastSegments));
            (_lastSegments, _lastRetransmits) = (_segments, _retransmits);
        }
        _lastTick = now;
    }

    /// <summary>Counters restart when an adapter resets. Then nothing is known about this moment.</summary>
    internal static (ulong Down, ulong Up) Moved((ulong In, ulong Out) before, in InterfaceCounters now) =>
        (now.InOctets >= before.In ? now.InOctets - before.In : 0, now.OutOctets >= before.Out ? now.OutOctets - before.Out : 0);

    void Merge(List<SocketRow> tcp, List<SocketRow> udp, DateTimeOffset now)
    {
        foreach (var f in _flows.Values) f.InTable = false;
        var alive = new HashSet<int>();
        foreach (var row in tcp)
        {
            alive.Add(row.Key.Pid);
            if (row.State is "Listening" or "Closed" or "TimeWait" or "DeleteTcb" || row.Key.Pid == 0) continue;
            if (!_flows.TryGetValue(row.Key, out var f))
            {
                if (_flows.Count >= MaxFlows) continue;
                _flows[row.Key] = f = new Flow { Key = row.Key, Process = _processes.Resolve(row.Key.Pid), First = now, Internet = IsInternet(row.Key.Remote) };
            }
            f.State = row.State;
            f.InTable = true;
            f.Last = now;
        }
        foreach (var row in udp) alive.Add(row.Key.Pid);
        foreach (var a in _apps.Values) a.Active = 0;
        foreach (var f in _flows.Values.ToList())
        {
            bool dead = f.Key.Protocol == TransportProtocol.Tcp ? !f.InTable && now - f.Last > TimeSpan.FromSeconds(3) : now - f.Last > UdpIdle;
            if (dead) { Close(f, now); _flows.Remove(f.Key); continue; }
            if (IsLocalOnly(f.Key)) continue;
            var app = AppFor(f.Process, now);
            app.Active++;
            app.Last = f.Last;
        }
        _processes.Retain(alive);
        if (_apps.Count > MaxApps)
            foreach (var a in _apps.Values.Where(a => a.Active == 0).OrderBy(a => a.Last).Take(_apps.Count - MaxApps).ToList()) _apps.Remove(a.Key);
    }

    App AppFor(ProcessIdentity p, DateTimeOffset now)
    {
        if (_apps.TryGetValue(p.Key, out var a)) { a.Last = now; return a; }
        a = new App { Key = p.Key, Name = p.Name, Path = p.Path, First = now, Last = now };
        _apps[p.Key] = a;
        if (p.Path is not null && _known.Add(p.Key))
        {
            _newApps.Add(new KnownApp(p.Key, p.Name, now));
            if (!Learning && NotifyNewApps)
                ThreadPool.QueueUserWorkItem(_ => notifier.Publish(NotificationKind.NewApplication, "New application online", $"{p.Name} connected to the network for the first time.", p.Path));
        }
        return a;
    }

    void Close(Flow f, DateTimeOffset now)
    {
        if (IsLocalOnly(f.Key) || _closed.Count >= MaxPendingHistory) return;
        _closed.Add(ToInfo(f) with { State = "Closed", LastSeen = f.Last == default ? now : f.Last });
    }

    static bool IsLocalOnly(in FlowKey k)
    {
        if (k.Remote == 0 || k.Remote == k.Local) return true;
        var ip = FlowKey.ToAddress(k.Remote);
        return IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any);
    }

    ConnectionInfo ToInfo(Flow f)
    {
        var remote = FlowKey.ToAddress(f.Key.Remote);
        return new ConnectionInfo
        {
            Protocol = f.Key.Protocol, LocalAddress = FlowKey.ToAddress(f.Key.Local).ToString(), LocalPort = f.Key.LocalPort,
            RemoteAddress = remote.ToString(), RemotePort = f.Key.RemotePort, State = f.State,
            ProcessId = f.Key.Pid, ProcessName = f.Process.Name, ExecutablePath = f.Process.Path, Domain = domains.Find(remote),
            FirstSeen = f.First, LastSeen = f.Last, BytesSent = HasEtw ? f.Sent : null, BytesReceived = HasEtw ? f.Received : null,
            UploadBps = HasEtw ? f.Up : null, DownloadBps = HasEtw ? f.Down : null,
        };
    }

    public IReadOnlyList<ConnectionInfo> Connections()
    {
        lock (_gate) return _flows.Values.Where(f => !IsLocalOnly(f.Key)).Select(ToInfo).ToList();
    }

    /// <summary>Internet connections of the given processes with their total traffic. Local end first.</summary>
    public IReadOnlyList<(TransportProtocol Protocol, IPEndPoint Local, IPEndPoint Remote, long Bytes)> FlowsOf(IReadOnlySet<int> pids)
    {
        lock (_gate) return [.. _flows.Values.Where(f => f.Internet && pids.Contains(f.Key.Pid)).Select(f => (f.Key.Protocol, new IPEndPoint(FlowKey.ToAddress(f.Key.Local), f.Key.LocalPort), new IPEndPoint(FlowKey.ToAddress(f.Key.Remote), f.Key.RemotePort), f.Sent + f.Received))];
    }

    public (int Connections, int Applications) Active()
    {
        lock (_gate) return (_apps.Values.Sum(a => a.Active), _apps.Values.Count(a => a.Active > 0));
    }

    /// <summary>The program with the most traffic at the moment. Null when nothing moves or Windows does not tell.</summary>
    public (string Name, double Down, double Up)? Busiest()
    {
        if (!HasEtw) return null;
        lock (_gate) return _apps.Values.MaxBy(a => a.Down + a.Up) is { } a && a.Down + a.Up >= 1000 ? (a.Name, a.Down, a.Up) : null;
    }

    public IReadOnlyList<AppTraffic> Applications()
    {
        lock (_gate)
            return _apps.Values.Select(a =>
            {
                var (access, until) = a.Path is null ? (AppAccess.Allowed, null) : AccessLookup(a.Path);
                return new AppTraffic
                {
                    Key = a.Key, Name = a.Name, ExecutablePath = a.Path, ActiveConnections = a.Active,
                    BytesSent = HasEtw ? a.Sent : null, BytesReceived = HasEtw ? a.Received : null,
                    UploadBps = HasEtw ? a.Up : null, DownloadBps = HasEtw ? a.Down : null,
                    FirstSeen = a.First, LastSeen = a.Last, Access = access, PausedUntil = until,
                };
            }).OrderByDescending(a => (a.DownloadBps ?? 0) + (a.UploadBps ?? 0)).ThenByDescending(a => a.ActiveConnections).ToList();
    }

    public IReadOnlyList<ThroughputSample> Samples() { lock (_gate) return _samples.ToList(); }

    /// <summary>Bytes between this PC and one LAN address, from currently tracked flows.</summary>
    public (long Sent, long Received)? TrafficWith(IPAddress ip)
    {
        if (!HasEtw) return null;
        var v = FlowKey.FromAddress(ip);
        lock (_gate) { var f = _flows.Values.Where(x => x.Key.Remote == v).ToList(); return (f.Sum(x => x.Sent), f.Sum(x => x.Received)); }
    }

    /// <summary>Remote port-53 flows owned by processes other than the given one: DNS that bypasses the local proxy.</summary>
    public IReadOnlyList<ConnectionInfo> PlainDnsFlows(int exceptPid)
    {
        lock (_gate) return _flows.Values.Where(f => f.Key.RemotePort == 53 && f.Key.Pid != exceptPid && !IsLocalOnly(f.Key)).Select(ToInfo).ToList();
    }

    /// <summary>Hands over everything collected since the last call, for storage.</summary>
    public (List<ConnectionInfo> Closed, List<DnsQueryRecord> Dns, List<KnownApp> NewApps) Drain()
    {
        lock (_gate)
        {
            var r = (_closed.ToList(), _dns.ToList(), _newApps.ToList());
            _closed.Clear(); _dns.Clear(); _newApps.Clear();
            return r;
        }
    }

    public void Dispose() => _trace?.Dispose();
}
