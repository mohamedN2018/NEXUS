namespace Nexus.Domain;

/// <summary>Where a connection attempt broke. Each value maps to different evidence, see <see cref="SiteDiagnosis"/>.</summary>
public enum FailureCause
{
    None,
    /// <summary>This PC has no working internet connection.</summary>
    Offline,
    /// <summary>The configured resolver failed or timed out while others answered.</summary>
    DnsFailure,
    /// <summary>The configured resolver returned a false answer (NXDOMAIN or sinkhole) while encrypted resolvers agree on real addresses.</summary>
    DnsBlocked,
    DomainNotFound,
    /// <summary>TCP to the site's addresses fails while the internet works: IP blocking or a routing problem.</summary>
    IpBlockedOrUnroutable,
    /// <summary>TCP connects but TLS is cut only when the site name is sent.</summary>
    TlsNameFiltering,
    TlsFailure,
    /// <summary>The certificate does not belong to the site: a block page or captive portal.</summary>
    CertificateMismatch,
    /// <summary>A NEXUS rule on this PC blocks the site.</summary>
    LocalRule,
    ServerError,
    ServerRefused,
    HttpTimeout,
}

public enum SiteStatus { Unknown, Up, Slow, Down }

public sealed record SiteTimings
{
    public double? DnsMs { get; init; }
    public double? TcpMs { get; init; }
    public double? TlsMs { get; init; }
    public double? HttpMs { get; init; }
    public double? TotalMs => DnsMs is null && TcpMs is null && TlsMs is null && HttpMs is null
        ? null : (DnsMs ?? 0) + (TcpMs ?? 0) + (TlsMs ?? 0) + (HttpMs ?? 0);
}

public sealed record SiteCheck
{
    public required string Host { get; init; }
    public required DateTimeOffset At { get; init; }
    public required SiteStatus Status { get; init; }
    public required SiteTimings Timings { get; init; }
    public FailureCause Cause { get; init; }
    public string? Detail { get; init; }
    public int? HttpStatus { get; init; }
    public string Route { get; init; } = "Direct";
    public string? Address { get; init; }
}

public sealed record WebsiteEntry
{
    public required string Host { get; init; }
    public int IntervalSeconds { get; init; } = 300;
    public SiteCheck? Last { get; init; }
    public DateTimeOffset? LastSuccess { get; init; }
    public int? HealthScore { get; init; }
    public double? UptimePercent { get; init; }
    public double? MedianMs { get; init; }
}

/// <summary>Raw observations gathered by the prober; classification is a pure function over this record.</summary>
public sealed record SiteEvidence
{
    public required string Host { get; init; }
    public bool InternetReachable { get; init; } = true;
    public bool BlockedByLocalRule { get; init; }
    public DnsOutcome SystemDns { get; init; }
    public IReadOnlyList<string> SystemAddresses { get; init; } = [];
    public int AlternativeResolversAnswering { get; init; }
    public int AlternativeResolversNxDomain { get; init; }
    public IReadOnlyList<string> AlternativeAddresses { get; init; } = [];
    public bool TcpConnected { get; init; }
    /// <summary>TCP result when using addresses from an encrypted resolver; null when not tested.</summary>
    public bool? TcpConnectedViaAlternative { get; init; }
    public bool TlsCompleted { get; init; }
    public bool TlsCertificateValid { get; init; } = true;
    public bool TlsNameMismatch { get; init; }
    /// <summary>Whether a handshake to the same address without the site name succeeded; null when not tested.</summary>
    public bool? TlsWithoutNameCompleted { get; init; }
    public int? HttpStatus { get; init; }
    public bool HttpTimedOut { get; init; }
}

public enum DnsOutcome { NotTested, Answered, NxDomain, Sinkhole, Timeout, ServerFailure, NoAddress }

