using System.Text.Json;
using Nexus.Application;

namespace Nexus.Service;

/// <summary>A feature that plugs into the service: it adds its commands and gets regular time slices.</summary>
public interface IServiceModule
{
    void Register(IpcMethods m);
    Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    /// <summary>Called about every second while a window is open and every five seconds otherwise.</summary>
    Task TickAsync(DateTimeOffset now, CancellationToken ct) => Task.CompletedTask;
    /// <summary>Tunnel or engine state changed. Runs inside the tunnel's lock, so it must be quick and must not start or stop it.</summary>
    void OnTunnelChanged() { }
    void Stop() { }
    /// <summary>State of the sections this module stands for. Called with every snapshot, so it only reads fields.</summary>
    IEnumerable<FeatureStatus> Features() => [];
}

/// <summary>Command table of the pipe. "Act" and "Do" change something and therefore need an administrator.</summary>
public sealed class IpcMethods
{
    readonly Dictionary<string, (bool Changes, Func<JsonElement?, CancellationToken, Task<object?>> Run)> _all = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, (bool Changes, Func<JsonElement?, CancellationToken, Task<object?>> Run)> All => _all;

    static T Arg<T>(JsonElement? e) => e is { } x && x.Deserialize<T>(IpcProtocol.Json) is { } v ? v : throw new NexusException("The request is missing its data.");
    public void Read(string n, Func<object?> f) => _all.Add(n, (false, (_, _) => Task.FromResult(f())));
    public void ReadArg<T>(string n, Func<T, object?> f) => _all.Add(n, (false, (e, _) => Task.FromResult(f(Arg<T>(e)))));
    public void Act<T>(string n, Func<T, CancellationToken, Task<object?>> f) => _all.Add(n, (true, (e, ct) => f(Arg<T>(e), ct)));
    public void Act(string n, Func<CancellationToken, Task<object?>> f) => _all.Add(n, (true, (_, ct) => f(ct)));
    public void Do<T>(string n, Action<T> f) => _all.Add(n, (true, (e, _) => { f(Arg<T>(e)); return Task.FromResult<object?>(null); }));
}
