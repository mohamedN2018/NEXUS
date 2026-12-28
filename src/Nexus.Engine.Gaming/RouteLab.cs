using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Gaming;

/// <summary>One way to measure. Pace is null without QoS; otherwise it delays reading, as the packet engine does.</summary>
public sealed record LabCase(RouteCase Case, Guid Path, IPAddress? Source, Func<int, CancellationToken, ValueTask>? Pace, string? Unavailable = null);

/// <summary>
/// Compares routes with real measurements: first on a quiet line, then during a download of known maximum size.
/// It uses its own connections only. Routes, tunnels and the packet engine are never started, stopped or changed.
/// </summary>
public sealed class RouteLab(IEgress egress, Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolve)
{
    public const string LoadHost = "speed.cloudflare.com";
    public string LoadUrl { get; init; } = $"https://{LoadHost}/__down?bytes=";
    public int IdleProbes { get; init; } = 40;
    public TimeSpan Gap { get; init; } = TimeSpan.FromMilliseconds(100);
    public TimeSpan LoadTime { get; init; } = TimeSpan.FromSeconds(8);
    public Func<IPAddress, IPAddress?, Task<double?>> Ping { get; init; } = (t, s) => Icmp.PingAsync(t, s);
    public event Action<RouteCase, bool>? Step;

    public async Task<List<RouteResult>> RunAsync(IPAddress target, IReadOnlyList<LabCase> cases, long loadBytes, CancellationToken ct)
    {
        var results = new List<RouteResult>();
        foreach (var c in cases)
        {
            if (c.Unavailable is { } why) { results.Add(new RouteResult { Case = c.Case, Error = why }); continue; }
            Step?.Invoke(c.Case, false);
            var idle = await ProbeAsync(target, c.Source, IdleProbes, ct).ConfigureAwait(false);
            if (idle.All(s => s.Ms is null)) { results.Add(new RouteResult { Case = c.Case, Error = "The address does not answer on this route." }); continue; }
            var r = new RouteResult { Case = c.Case, Idle = LatencyStats.From(idle) };
            if (loadBytes > 0)
            {
                Step?.Invoke(c.Case, true);
                try { r = await LoadAsync(r, target, c, loadBytes, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is HttpRequestException or IOException or SocketException) { r = r with { Error = "The test download failed on this route." }; }
            }
            results.Add(r);
            await Task.Delay(loadBytes > 0 ? 1500 : 0, ct).ConfigureAwait(false); // Queues of the last download drain first.
        }
        return results;
    }

    async Task<List<LatencySample>> ProbeAsync(IPAddress target, IPAddress? source, int count, CancellationToken ct)
    {
        var list = new List<LatencySample>();
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            list.Add(new(DateTimeOffset.UtcNow, await Ping(target, source).ConfigureAwait(false)));
            await Task.Delay(Gap, ct).ConfigureAwait(false);
            if (i == 9 && list.All(s => s.Ms is null)) break; // It does not answer at all.
        }
        return list;
    }

    async Task<RouteResult> LoadAsync(RouteResult r, IPAddress target, LabCase c, long budget, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false,
            ConnectCallback = async (x, token) =>
            {
                var ips = IPAddress.TryParse(x.DnsEndPoint.Host, out var literal) ? [literal] : await resolve(x.DnsEndPoint.Host, token).ConfigureAwait(false);
                var ip = ips.FirstOrDefault(i => i.AddressFamily == AddressFamily.InterNetwork) ?? throw new HttpRequestException("No IPv4 address.");
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try { if (!IPAddress.IsLoopback(ip)) egress.Bind(s, c.Path); await s.ConnectAsync(ip, x.DnsEndPoint.Port, token).ConfigureAwait(false); return new NetworkStream(s, true); }
                catch { s.Dispose(); throw; }
            },
        }) { Timeout = TimeSpan.FromSeconds(30) };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        const int streams = 4;
        long got = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Download()
        {
            using var resp = await http.GetAsync(LoadUrl + budget / streams, HttpCompletionOption.ResponseHeadersRead, stop.Token).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            using var body = await resp.Content.ReadAsStreamAsync(stop.Token).ConfigureAwait(false);
            var buf = new byte[16 * 1024];
            int n;
            while ((n = await body.ReadAsync(buf, stop.Token).ConfigureAwait(false)) > 0)
            {
                started.TrySetResult();
                Interlocked.Add(ref got, n);
                if (c.Pace is { } pace) await pace(n, stop.Token).ConfigureAwait(false);
            }
        }
        var load = Task.WhenAll(Enumerable.Range(0, streams).Select(_ => Download()));
        var samples = new List<LatencySample>();
        try
        {
            await Task.WhenAny(started.Task, load, Task.Delay(10_000, ct)).ConfigureAwait(false);
            if (load.IsFaulted) await load.ConfigureAwait(false);
            if (!started.Task.IsCompletedSuccessfully) throw new HttpRequestException("No data.");
            await Task.WhenAny(load, Task.Delay(1000, ct)).ConfigureAwait(false); // The queue needs a moment to build up.
            long from = Interlocked.Read(ref got), t = Stopwatch.GetTimestamp();
            while (!load.IsCompleted && Stopwatch.GetElapsedTime(t) < LoadTime)
            {
                ct.ThrowIfCancellationRequested();
                samples.Add(new(DateTimeOffset.UtcNow, await Ping(target, c.Source).ConfigureAwait(false), true));
                await Task.Delay(Gap, ct).ConfigureAwait(false);
            }
            double seconds = Stopwatch.GetElapsedTime(t).TotalSeconds;
            long bytes = Interlocked.Read(ref got);
            return r with
            {
                Bytes = bytes, Load = samples.Any(s => s.Ms is not null) ? LatencyStats.From(samples) : LatencyStats.Empty, ThroughputBps = seconds >= 1 ? (bytes - from) * 8 / seconds : null,
                // On a very fast line the download can end before there is anything to compare.
                Error = samples.Count < 5 ? "The download was over too quickly. Choose a larger size." : null,
            };
        }
        finally { await stop.CancelAsync().ConfigureAwait(false); try { await load.ConfigureAwait(false); } catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException or SocketException) { } }
    }
}
