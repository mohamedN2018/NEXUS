using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Connectivity;

/// <summary>Reversible changes the fixer may ask the host to make.</summary>
public interface IRecoveryActions
{
    bool PrivateDnsActive { get; }
    Task EnablePrivateDnsAsync(CancellationToken ct);
    /// <summary>Uses one resolver for this domain only.</summary>
    Task UseResolverAsync(string host, string resolverId, string reason, CancellationToken ct);
    /// <summary>Sends this domain through one profile.</summary>
    Task RouteAsync(string host, TunnelProfile profile, string reason, CancellationToken ct);
    Task RevertAsync(string host, CancellationToken ct);
    IReadOnlyList<TunnelProfile> Profiles { get; }
    void FlushDns();
}

/// <summary>Implements "Fix Connection": measure, classify, try the smallest useful change, verify it, and undo it when it does not help.</summary>
public sealed class ConnectionFixer(ISiteProber prober, IDnsService dns)
{
    public async Task<FixReport> FixAsync(string host, bool allowDns, bool allowRoute, double slowMs, IRecoveryActions actions, CancellationToken ct)
    {
        var steps = new List<FixStep>();
        void Step(string name, FixStepResult r, string detail, double? ms = null) => steps.Add(new FixStep(name, r, detail, ms));
        FixReport Report(bool ok, bool changed, FailureCause cause, string summary) => new() { Host = host, Reachable = ok, Changed = changed, Cause = cause, Summary = summary, Steps = steps };

        actions.FlushDns();
        Step("Clear DNS caches", FixStepResult.Passed, "Old answers were removed.");
        var first = await prober.ProbeAsync(host, deep: true, ct).ConfigureAwait(false);
        var (cause, detail) = SiteDiagnosis.Classify(first.Evidence);
        Describe(first, Step);

        if (cause == FailureCause.None)
        {
            if (first.Timings.TotalMs is not { } total || total < slowMs)
            {
                Step("Diagnosis", FixStepResult.Passed, detail, first.Timings.TotalMs);
                return Report(true, false, cause, "The site is working normally. No change was needed.");
            }
            Step("Diagnosis", FixStepResult.Info, $"The site works but is slow ({total:0} ms).", total);
            return await SpeedUpAsync(host, first, allowDns, actions, Step, Report, ct).ConfigureAwait(false);
        }
        Step("Diagnosis", FixStepResult.Failed, detail);

        if (SiteDiagnosis.DnsChangeCanHelp(cause))
        {
            if (await BestResolverAsync(host, Step, ct).ConfigureAwait(false) is { } best)
            {
                if (!allowDns)
                {
                    Step("Change DNS", FixStepResult.Skipped, "Not permitted for this run.");
                    return Report(false, false, cause, $"{best.Id} can reach the site. Allow DNS changes to use it.");
                }
                try
                {
                    if (!actions.PrivateDnsActive) { await actions.EnablePrivateDnsAsync(ct).ConfigureAwait(false); Step("Turn on Private DNS", FixStepResult.Passed, "Windows now uses the encrypted NEXUS DNS proxy."); }
                    await actions.UseResolverAsync(host, best.Id, detail, ct).ConfigureAwait(false);
                    actions.FlushDns();
                    if (await VerifyAsync(host, "Verify DNS change", Step, ct).ConfigureAwait(false)) return Report(true, true, cause, $"Fixed: this site now uses encrypted DNS ({best.Id}).");
                    await actions.RevertAsync(host, ct).ConfigureAwait(false);
                    Step("Undo DNS change", FixStepResult.Info, "The change did not help and was reverted.");
                }
                catch (NexusException e) { Step("Change DNS", FixStepResult.Failed, e.Message); }
            }
        }

        if (SiteDiagnosis.RouteChangeCanHelp(cause) || (SiteDiagnosis.DnsChangeCanHelp(cause) && steps.Any(s => s.Result == FixStepResult.Failed && s.Name.StartsWith("Verify", StringComparison.Ordinal))))
        {
            if (actions.Profiles.Count == 0)
            {
                Step("Try another route", FixStepResult.Skipped, "No WireGuard or proxy profile is configured.");
                return Report(false, false, cause, detail + " Add a WireGuard or proxy profile under Local VPN to give NEXUS a real alternative route.");
            }
            var working = new List<(TunnelProfile Profile, double Ms)>();
            foreach (var p in actions.Profiles)
            {
                var r = await prober.ProbeViaAsync(host, p.Id, ct).ConfigureAwait(false);
                bool ok = SiteDiagnosis.Classify(r.Evidence).Cause == FailureCause.None;
                Step($"Test route: {p.Name}", ok ? FixStepResult.Passed : FixStepResult.Failed, ok ? "The site is reachable through this route." : SiteDiagnosis.Classify(r.Evidence).Detail, r.Timings.TotalMs);
                if (ok) working.Add((p, r.Timings.TotalMs ?? double.MaxValue));
            }
            if (working.Count == 0) return Report(false, false, cause, "None of the configured routes can reach the site. It is probably down for everyone or refuses these exits.");
            var choice = working.MinBy(w => w.Ms).Profile;
            if (!allowRoute)
            {
                Step("Change route", FixStepResult.Skipped, "Not permitted for this run.");
                return Report(false, false, cause, $"The site works through {choice.Name}. Allow route changes to use it.");
            }
            try
            {
                await actions.RouteAsync(host, choice, detail, ct).ConfigureAwait(false);
                if (await VerifyAsync(host, "Verify new route", Step, ct).ConfigureAwait(false)) return Report(true, true, cause, $"Fixed: this site now goes through {choice.Name}. All other traffic is unchanged.");
                await actions.RevertAsync(host, ct).ConfigureAwait(false);
                Step("Undo route change", FixStepResult.Info, "The original connection was restored.");
            }
            catch (NexusException e) { Step("Change route", FixStepResult.Failed, e.Message); }
        }
        return Report(false, false, cause, detail);
    }

