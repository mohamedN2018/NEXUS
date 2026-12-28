using System.Collections.Concurrent;
using Nexus.Domain;

namespace Nexus.Engine.Vpn;

public enum FlowDirection { Down, Up }

/// <summary>Counters of one policy, for the interface: they show that a limit is really applied.</summary>
public sealed record PolicyUsage(Guid Id, double DownBps, double UpBps, long DelayedBytes);

/// <summary>
/// Enforces speed limits and priorities on the streams of the packet engine. Data waits here before it is passed on;
/// the full buffers behind it make the sender slow down, exactly as on a slower line, so nothing is lost.
/// </summary>
public sealed class BandwidthShaper
{
    /// <summary>Largest piece passed at once. Small pieces let flows alternate and keep interactive traffic moving.</summary>
    const int MaxPiece = 16 * 1024;
    static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(100);

    /// <summary>Token bucket that may go into debt by one piece, so its long-term average is exact.</summary>
    sealed class Bucket(TimeProvider time)
    {
        readonly object _gate = new();
        double _tokens, _rate;
        long _last = time.GetTimestamp();
        long _bytes, _delayed, _seenBytes, _seenAt = time.GetTimestamp();

        public double Rate { get => Volatile.Read(ref _rate); set { lock (_gate) { Refill(); _rate = value; _tokens = Math.Min(_tokens, Burst); } } }
        double Burst => Math.Max(_rate * 0.05, 3000);

        void Refill()
        {
            long now = time.GetTimestamp();
            _tokens = Math.Min(Burst, _tokens + time.GetElapsedTime(_last, now).TotalSeconds * _rate);
            _last = now;
        }

        /// <summary>Zero when the bytes may pass now, otherwise how long to wait before asking again.</summary>
        public TimeSpan Take(int n)
        {
            lock (_gate)
            {
                if (_rate <= 0) { _bytes += n; return TimeSpan.Zero; }
                Refill();
                if (_tokens > 0) { _tokens -= n; _bytes += n; return TimeSpan.Zero; }
                _delayed += n;
                return TimeSpan.FromSeconds(Math.Min((1 - _tokens) / _rate, MaxWait.TotalSeconds));
            }
        }

        public void Record(int n) { lock (_gate) _bytes += n; }

        /// <summary>Bytes per second since the previous call.</summary>
        public (double BytesPerSecond, long Delayed) Measure()
        {
            lock (_gate)
            {
                long now = time.GetTimestamp();
                double s = Math.Max(time.GetElapsedTime(_seenAt, now).TotalSeconds, 0.001), r = (_bytes - _seenBytes) / s;
                (_seenAt, _seenBytes) = (now, _bytes);
                return (r, _delayed);
            }
        }
    }

    sealed class Pair(TimeProvider time)
    {
        public readonly Bucket Down = new(time), Up = new(time);
        public Bucket this[FlowDirection d] => d == FlowDirection.Down ? Down : Up;
    }

    /// <summary>What one flow has to pass. Replaced as a whole whenever policies change.</summary>
    sealed record Path(int Version, Pair[] Buckets, TrafficPriority Priority);

    readonly ConcurrentDictionary<Guid, Pair> _pairs = new();
    readonly TimeProvider _time;
    readonly Pair[] _classes;
    readonly double[,] _smooth = new double[3, 2];
    volatile IReadOnlyList<TrafficPolicy> _policies = [];
    long _linkDown, _linkUp;
    int _version;

    public BandwidthShaper(TimeProvider time) { _time = time; _classes = [new(time), new(time), new(time)]; }

    public IReadOnlyList<TrafficPolicy> Policies => _policies;

    /// <summary>Takes effect at once, also for connections that are already open.</summary>
    public void Update(IReadOnlyList<TrafficPolicy> policies, long? linkDownBps, long? linkUpBps)
    {
        foreach (var p in policies)
        {
            var pair = _pairs.GetOrAdd(p.Id, _ => new Pair(_time));
            pair.Down.Rate = (p.DownBps ?? 0) / 8.0;
            pair.Up.Rate = (p.UpBps ?? 0) / 8.0;
        }
        foreach (var id in _pairs.Keys.Except(policies.Select(p => p.Id)).ToList()) _pairs.TryRemove(id, out _);
        _policies = policies;
        (_linkDown, _linkUp) = (linkDownBps ?? 0, linkUpBps ?? 0);
        Balance();
        Interlocked.Increment(ref _version);
    }

    /// <summary>Schedules and expiry change which policies apply; called about once a second by <see cref="Tick"/>.</summary>
    void Refresh() => Interlocked.Increment(ref _version);

