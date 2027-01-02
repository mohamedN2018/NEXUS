namespace Nexus.Engine.Firewall;

/// <summary>How long changes of the filters take until they work. Not thread-safe; the engine holds its lock.</summary>
public sealed class Delay
{
    static readonly TimeSpan Memory = TimeSpan.FromMinutes(10);
    DateTimeOffset? _since, _late;

    /// <summary>Time until the newest change worked. Null before the first one.</summary>
    public TimeSpan? Last { get; private set; }

    /// <summary>A change was accepted. An older one that is still open keeps its time, because both are not in force yet.</summary>
    public void Changed(DateTimeOffset now) => _since ??= now;
    public TimeSpan? Waiting(DateTimeOffset now) => now - _since;
    public void Works(DateTimeOffset now)
    {
        if (_since is not { } since) return;
        (Last, _since) = (now - since, null);
        if (Last >= FirewallEngine.Slow) _late = now;
    }
    /// <summary>Without one success nobody knows whether this PC can be asked this way at all, so nothing is said before it.</summary>
    public bool Proven => Last is not null;
    /// <summary>True while a change is late, and for ten minutes after one was: the next one may be late as well.</summary>
    public bool LateRecently(DateTimeOffset now) => Proven && Waiting(now) >= FirewallEngine.Slow || now - _late < Memory;
}