    static void Describe(ProbeResult r, Action<string, FixStepResult, string, double?> step)
    {
        var (e, t) = (r.Evidence, r.Timings);
        if (e.BlockedByLocalRule) return;
        if (!e.InternetReachable) { step("Internet connection", FixStepResult.Failed, "None of three independent servers can be reached.", null); return; }
        step("DNS lookup", e.SystemDns == DnsOutcome.Answered ? FixStepResult.Passed : FixStepResult.Failed, e.SystemDns == DnsOutcome.Answered ? string.Join(", ", e.SystemAddresses.Take(3)) : Text(e.SystemDns), t.DnsMs);
        if (e.SystemDns != DnsOutcome.Answered) return;
        step("TCP connection", e.TcpConnected ? FixStepResult.Passed : FixStepResult.Failed, r.Address ?? "", t.TcpMs);
        if (!e.TcpConnected) return;
        step("TLS handshake", e is { TlsCompleted: true, TlsCertificateValid: true } ? FixStepResult.Passed : FixStepResult.Failed, e.TlsNameMismatch ? "The certificate belongs to another site." : e.TlsCompleted ? e.TlsCertificateValid ? "Certificate valid" : "Certificate not valid" : "The handshake was interrupted.", t.TlsMs);
        if (e is { TlsCompleted: true, TlsCertificateValid: true })
            step("HTTP response", e.HttpStatus is { } c && c < 500 && c != 451 ? FixStepResult.Passed : FixStepResult.Failed, e.HttpStatus is { } s ? $"HTTP {s}" : "No response in time.", t.HttpMs);
    }

    async Task<bool> VerifyAsync(string host, string name, Action<string, FixStepResult, string, double?> step, CancellationToken ct)
    {
        var r = await prober.ProbeAsync(host, deep: false, ct).ConfigureAwait(false);
        var (cause, detail) = SiteDiagnosis.Classify(r.Evidence);
        step(name, cause == FailureCause.None ? FixStepResult.Passed : FixStepResult.Failed, detail, r.Timings.TotalMs);
        return cause == FailureCause.None;
    }

