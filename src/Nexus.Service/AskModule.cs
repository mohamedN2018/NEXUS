using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Firewall;
using Nexus.Engine.Security;
using Nexus.Infrastructure;

namespace Nexus.Service;

/// <summary>What NEXUS remembers about the file of an allowed program, to notice when it becomes another one.</summary>
public sealed record ProgramTrust(string Path, string? Publisher, DateTime Changed, long Length, string? Sha256);

/// <summary>
/// Asks before a program connects for the first time, and locks the internet. Without a kernel driver a connection cannot
/// wait for the answer: the first attempt is blocked, and the program connects by itself again after a yes.
/// </summary>
public sealed class AskModule(NexusCore core, FirewallEngine firewall, IRepository repo, INotifier notifier, DomainMap domains, SecurityModule security, TimeProvider time, ILogger<AskModule> log) : IServiceModule
{
    const string TrustKind = "program", LockKind = "lock";
    const int MaxQuestions = 20;
    static readonly TimeSpan CheckFiles = TimeSpan.FromMinutes(1), Forget = TimeSpan.FromMinutes(30);

    readonly object _gate = new();
    readonly Dictionary<string, ConnectionQuestion> _questions = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase), _forNow = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ProgramTrust> _trust = new(StringComparer.OrdinalIgnoreCase);
    readonly Channel<BlockedConnection> _new = Channel.CreateBounded<BlockedConnection>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropWrite });
    readonly Dictionary<string, DateTimeOffset> _asked = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _files = new(1, 1);
    volatile InternetLock? _lock;
    Timer? _unlock;
    DateTimeOffset _nextCheck, _nextRun;

    bool Chosen => core.Settings.FirewallPolicy != FirewallPolicy.AllowByDefault;

    public void Register(IpcMethods m)
    {
        m.Act<PolicyRequest>("firewall.policy", async (r, ct) => { await SetPolicyAsync(r.Policy, ct); return null; });
        m.Act<AllowRequest>("firewall.allow", async (r, ct) => { await AllowAsync(r.Path, r.Allowed, ct); return null; });
        m.Act<AnswerRequest>("ask.answer", async (r, ct) => { await AnswerAsync(r, ct); return null; });
        m.Do<LockRequest>("lock.set", SetLock);
    }

    public Task StartAsync(CancellationToken ct)
    {
        foreach (var t in repo.LoadAll<ProgramTrust>(TrustKind)) _trust[t.Path] = t;
        core.Questions = () => { lock (_gate) return [.. _questions.Values.OrderBy(q => q.At)]; };
        core.Lock = () => _lock;
        core.Restoring += () => SetLock(new LockRequest(false));
        firewall.Blocked += OnBlocked;
        _ = Task.Run(async () => { await foreach (var b in _new.Reader.ReadAllAsync(ct)) try { await JudgeAsync(b, ct); } catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A question could not be prepared: {Reason}", e.Message); } }, ct);
        // A lock outlives a restart, or restarting the PC would be the way around it.
        if (repo.LoadAll<InternetLock>(LockKind).FirstOrDefault() is { } l)
            if (l.Until is { } u && u <= time.GetUtcNow()) repo.Delete(LockKind, "current");
            else try { Apply(l); } catch (NexusException e) { log.LogError("The internet lock is not back: {Reason}", e.Message); }
        return Task.CompletedTask;
    }

    // ---- Policy ----------------------------------------------------------------------------------------------------

    /// <summary>Everything that has used the network so far keeps working, so that turning this on breaks nothing.</summary>
    internal async Task SetPolicyAsync(FirewallPolicy policy, CancellationToken ct)
    {
        var known = policy == FirewallPolicy.AllowByDefault || Chosen ? [] : core.Monitor.Applications().Select(a => a.ExecutablePath).Concat(repo.LoadAll<KnownApp>("app").Select(a => a.Key)).Where(AppPath.IsLocal).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(p => core.Monitor.AccessLookup(p).Access == AppAccess.Allowed).Where(File.Exists).Take(1500).ToList();
        await core.SetPolicyAsync(policy, known, ct);
        lock (_gate) { _questions.Clear(); _refused.Clear(); }
        _nextCheck = default; // Remember their files now.
        core.PushSnapshot();
    }

    async Task AllowAsync(string path, bool allowed, CancellationToken ct)
    {
        if (!AppPath.IsLocal(path)) throw new NexusException("Application path must be a full path.");
        await core.SetAllowedAsync(path, allowed, ct);
        if (allowed) Remember(path); else Drop(path);
        lock (_gate) _questions.Remove(path);
    }

    // ---- Questions -------------------------------------------------------------------------------------------------

    void OnBlocked(BlockedConnection b)
    {
        if (b.Reason != FilterCompiler.Unanswered || b.Application is not { } path || !AppPath.IsLocal(path)) return;
        lock (_gate)
        {
            if (_refused.Contains(path)) return;
            if (_questions.TryGetValue(path, out var q)) { _questions[path] = q with { Attempts = q.Attempts + 1 }; return; }
            // The same program often tries several addresses at once.
            if (_asked.TryGetValue(path, out var at) && time.GetUtcNow() - at < TimeSpan.FromSeconds(5)) return;
            if (_asked.Count > 1000) _asked.Clear();
            _asked[path] = time.GetUtcNow();
        }
        _new.Writer.TryWrite(b);
    }

    async Task JudgeAsync(BlockedConnection b, CancellationToken ct)
    {
        string path = b.Application!;
        if (core.Settings.FirewallPolicy != FirewallPolicy.Ask || !File.Exists(path)) return;
        bool changed;
        lock (_gate) changed = _changed.Contains(path);
        if (!changed && SignatureCheck.IsWindows(path)) { await LetAsync(path, "Part of Windows", ct); return; }
        var publisher = SignatureCheck.Publisher(path);
        // An update often moves a program into a new folder. The same name from the same signed publisher is the same program.
        if (!changed && publisher is not null && SameProgram(path, publisher)) { await LetAsync(path, "The same program from the same publisher, after an update", ct); return; }
        lock (_gate)
        {
            if (_questions.Count >= MaxQuestions) _questions.Remove(_questions.Values.MinBy(q => q.At)!.Path);
            _questions[path] = new ConnectionQuestion
            {
                Path = path, Name = NameOf(path), Publisher = publisher, Address = b.RemoteAddress, Domain = System.Net.IPAddress.TryParse(b.RemoteAddress, out var ip) ? domains.Find(ip) : null,
                Port = b.RemotePort, Protocol = b.Protocol, At = time.GetUtcNow(), Changed = changed,
            };
        }
        core.PushSnapshot();
    }

    async Task LetAsync(string path, string why, CancellationToken ct)
    {
        await core.SetAllowedAsync(path, true, ct);
        Remember(path);
        repo.AddAudit("Allowed programs", $"{why}: {path}");
    }

    bool SameProgram(string path, string publisher)
    {
        var name = Path.GetFileName(path);
        lock (_gate) return core.Settings.AllowedApps.Any(a => Path.GetFileName(a).Equals(name, StringComparison.OrdinalIgnoreCase) && _trust.TryGetValue(a, out var t) && t.Publisher == publisher);
    }

    static string NameOf(string path)
    {
        try { if (FileVersionInfo.GetVersionInfo(path) is { FileDescription: { } d } && d.Trim() is { Length: > 1 and <= 80 } x) return x; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    async Task AnswerAsync(AnswerRequest r, CancellationToken ct)
    {
        if (!AppPath.IsLocal(r.Path) || !File.Exists(r.Path)) { lock (_gate) _questions.Remove(r.Path); throw new NexusException("The application file was not found."); }
        switch (r.Allow, r.For)
        {
            case (true, AnswerFor.Always): await core.SetAccessAsync(new SetAccessRequest(r.Path, AppAccess.Allowed, null), ct); Remember(r.Path); break;
            case (true, AnswerFor.Hour): core.AllowForAnHour(r.Path); break;
            case (true, _): lock (_gate) _forNow.Add(r.Path); PushForNow(); break;
            case (false, AnswerFor.Always): await core.SetAccessAsync(new SetAccessRequest(r.Path, AppAccess.Blocked, null), ct); break;
            case (false, AnswerFor.Hour): await core.SetAccessAsync(new SetAccessRequest(r.Path, AppAccess.Paused, 60), ct); break;
            default: lock (_gate) _refused.Add(r.Path); break;
        }
        lock (_gate) { _questions.Remove(r.Path); if (r.Allow) { _changed.Remove(r.Path); _refused.Remove(r.Path); } }
        core.PushSnapshot();
    }

    void PushForNow() { List<string> now; lock (_gate) now = [.. _forNow]; core.AllowForNow(now); }

    // ---- Files of allowed programs ---------------------------------------------------------------------------------

    public Task TickAsync(DateTimeOffset now, CancellationToken ct)
    {
        lock (_gate) foreach (var q in _questions.Values.Where(q => now - q.At > Forget).ToList()) _questions.Remove(q.Path); // The next attempt asks again.
        if (now >= _nextRun)
        {
            _nextRun = now.AddSeconds(20);
            bool ended = false;
            lock (_gate)
                foreach (var set in new[] { _forNow, _refused })
                    foreach (var p in set.Where(p => !Runs(p)).ToList()) { set.Remove(p); ended |= set == _forNow; }
            if (ended) PushForNow();
        }
        if (!Chosen || now < _nextCheck || !_files.Wait(0, ct)) return Task.CompletedTask;
        _nextCheck = now + CheckFiles;
        _ = Task.Run(async () => { try { await CheckAsync(ct); } catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Program files could not be compared: {Reason}", e.Message); } finally { _files.Release(); } }, CancellationToken.None);
        return Task.CompletedTask;
    }

    static bool Runs(string path)
    {
        var all = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
        foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }

    async Task CheckAsync(CancellationToken ct)
    {
        foreach (var path in core.Settings.AllowedApps.ToList())
        {
            var f = new FileInfo(path);
            if (!f.Exists) continue; // Uninstalled, or on a drive that is not there now.
            ProgramTrust? old;
            lock (_gate) old = _trust.GetValueOrDefault(path);
            if (old is null) { Remember(path); continue; }
            if (old.Changed == f.LastWriteTimeUtc && old.Length == f.Length) continue;
            var now = Read(path);
            if (now is null) continue;
            if (Same(old, now) || SignatureCheck.IsWindows(path)) { Store(now); continue; }
            lock (_gate) _changed.Add(path);
            await core.SetAllowedAsync(path, false, ct);
            Drop(path);
            security.Raise(AlertKind.ChangedProgram, path, "", TimeSpan.Zero);
        }
    }

    /// <summary>An update by the same publisher changes the file and nothing else. Without a signature only the same content counts.</summary>
    public static bool Same(ProgramTrust old, ProgramTrust now) => old.Publisher is not null ? old.Publisher == now.Publisher : old.Sha256 is not null && old.Sha256 == now.Sha256;

    static ProgramTrust? Read(string path)
    {
        try
        {
            var f = new FileInfo(path);
            var publisher = SignatureCheck.Publisher(path);
            string? hash = null;
            if (publisher is null) { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); hash = Convert.ToHexString(SHA256.HashData(s)); }
            return new ProgramTrust(path, publisher, f.LastWriteTimeUtc, f.Length, hash);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } // Being replaced right now, for example.
    }
    void Remember(string path) { if (Read(path) is { } t) Store(t); }
    void Store(ProgramTrust t) { lock (_gate) _trust[t.Path] = t; repo.Upsert(TrustKind, t.Path.ToLowerInvariant(), t); }
    void Drop(string path) { lock (_gate) _trust.Remove(path); repo.Delete(TrustKind, path.ToLowerInvariant()); }

    // ---- Internet lock ---------------------------------------------------------------------------------------------

    void SetLock(LockRequest r)
    {
        if (!r.On)
        {
            if (_lock is null) return;
            firewall.SetLock(false);
            _lock = null;
            _unlock?.Dispose();
            repo.Delete(LockKind, "current");
            repo.AddAudit("Internet lock", "off");
        }
        else
        {
            if (r.Minutes is not (null or (> 0 and <= 1440))) throw new NexusException("The lock can last at most one day.");
            var now = time.GetUtcNow();
            var l = new InternetLock(now, r.Minutes is { } m ? now.AddMinutes(m) : null);
            Apply(l);
            repo.Upsert(LockKind, "current", l);
            repo.AddAudit("Internet lock", l.Until is { } u ? $"until {u.LocalDateTime:g}" : "on");
        }
        core.PushSnapshot();
    }

    void Apply(InternetLock l)
    {
        firewall.SetLock(true);
        _lock = l;
        _unlock?.Dispose();
        if (l.Until is { } u) _unlock = new Timer(_ => End(l), null, TimeSpan.FromMilliseconds(Math.Max(100, (u - time.GetUtcNow()).TotalMilliseconds)), Timeout.InfiniteTimeSpan);
    }

    void End(InternetLock l)
    {
        if (_lock != l) return;
        try { SetLock(new LockRequest(false)); notifier.Publish(NotificationKind.NetworkRestored, "The internet is on again", "The time of the internet lock is over."); }
        catch (NexusException e) { log.LogError("The internet lock could not end, trying again: {Reason}", e.Message); _unlock = new Timer(_ => End(l), null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan); }
    }

    public IEnumerable<FeatureStatus> Features() => _lock is not null ? [new("lock", FeatureState.Attention, "The internet lock is on.")] : [];
    public void Stop() => _unlock?.Dispose();
}
