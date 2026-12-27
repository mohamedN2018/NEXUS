using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Connectivity;

public sealed record ProbeResult(SiteEvidence Evidence, SiteTimings Timings, string? Address);

public interface ISiteProber
{
    /// <summary>Follows the same path as a browser on this PC. With <paramref name="deep"/>, failures are investigated further.</summary>
    Task<ProbeResult> ProbeAsync(string host, bool deep, CancellationToken ct);
    /// <summary>Tests the site at given addresses, on the current path.</summary>
    Task<ProbeResult> ProbeAddressesAsync(string host, IReadOnlyList<string> addresses, CancellationToken ct);
    /// <summary>Tests the site through one profile, or outside every tunnel for <see cref="IEgress.Direct"/>.</summary>
    Task<ProbeResult> ProbeViaAsync(string host, Guid profileId, CancellationToken ct);
    Task<bool> InternetReachableAsync(CancellationToken ct);
}

public sealed class SiteProber(IDnsService dns, IEgress egress, IRouteConnector routes) : ISiteProber
{
    static readonly TimeSpan TcpTimeout = TimeSpan.FromSeconds(5), TlsTimeout = TimeSpan.FromSeconds(6), HttpTimeout = TimeSpan.FromSeconds(10);
    static readonly IPEndPoint[] Anchors = [new(IPAddress.Parse("1.1.1.1"), 443), new(IPAddress.Parse("8.8.8.8"), 443), new(IPAddress.Parse("9.9.9.9"), 443)];

    /// <summary>Port used for HTTPS; tests point it at a local server.</summary>
    public int HttpsPort { get; init; } = 443;
    public int HttpPort { get; init; } = 80;
    /// <summary>Test hook for local servers with private certificates.</summary>
    public Func<string, SslPolicyErrors, SslPolicyErrors>? CertificateFilter { get; init; }
    public Func<string, CancellationToken, Task<(DnsOutcome, IReadOnlyList<IPAddress>)>>? SystemResolver { get; init; }
    public Func<CancellationToken, Task<bool>>? InternetCheck { get; init; }

    public async Task<ProbeResult> ProbeAsync(string host, bool deep, CancellationToken ct)
    {
        if (dns.IsBlocked(host)) return new(new SiteEvidence { Host = host, BlockedByLocalRule = true }, new SiteTimings(), null);
        long t = Stopwatch.GetTimestamp();
        var (outcome, ips) = await (SystemResolver ?? ResolveLikeWindowsAsync)(host, ct).ConfigureAwait(false);
        double dnsMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        var ev = new SiteEvidence { Host = host, SystemDns = outcome, SystemAddresses = ips.Select(i => i.ToString()).ToList() };
        var r = outcome == DnsOutcome.Answered ? await ConnectAsync(ev, ips, null, ct).ConfigureAwait(false) : new ProbeResult(ev, new SiteTimings(), null);
        r = r with { Timings = r.Timings with { DnsMs = dnsMs } };
        return deep && SiteDiagnosis.Classify(r.Evidence).Cause != FailureCause.None ? await InvestigateAsync(r, ct).ConfigureAwait(false) : r;
    }

    public Task<ProbeResult> ProbeAddressesAsync(string host, IReadOnlyList<string> addresses, CancellationToken ct) =>
        ConnectAsync(new SiteEvidence { Host = host, SystemDns = DnsOutcome.Answered, SystemAddresses = addresses }, addresses.Select(IPAddress.Parse).ToList(), null, ct);

    public async Task<ProbeResult> ProbeViaAsync(string host, Guid profileId, CancellationToken ct)
    {
        var ips = await dns.ResolveAsync(host, ct).ConfigureAwait(false);
        var ev = new SiteEvidence { Host = host, SystemDns = ips.Count > 0 ? DnsOutcome.Answered : DnsOutcome.NoAddress };
        return ips.Count == 0 ? new(ev, new SiteTimings(), null) : await ConnectAsync(ev, ips, profileId, ct).ConfigureAwait(false);
    }