    sealed record Candidate(string Id, double Ms);

    /// <summary>Only an address that completes a verified handshake for this very site counts as working.</summary>
    async Task<Candidate?> BestResolverAsync(string host, Action<string, FixStepResult, string, double?> step, CancellationToken ct)
    {
        var answers = (await dns.CompareAsync(host, ct).ConfigureAwait(false)).Where(a => a.Encrypted).ToList();
        var tested = await Task.WhenAll(answers.Where(a => a.Outcome == DnsOutcome.Answered).Select(async a =>
        {
            var r = await prober.ProbeAddressesAsync(host, a.Addresses, ct).ConfigureAwait(false);
            return (Answer: a, Ok: SiteDiagnosis.Classify(r.Evidence).Cause == FailureCause.None, Ms: a.Ms + (r.Timings.TotalMs ?? 0));
        })).ConfigureAwait(false);
        foreach (var a in answers)
        {
            var t = tested.FirstOrDefault(x => x.Answer == a);
            step($"Test DNS: {a.Resolver}", t.Ok ? FixStepResult.Passed : FixStepResult.Failed, a.Outcome != DnsOutcome.Answered ? a.Error ?? Text(a.Outcome) : t.Ok ? "Its address works." : "Its address does not work either.", t.Ok ? t.Ms : null);
        }
        var ok = tested.Where(x => x.Ok).ToList();
        return ok.Count == 0 ? null : new Candidate(ok.MinBy(x => x.Ms).Answer.Resolver, ok.Min(x => x.Ms));
    }

    async Task<FixReport> SpeedUpAsync(string host, ProbeResult first, bool allowDns, IRecoveryActions actions, Action<string, FixStepResult, string, double?> step, Func<bool, bool, FailureCause, string, FixReport> report, CancellationToken ct)
    {
        double now = first.Timings.TotalMs!.Value;
        // When the server itself is slow to answer, no resolver or address can help.
        if (first.Timings.HttpMs > now * 0.7) return report(true, false, FailureCause.None, $"The site is slow because its server takes {first.Timings.HttpMs:0} ms to respond. NEXUS cannot speed up the server.");
        var best = await BestResolverAsync(host, step, ct).ConfigureAwait(false);
        if (best is null || best.Ms > now * 0.6 || now - best.Ms < 200) return report(true, false, FailureCause.None, "The site is slow, but no tested DNS provider gives a clearly faster address.");
        if (!allowDns || !actions.PrivateDnsActive) return report(true, false, FailureCause.None, $"{best.Id} gives a faster address ({best.Ms:0} ms instead of {now:0} ms). Turn on Private DNS and allow DNS changes to use it.");
        await actions.UseResolverAsync(host, best.Id, "Faster address", ct).ConfigureAwait(false);
        actions.FlushDns();
        var after = await prober.ProbeAsync(host, false, ct).ConfigureAwait(false);
        if (after.Timings.TotalMs < now * 0.8) { step("Verify DNS change", FixStepResult.Passed, "The site responds faster.", after.Timings.TotalMs); return report(true, true, FailureCause.None, $"Improved from {now:0} ms to {after.Timings.TotalMs:0} ms."); }
        await actions.RevertAsync(host, ct).ConfigureAwait(false);
        step("Undo DNS change", FixStepResult.Info, "There was no real improvement, so the change was reverted.", after.Timings.TotalMs);
        return report(true, false, FailureCause.None, "The site is slow, and changing DNS did not improve it.");
    }

    static string Text(DnsOutcome o) => o switch
    {
        DnsOutcome.NxDomain => "Domain not found", DnsOutcome.Sinkhole => "False answer", DnsOutcome.Timeout => "The DNS server did not answer in time.",
        DnsOutcome.ServerFailure => "The DNS server returned an error.", DnsOutcome.NoAddress => "The domain has no IPv4 or IPv6 address.", _ => "Not tested",
    };
}
