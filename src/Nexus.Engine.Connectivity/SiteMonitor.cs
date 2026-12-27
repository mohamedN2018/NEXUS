using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Connectivity;

/// <summary>Checks watched websites on their own schedules and keeps per-domain history.</summary>
public sealed class SiteMonitor(ISiteProber prober, IRepository repo, INotifier notifier, TimeProvider time, ILogger<SiteMonitor> log)
{
    sealed class Item { public required WebsiteEntry Entry; public DateTimeOffset Due; public int Running; }
    readonly ConcurrentDictionary<string, Item> _items = new();
    readonly SemaphoreSlim _parallel = new(4);

    public double SlowMs { get; set; } = 2500;
    public bool Notify { get; set; } = true;
    public Func<string, string> RouteName { get; set; } = _ => "Direct";
    /// <summary>Raised when a site changes from working to failing.</summary>
    public event Action<SiteCheck>? WentDown;

    public void Load() { foreach (var e in repo.LoadAll<WebsiteEntry>("site")) _items[e.Host] = new Item { Entry = e, Due = time.GetUtcNow() }; }

    public IReadOnlyList<WebsiteEntry> Sites => _items.Values.Select(i => i.Entry).OrderBy(e => e.Host).ToList();

    public WebsiteEntry Add(string input, int intervalSeconds)
    {
        if (!DomainPattern.TryNormalizeHost(input, out var host)) throw new NexusException("Enter a valid website address, for example example.com.");
        if (_items.Count >= 200) throw new NexusException("At most 200 websites can be monitored.");
        var e = new WebsiteEntry { Host = host, IntervalSeconds = Math.Clamp(intervalSeconds, 30, 86400) };
        if (_items.TryGetValue(host, out var old)) e = old.Entry with { IntervalSeconds = e.IntervalSeconds };
        _items[host] = new Item { Entry = e, Due = time.GetUtcNow() };
        repo.Upsert("site", host, e);
        return e;
    }

    public void Remove(string host) { _items.TryRemove(host, out _); repo.Delete("site", host); }

    public async Task RunDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await Task.WhenAll(_items.Values.Where(i => i.Due <= now).Select(async i =>
        {
            await _parallel.WaitAsync(ct).ConfigureAwait(false);
            try { await CheckAsync(i.Entry.Host, ct).ConfigureAwait(false); }
            catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Check of {Host} failed", i.Entry.Host); }
            finally { _parallel.Release(); }
        })).ConfigureAwait(false);
    }

    public async Task<SiteCheck> CheckAsync(string host, CancellationToken ct)
    {
        _items.TryGetValue(host, out var item);
        if (item is not null)
        {
            if (Interlocked.Exchange(ref item.Running, 1) == 1 && item.Entry.Last is { } running) return running;
            // Up to 10% jitter keeps many sites from being checked in the same second.
            item.Due = time.GetUtcNow().AddSeconds(item.Entry.IntervalSeconds * (1 + Random.Shared.NextDouble() * 0.1));
        }
        try
        {
            var r = await prober.ProbeAsync(host, deep: false, ct).ConfigureAwait(false);
            if (SiteDiagnosis.Classify(r.Evidence).Cause is not (FailureCause.None or FailureCause.LocalRule))
            {
                await Task.Delay(1500, ct).ConfigureAwait(false); // One retry separates a hiccup from an outage.
                r = await prober.ProbeAsync(host, deep: true, ct).ConfigureAwait(false);
            }
            var check = ToCheck(r, SlowMs, time.GetUtcNow(), RouteName(host));
            if (item is not null) Record(item, check);
            return check;
        }
        finally { if (item is not null) Volatile.Write(ref item.Running, 0); }
    }

    public static SiteCheck ToCheck(ProbeResult r, double slowMs, DateTimeOffset at, string route)
    {
        var (cause, detail) = SiteDiagnosis.Classify(r.Evidence);
        return new SiteCheck
        {
            Host = r.Evidence.Host, At = at, Timings = r.Timings, Cause = cause, Detail = detail, HttpStatus = r.Evidence.HttpStatus, Address = r.Address, Route = route,
            // Being offline says nothing about the site.
            Status = cause == FailureCause.Offline ? SiteStatus.Unknown : cause != FailureCause.None ? SiteStatus.Down : r.Timings.TotalMs > slowMs ? SiteStatus.Slow : SiteStatus.Up,
        };
    }

    void Record(Item item, SiteCheck c)
    {
        var before = item.Entry.Last?.Status;
        repo.AddSiteCheck(c);
        var recent = repo.QuerySiteChecks(c.Host, 100);
        var known = recent.Where(x => x.Status != SiteStatus.Unknown).ToList();
        var times = known.Where(x => x.Status != SiteStatus.Down).Select(x => x.Timings.TotalMs).OfType<double>().ToList();
        item.Entry = item.Entry with
        {
            Last = c, LastSuccess = c.Status is SiteStatus.Up or SiteStatus.Slow ? c.At : item.Entry.LastSuccess, HealthScore = HealthScore.ForSite(recent, SlowMs),
            UptimePercent = known.Count == 0 ? null : known.Count(x => x.Status != SiteStatus.Down) * 100.0 / known.Count, MedianMs = times.Count == 0 ? null : HealthScore.Median(times),
        };
        if (!_items.ContainsKey(c.Host)) return; // Removed while the check was running.
        repo.Upsert("site", c.Host, item.Entry);
        if (c.Status == SiteStatus.Down && before is SiteStatus.Up or SiteStatus.Slow)
        {
            if (Notify) notifier.Publish(NotificationKind.WebsiteDown, $"{c.Host} is not reachable", c.Detail ?? "", c.Host);
            WentDown?.Invoke(c);
        }
        else if (before == SiteStatus.Down && c.Status is SiteStatus.Up or SiteStatus.Slow && Notify)
            notifier.Publish(NotificationKind.WebsiteRecovered, $"{c.Host} is reachable again", $"Response time {c.Timings.TotalMs:0} ms.", c.Host);
    }
}
