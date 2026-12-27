using System.Diagnostics;
using Nexus.Application;

namespace Nexus.Engine.Dns;

public sealed record PoolAnswer(byte[] Response, IResolver Resolver, double Ms, bool Fallback);

/// <summary>Ordered resolvers with health tracking. A failing one is skipped for a growing period, then retried.</summary>
public sealed class ResolverPool(TimeProvider time)
{
    sealed class Health
    {
        public double? Latency;
        public long Ok, Bad;
        public int Streak;
        public DateTimeOffset RetryAt;
        public string? Error;
        public bool? Healthy;
    }

    static readonly TimeSpan Attempt = TimeSpan.FromSeconds(2.5);
    readonly object _gate = new();
    readonly Dictionary<string, Health> _health = [];
    IReadOnlyList<IResolver> _ordered = [], _all = [];
    string? _current;

    public IReadOnlyList<IResolver> Ordered => _ordered;
    public string? CurrentId => _current;

    public void Configure(IReadOnlyList<IResolver> all, IReadOnlyList<string> order, IResolver? lastResort)
    {
        lock (_gate)
        {
            var ordered = order.Select(id => all.FirstOrDefault(r => r.Id == id)).OfType<IResolver>().ToList();
            if (lastResort is not null) ordered.Add(lastResort);
            var old = _all;
            (_all, _ordered) = (all, ordered);
            foreach (var r in old.Except(all)) r.Dispose();
        }
    }

    Health For(IResolver r) { if (!_health.TryGetValue(r.Id, out var h)) _health[r.Id] = h = new Health(); return h; }

    public async Task<PoolAnswer> QueryAsync(byte[] query, string? preferredId, CancellationToken ct)
    {
        List<IResolver> order;
        lock (_gate)
        {
            var now = time.GetUtcNow();
            order = _ordered.Where(r => For(r).RetryAt <= now).Concat(_ordered.Where(r => For(r).RetryAt > now)).ToList();
            if (preferredId is not null && _all.FirstOrDefault(r => r.Id == preferredId) is { } p) { order.Remove(p); order.Insert(0, p); }
        }
        if (order.Count == 0) throw new NexusException("No DNS provider is configured.");
        Exception? last = null;
        for (int i = 0; i < Math.Min(order.Count, 4); i++)
        {
            try
            {
                var (answer, ms) = await MeasureAsync(order[i], query, ct).ConfigureAwait(false);
                if (preferredId is null) _current = order[i].Id;
                return new PoolAnswer(answer, order[i], ms, _ordered.Count > 0 && order[i] != _ordered[0] && order[i].Id != preferredId);
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { last = e; }
        }
        throw new NexusException("No DNS provider answered.", last);
    }

    /// <summary>Queries one resolver and records the outcome. SERVFAIL counts as a failure so that the next one is tried.</summary>
    public async Task<(byte[] Answer, double Ms)> MeasureAsync(IResolver r, byte[] query, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Attempt);
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            var a = await r.QueryAsync(query, cts.Token).ConfigureAwait(false);
            if ((DnsRcode)(a[3] & 0xF) is DnsRcode.ServFail or DnsRcode.Refused) throw new NexusException("The DNS server reported a failure.");
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            lock (_gate)
            {
                var h = For(r);
                h.Ok++; h.Streak = 0; h.RetryAt = default; h.Error = null; h.Healthy = true;
                h.Latency = h.Latency is { } l ? l * 0.7 + ms * 0.3 : ms;
            }
            return (a, ms);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                var h = For(r);
                h.Bad++; h.Streak++;
                h.Error = e is OperationCanceledException ? "Timed out" : e.GetBaseException().Message;
                if (h.Streak >= 2) { h.Healthy = false; h.RetryAt = time.GetUtcNow().AddSeconds(Math.Min(600, 15 * Math.Pow(2, h.Streak - 2))); }
            }
            throw;
        }
    }

    public IResolver? Find(string id) { lock (_gate) return _all.Concat(_ordered).FirstOrDefault(r => r.Id == id); }

    public IReadOnlyList<ResolverStatus> Status()
    {
        lock (_gate)
            return _ordered.Concat(_all.Except(_ordered)).Select(r =>
            {
                var h = For(r);
                return new ResolverStatus(r.Id, r.Name, r.Kind, r.Endpoint, _ordered.Contains(r), h.Healthy, h.Latency, h.Ok, h.Bad, h.Error, r.Id == _current);
            }).ToList();
    }

    public void ResetConnections()
    {
        lock (_gate)
        {
            foreach (var r in _all) r.Reset();
            foreach (var h in _health.Values) { h.RetryAt = default; h.Streak = 0; }
        }
    }
}