    static async Task<(DnsOutcome, IReadOnlyList<IPAddress>)> ResolveLikeWindowsAsync(string host, CancellationToken ct)
    {
        try
        {
            var a = await Dns.GetHostAddressesAsync(host, ct).WaitAsync(TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
            if (a.Length == 0) return (DnsOutcome.NoAddress, a);
            return (a.All(i => IPAddress.IsLoopback(i) || i.Equals(IPAddress.Any) || i.Equals(IPAddress.IPv6Any)) ? DnsOutcome.Sinkhole : DnsOutcome.Answered, a);
        }
        catch (SocketException e)
        {
            return (e.SocketErrorCode switch { SocketError.HostNotFound => DnsOutcome.NxDomain, SocketError.NoData => DnsOutcome.NoAddress, SocketError.TryAgain or SocketError.TimedOut => DnsOutcome.Timeout, _ => DnsOutcome.ServerFailure }, []);
        }
        catch (TimeoutException) { return (DnsOutcome.Timeout, []); }
    }

    async Task<Stream> OpenAsync(string host, IPAddress ip, int port, Guid? profile, CancellationToken ct)
    {
        if (profile is { } p && p != IEgress.Direct) return await routes.ConnectAsync(p, ip.ToString(), port, ct).ConfigureAwait(false);
        var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            if (profile is not null) egress.Bind(s, IEgress.Direct); // Otherwise the socket takes the normal route, exactly like a browser.
            await s.ConnectAsync(ip, port, ct).ConfigureAwait(false);
            return new NetworkStream(s, ownsSocket: true);
        }
        catch { s.Dispose(); throw; }
    }

