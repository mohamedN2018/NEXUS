using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.App;

/// <summary>Reconnecting pipe client. Events are raised on a background thread.</summary>
/// <param name="allowOwnUser">For tests, whose service runs without administrator rights.</param>
public sealed class NexusClient(string pipeName, bool allowOwnUser = false) : IDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<long, TaskCompletionSource<IpcMessage>> _pending = new();
    readonly SemaphoreSlim _write = new(1);
    NamedPipeClientStream? _pipe;
    long _id;

    public bool Connected { get; private set; }
    /// <summary>Another program uses the name of the service. Nothing was sent to it.</summary>
    public bool Impostor { get; private set; }
    public event Action<bool>? ConnectionChanged;
    public event Action<DashboardSnapshot>? Snapshot;
    public event Action<Notification>? Notified;

    public void Start() => _ = Task.Run(LoopAsync);

    async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                // Identification: the service may check who we are, but can never act as this user.
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
                await pipe.ConnectAsync(3000, _stop.Token);
                bool impostor = !ServicePipe.IsTrusted(pipe, allowOwnUser);
                if (impostor != Impostor) { Impostor = impostor; ConnectionChanged?.Invoke(false); }
                if (impostor) throw new IOException("The owner of the pipe is not the service.");
                _pipe = pipe;
                var reader = ReadLoopAsync(pipe);
                await SendAsync("subscribe", null, TimeSpan.FromSeconds(10));
                Set(true);
                await reader;
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException or JsonException or NexusException) { }
            catch (OperationCanceledException) { }
            _pipe = null;
            foreach (var (k, t) in _pending) if (_pending.TryRemove(k, out _)) t.TrySetException(Offline());
            Set(false);
            await Task.Delay(1500, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    static NexusException Offline() => new(Loc.T("The NEXUS service is not running."));
    void Set(bool c) { if (Connected != c) { Connected = c; ConnectionChanged?.Invoke(c); } }

    async Task ReadLoopAsync(Stream s)
    {
        while (await IpcProtocol.ReadAsync(s, IpcProtocol.MaxFrame, _stop.Token) is { } m)
        {
            if (m.Id is { } id) { if (_pending.TryRemove(id, out var t)) t.TrySetResult(m); }
            else if (m.Method == "snapshot") Snapshot?.Invoke(m.Body!.Value.Deserialize<DashboardSnapshot>(IpcProtocol.Json)!);
            else if (m.Method == "notification") Notified?.Invoke(m.Body!.Value.Deserialize<Notification>(IpcProtocol.Json)!);
        }
    }

    async Task<IpcMessage> SendAsync(string method, object? body, TimeSpan timeout)
    {
        var pipe = _pipe ?? throw Offline();
        long id = Interlocked.Increment(ref _id);
        var t = _pending[id] = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await _write.WaitAsync();
            try { await IpcProtocol.WriteAsync(pipe, new IpcMessage { Id = id, Method = method, Body = body is null ? null : JsonSerializer.SerializeToElement(body, body.GetType(), IpcProtocol.Json) }, _stop.Token); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { throw Offline(); }
            finally { _write.Release(); }
            return await t.Task.WaitAsync(timeout);
        }
        catch (TimeoutException) { throw new NexusException(Loc.T("The service did not answer in time.")); }
        finally { _pending.TryRemove(id, out _); }
    }

    public async Task<T> GetAsync<T>(string method, object? body = null, int seconds = 30)
    {
        var r = await SendAsync(method, body, TimeSpan.FromSeconds(seconds));
        if (r.Error is not null) throw new NexusException(Loc.T(r.Error));
        return r.Body is { } b ? b.Deserialize<T>(IpcProtocol.Json)! : default!;
    }

    public Task DoAsync(string method, object? body = null, int seconds = 60) => GetAsync<object?>(method, body, seconds);
    public void Dispose() { _stop.Cancel(); _pipe?.Dispose(); }
}