    public FlowShaper For(string? exe) => new(this, exe);

    Path Resolve(string? exe)
    {
        int version = Volatile.Read(ref _version);
        var d = PolicyArbiter.Resolve(_policies, exe, _time.GetUtcNow());
        return new Path(version, [.. d.Limits.Select(l => _pairs.TryGetValue(l.Id, out var p) ? p : null).OfType<Pair>()], d.Priority);
    }

    int _ticks;
    /// <summary>Called every 200 ms while the engine runs.</summary>
    public void Tick() { Balance(); if (++_ticks % 5 == 0) Refresh(); }

    /// <summary>
    /// Gives high priority what it uses and shares the rest downwards. Every class keeps at least 5% of the line, so
    /// that a long download never makes other programs fail. Without a known line speed there is nothing to divide.
    /// </summary>
    void Balance()
    {
        for (int d = 0; d < 2; d++)
        {
            var dir = (FlowDirection)d;
            double link = (dir == FlowDirection.Down ? Interlocked.Read(ref _linkDown) : Interlocked.Read(ref _linkUp)) / 8.0 * 0.95;
            var used = new double[3];
            for (int c = 0; c < 3; c++)
            {
                double now = _classes[c][dir].Measure().BytesPerSecond;
                // Rises quickly and falls slowly, so short pauses of a game do not open the line for a download.
                _smooth[c, d] = now > _smooth[c, d] ? _smooth[c, d] * 0.4 + now * 0.6 : _smooth[c, d] * 0.9 + now * 0.1;
                used[c] = _smooth[c, d];
            }
            double floor = link * 0.05;
            _classes[(int)TrafficPriority.High][dir].Rate = link;
            _classes[(int)TrafficPriority.Normal][dir].Rate = link <= 0 ? 0 : Math.Max(floor, link - used[2] * 1.1);
            _classes[(int)TrafficPriority.Low][dir].Rate = link <= 0 ? 0 : Math.Max(floor, link - (used[2] + used[1]) * 1.1);
        }
    }

    public IReadOnlyList<PolicyUsage> Usage() => [.. _pairs.Select(p =>
    {
        var (down, delayedDown) = p.Value.Down.Measure();
        var (up, delayedUp) = p.Value.Up.Measure();
        return new PolicyUsage(p.Key, down * 8, up * 8, delayedDown + delayedUp);
    })];

    /// <summary>The limits as one flow sees them. Not thread-safe per direction; each direction has one pump.</summary>
    public sealed class FlowShaper
    {
        readonly BandwidthShaper _owner;
        readonly string? _exe;
        Path _path;
        internal FlowShaper(BandwidthShaper owner, string? exe) { (_owner, _exe) = (owner, exe); _path = owner.Resolve(exe); }

        Path Current()
        {
            var p = Volatile.Read(ref _path);
            if (p.Version != Volatile.Read(ref _owner._version)) Volatile.Write(ref _path, p = _owner.Resolve(_exe));
            return p;
        }

        /// <summary>How much to read next: less on slow limits, so one flow does not block the others for long.</summary>
        public int Piece(FlowDirection d, int max)
        {
            var p = Current();
            double rate = double.MaxValue;
            foreach (var b in p.Buckets) if (b[d].Rate is > 0 and var r && r < rate) rate = r;
            if (_owner._classes[(int)p.Priority][d].Rate is > 0 and var c && c < rate) rate = c;
            return rate == double.MaxValue ? max : (int)Math.Clamp(rate * 0.05, 1460, Math.Min(MaxPiece, max));
        }

        public ValueTask PassAsync(FlowDirection d, int bytes, CancellationToken ct)
        {
            var p = Current();
            if (p.Buckets.Length == 0 && _owner._classes[(int)p.Priority][d].Rate <= 0) { _owner._classes[(int)p.Priority][d].Record(bytes); return ValueTask.CompletedTask; }
            return new ValueTask(WaitAsync(d, bytes, ct));
        }

        async Task WaitAsync(FlowDirection d, int bytes, CancellationToken ct)
        {
            // One limit after the other; the priority class comes last. Limits that change while waiting apply at once.
            int stage = 0;
            while (true)
            {
                var p = Current();
                stage = Math.Min(stage, p.Buckets.Length);
                var bucket = stage < p.Buckets.Length ? p.Buckets[stage][d] : _owner._classes[(int)p.Priority][d];
                var wait = bucket.Take(bytes);
                if (wait == TimeSpan.Zero) { if (++stage > p.Buckets.Length) return; continue; }
                await Task.Delay(wait < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : wait, _owner._time, ct).ConfigureAwait(false);
            }
        }
    }
}