    async Task<ProbeResult> ConnectAsync(SiteEvidence ev, IReadOnlyList<IPAddress> ips, Guid? profile, CancellationToken ct)
    {
        Stream? stream = null;
        IPAddress? used = null;
        bool plainHttp = false;
        double tcpMs = 0, tlsMs = 0;
        // IPv4 first, then one IPv6 address: a missing IPv6 route is common and is not a site failure.
        var order = ips.OrderBy(i => i.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(3).ToList();
        foreach (var (ip, port) in order.Select(i => (i, HttpsPort)).Append((order[0], HttpPort)))
        {
            long t = Stopwatch.GetTimestamp();
            try
            {
                using var cts = Limit(ct, TcpTimeout);
                stream = await OpenAsync(ev.Host, ip, port, profile, cts.Token).ConfigureAwait(false);
                (used, plainHttp, tcpMs) = (ip, port == HttpPort && HttpPort != HttpsPort, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                break;
            }
            catch (Exception e) when (Expected(e, ct)) { }
        }
        if (stream is null) return new(ev, new SiteTimings(), order[0].ToString());
        ev = ev with { TcpConnected = true };
        var timings = new SiteTimings { TcpMs = tcpMs };
        await using var _ = stream.ConfigureAwait(false);
        if (!plainHttp)
        {
            var errors = SslPolicyErrors.None;
            var tls = new SslStream(stream, false, (_, _, _, e) => { errors = CertificateFilter?.Invoke(ev.Host, e) ?? e; return true; });
            long t = Stopwatch.GetTimestamp();
            try
            {
                using var cts = Limit(ct, TlsTimeout);
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = ev.Host }, cts.Token).ConfigureAwait(false);
                tlsMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            }
            catch (Exception e) when (Expected(e, ct)) { return new(ev, timings, used!.ToString()); }
            timings = timings with { TlsMs = tlsMs };
            ev = ev with { TlsCompleted = true, TlsCertificateValid = errors == SslPolicyErrors.None, TlsNameMismatch = errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) };
            if (errors != SslPolicyErrors.None) return new(ev, timings, used!.ToString()); // Never send a request to an unverified server.
            stream = tls;
        }
        else ev = ev with { TlsCompleted = true };
        try
        {
            using var cts = Limit(ct, HttpTimeout);
            long t = Stopwatch.GetTimestamp();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {ev.Host}\r\nUser-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) NEXUS/1.0\r\nAccept: */*\r\nConnection: close\r\n\r\n"), cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(cts.Token).ConfigureAwait(false);
            var buf = new byte[512];
            int n = await stream.ReadAtLeastAsync(buf, 12, false, cts.Token).ConfigureAwait(false);
            timings = timings with { HttpMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds };
            var head = Encoding.ASCII.GetString(buf, 0, n);
            ev = head.StartsWith("HTTP/", StringComparison.Ordinal) && n >= 12 && int.TryParse(head.AsSpan(9, 3), out int code) ? ev with { HttpStatus = code } : ev with { HttpTimedOut = true };
        }
        catch (Exception e) when (Expected(e, ct)) { ev = ev with { HttpTimedOut = true }; }
        finally { if (stream is SslStream) await stream.DisposeAsync().ConfigureAwait(false); }
        return new(ev, timings, used!.ToString());
    }

    async Task<ProbeResult> InvestigateAsync(ProbeResult r, CancellationToken ct)
    {
        var ev = r.Evidence with { InternetReachable = await InternetReachableAsync(ct).ConfigureAwait(false) };
        if (!ev.InternetReachable) return r with { Evidence = ev };
        if (!ev.TcpConnected || ev.TlsNameMismatch || ev.SystemDns != DnsOutcome.Answered)
        {
            var answers = (await dns.CompareAsync(ev.Host, ct).ConfigureAwait(false)).Where(a => a.Encrypted).ToList();
            var good = answers.Where(a => a.Outcome == DnsOutcome.Answered).ToList();
            var alt = good.SelectMany(a => a.Addresses).Distinct().ToList();
            ev = ev with { AlternativeResolversAnswering = good.Count, AlternativeResolversNxDomain = answers.Count(a => a.Outcome == DnsOutcome.NxDomain), AlternativeAddresses = alt };
            var fresh = alt.Except(ev.SystemAddresses).Take(3).ToList();
            if (ev.SystemDns == DnsOutcome.Answered && fresh.Count > 0)
            {
                var other = (await ProbeAddressesAsync(ev.Host, fresh, ct).ConfigureAwait(false)).Evidence;
                // Reachable is not enough: a CDN answers on any address, so the certificate must match too.
                ev = ev with { TcpConnectedViaAlternative = other is { TcpConnected: true, TlsCompleted: true, TlsNameMismatch: false } };
            }
        }
        else if (!ev.TlsCompleted && r.Address is not null)
            ev = ev with { TlsWithoutNameCompleted = await HandshakeWithoutNameAsync(IPAddress.Parse(r.Address), ct).ConfigureAwait(false) };
        return r with { Evidence = ev };
    }

    async Task<bool> HandshakeWithoutNameAsync(IPAddress ip, CancellationToken ct)
    {
        try
        {
            using var cts = Limit(ct, TlsTimeout);
            using var s = await OpenAsync("", ip, HttpsPort, null, cts.Token).ConfigureAwait(false);
            using var tls = new SslStream(s, false, (_, _, _, _) => true); // Diagnostic handshake only: no data is sent or trusted.
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "" }, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (Expected(e, ct)) { return false; }
    }

    public async Task<bool> InternetReachableAsync(CancellationToken ct)
    {
        if (InternetCheck is { } check) return await check(ct).ConfigureAwait(false);
        using var cts = Limit(ct, TimeSpan.FromSeconds(4));
        var pending = Anchors.Select(async a =>
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try { await s.ConnectAsync(a, cts.Token).ConfigureAwait(false); return true; }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { return false; }
        }).ToList();
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending).ConfigureAwait(false);
            if (await done.ConfigureAwait(false)) { cts.Cancel(); return true; }
            pending.Remove(done);
        }
        ct.ThrowIfCancellationRequested();
        return false;
    }

    static CancellationTokenSource Limit(CancellationToken ct, TimeSpan t) { var c = CancellationTokenSource.CreateLinkedTokenSource(ct); c.CancelAfter(t); return c; }
    static bool Expected(Exception e, CancellationToken ct) => !ct.IsCancellationRequested && e is SocketException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or NexusException or System.ComponentModel.Win32Exception;
}