public static class SiteDiagnosis
{
    public static (FailureCause Cause, string Detail) Classify(SiteEvidence e)
    {
        if (e.BlockedByLocalRule) return (FailureCause.LocalRule, "A NEXUS firewall rule on this PC blocks this domain.");
        if (!e.InternetReachable) return (FailureCause.Offline, "This PC has no working internet connection.");

        bool systemDnsOk = e.SystemDns == DnsOutcome.Answered;
        if (!systemDnsOk && e.SystemDns != DnsOutcome.NotTested)
        {
            if (e.AlternativeResolversAnswering > 0)
                return e.SystemDns is DnsOutcome.NxDomain or DnsOutcome.Sinkhole
                    ? (FailureCause.DnsBlocked, $"The current DNS server returned a false answer, but {e.AlternativeResolversAnswering} encrypted resolver(s) found real addresses.")
                    : (FailureCause.DnsFailure, $"The current DNS server did not answer, but {e.AlternativeResolversAnswering} encrypted resolver(s) did.");
            if (e.SystemDns == DnsOutcome.NxDomain || e.AlternativeResolversNxDomain > 0)
                return (FailureCause.DomainNotFound, "No DNS server knows this domain. Check the spelling.");
            return (FailureCause.DnsFailure, "No DNS server answered for this domain.");
        }

        if (!e.TcpConnected)
        {
            // Different answers and only the encrypted ones work: the system answer was forged with a routable address.
            if (e.TcpConnectedViaAlternative == true)
                return (FailureCause.DnsBlocked, "The address from the current DNS server is unreachable, but the address from an encrypted resolver works.");
            return (FailureCause.IpBlockedOrUnroutable, "The site's addresses do not accept connections while the rest of the internet works: IP blocking, a routing fault, or the server is down. DNS changes cannot fix this.");
        }
        if (e.TlsNameMismatch)
            return (FailureCause.CertificateMismatch, "Something else answered in place of the site, typically a block page or a Wi-Fi sign-in page.");
        if (!e.TlsCompleted)
            return e.TlsWithoutNameCompleted == true
                ? (FailureCause.TlsNameFiltering, "The connection is cut only when the site name is sent: name-based (SNI) filtering. DNS changes cannot fix this; a real tunnel or proxy can.")
                : (FailureCause.TlsFailure, "The server accepted the connection but the encrypted handshake failed.");
        if (!e.TlsCertificateValid) return (FailureCause.TlsFailure, "The site's certificate is not valid. The site owner must fix this.");
        if (e.HttpTimedOut) return (FailureCause.HttpTimeout, "The server accepted the connection but did not respond in time.");
        if (e.HttpStatus >= 500) return (FailureCause.ServerError, $"The server reported an error (HTTP {e.HttpStatus}). Only the site owner can fix this.");
        if (e.HttpStatus is 451) return (FailureCause.ServerRefused, "The server refuses to serve this region for legal reasons (HTTP 451).");
        // 401/403/405/429 still prove that the site is reachable, so they are not failures.
        return (FailureCause.None, "The site is reachable.");
    }

    public static bool RouteChangeCanHelp(FailureCause c) =>
        c is FailureCause.IpBlockedOrUnroutable or FailureCause.TlsNameFiltering or FailureCause.CertificateMismatch
          or FailureCause.TlsFailure or FailureCause.HttpTimeout or FailureCause.ServerRefused;

    public static bool DnsChangeCanHelp(FailureCause c) => c is FailureCause.DnsBlocked or FailureCause.DnsFailure or FailureCause.CertificateMismatch;
}

public static class HealthScore
{
    /// <summary>0-100 from recent checks: 70% availability, 30% speed. Null with no data.</summary>
    public static int? ForSite(IReadOnlyCollection<SiteCheck> recent, double slowThresholdMs)
    {
        var known = recent.Where(c => c.Status != SiteStatus.Unknown && c.Cause != FailureCause.Offline).ToList();
        if (known.Count == 0) return null;
        double availability = known.Count(c => c.Status != SiteStatus.Down) / (double)known.Count;
        var times = known.Where(c => c.Status != SiteStatus.Down && c.Timings.TotalMs is not null).Select(c => c.Timings.TotalMs!.Value).ToList();
        double speed = times.Count == 0 ? 0 : Math.Clamp(1.5 - Median(times) / (2 * slowThresholdMs), 0, 1);
        return (int)Math.Round(availability * 70 + (availability > 0 ? speed * 30 : 0));
    }

    /// <summary>Overall score. Components without data are left out instead of being guessed.</summary>
    public static int? ForNetwork(bool? internetUp, double? dnsLatencyMs, double? retransmitPercent, double? sitesUpPercent)
    {
        if (internetUp is null) return null;
        if (internetUp == false) return 0;
        double weight = 40, sum = 40;
        void Add(double w, double v) { weight += w; sum += w * Math.Clamp(v, 0, 1); }
        if (dnsLatencyMs is { } d) Add(20, 1 - (d - 30) / 470);
        if (retransmitPercent is { } r) Add(20, 1 - r / 5);
        if (sitesUpPercent is { } s) Add(20, s / 100);
        return (int)Math.Round(sum / weight * 100);
    }

    public static double Median(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        return a.Length == 0 ? 0 : a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
    }
}

public enum FixStepResult { Info, Passed, Failed, Skipped }
public sealed record FixStep(string Name, FixStepResult Result, string Detail, double? Ms = null);

public sealed record FixReport
{
    public required string Host { get; init; }
    public required bool Reachable { get; init; }
    public required bool Changed { get; init; }
    public required FailureCause Cause { get; init; }
    public required string Summary { get; init; }
    public required IReadOnlyList<FixStep> Steps { get; init; }
}

/// <summary>A change NEXUS made for one site. Every override can be reverted from the UI.</summary>
public sealed record SiteOverride
{
    public required string Host { get; init; }
    /// <summary>Resolver used for this domain instead of the default one.</summary>
    public string? ResolverId { get; init; }
    public Guid? ProfileId { get; init; }
    public string? RouteName { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string Reason { get; init; }
}
