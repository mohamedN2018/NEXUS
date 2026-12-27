using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Claims;
using System.Security.Principal;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Domain;
using Nexus.Engine.Monitoring;

namespace Nexus.Service;

public sealed record IpcOptions(string PipeName);

/// <summary>
/// Local pipe between the privileged service and the unprivileged UI. Network logons are refused, reading needs an
/// interactive user, and every change needs a member of the local Administrators group.
/// </summary>
public sealed class IpcServer(NexusCore core, INotifier notifier, IpcOptions options, ILogger<IpcServer> log)
{
    const int MaxClients = 16;
    static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    readonly ConcurrentDictionary<int, Client> _clients = new();
    readonly Dictionary<string, (bool Changes, Func<JsonElement?, CancellationToken, Task<object?>> Run)> _methods = Build(core);
    int _next;

    sealed record Client(Channel<IpcMessage> Out) { public bool Subscribed; }

    static Dictionary<string, (bool, Func<JsonElement?, CancellationToken, Task<object?>>)> Build(NexusCore c)
    {
        var m = new Dictionary<string, (bool, Func<JsonElement?, CancellationToken, Task<object?>>)>(StringComparer.Ordinal);
        static T Arg<T>(JsonElement? e) => e is { } x && x.Deserialize<T>(IpcProtocol.Json) is { } v ? v : throw new NexusException("The request is missing its data.");
        void Read(string n, Func<object?> f) => m[n] = (false, (_, _) => Task.FromResult(f()));
        void ReadArg<T>(string n, Func<T, object?> f) => m[n] = (false, (e, _) => Task.FromResult(f(Arg<T>(e))));
        void Act<T>(string n, Func<T, CancellationToken, Task<object?>> f) => m[n] = (true, (e, ct) => f(Arg<T>(e), ct));
        void Do<T>(string n, Action<T> f) => m[n] = (true, (e, _) => { f(Arg<T>(e)); return Task.FromResult<object?>(null); });

        Read("snapshot", c.Snapshot);
        Read("samples", c.Monitor.Samples);
        Read("connections", c.Monitor.Connections);
        Read("apps", c.Monitor.Applications);
        Do<SetAccessRequest>("app.access", c.SetAccess);
        ReadArg<HistoryQuery>("history.connections", c.Repository.QueryConnections);
        ReadArg<HistoryQuery>("history.dns", c.Repository.QueryDns);
        ReadArg<HistoryQuery>("history.blocked", c.Repository.QueryBlocked);
        ReadArg<LimitRequest>("history.audit", r => c.Repository.QueryAudit(r.Limit));
        ReadArg<LimitRequest>("history.notifications", r => c.Repository.QueryNotifications(r.Limit));
        ReadArg<LimitRequest>("history.usage", r => c.Repository.QueryUsage(DateTimeOffset.UtcNow.AddHours(-r.Limit)));

        Read("sites", () => c.Sites.Sites);
        Act<AddSiteRequest>("site.add", (r, _) => Task.FromResult<object?>(c.Sites.Add(r.Host, r.IntervalSeconds)));
        Do<HostRequest>("site.remove", r => c.Sites.Remove(r.Host));
        Act<HostRequest>("site.check", async (r, ct) => DomainPattern.TryNormalizeHost(r.Host, out var h) ? await c.Sites.CheckAsync(h, ct) : throw new NexusException("Enter a valid website address, for example example.com."));
        ReadArg<HostRequest>("site.history", r => c.Repository.QuerySiteChecks(r.Host, 200));
        Act<FixRequest>("site.fix", async (r, ct) => await c.FixAsync(r, ct));
        Read("overrides", () => c.Overrides);
        Act<HostRequest>("override.revert", async (r, ct) => { await c.RevertAsync(r.Host, ct); return null; });
        Act<HostRequest>("dns.compare", async (r, ct) => DomainPattern.TryNormalizeHost(r.Host, out var h) ? await c.DnsEngine.CompareAsync(h, ct) : throw new NexusException("Enter a valid domain."));

        m["dns.health"] = (true, async (_, ct) => { await c.DnsEngine.CheckHealthAsync(ct); return c.DnsEngine.Status; });
        m["dns.flush"] = (true, (_, _) => { c.DnsEngine.FlushCache(); return Task.FromResult<object?>(null); });
        m["leaks.test"] = (true, async (_, ct) => await c.TestLeaksAsync(ct));
        m["publicip.refresh"] = (true, async (_, _) => await c.RefreshPublicIpAsync());

        Read("settings", () => c.Settings);
        Act<NexusSettings>("settings.save", async (s, ct) => { await c.UpdateSettingsAsync(s, ct); return c.Settings; });
        Act<SetModeRequest>("mode.set", async (r, ct) => { await c.SetModeAsync(r.Mode, ct); return null; });
        m["network.restore"] = (true, async (_, _) => { await c.RestoreNetworkAsync(); return null; });

        Read("rules", () => c.Rules);
        Do<FirewallRule>("rule.save", c.SaveRule);
        Do<IdRequest>("rule.delete", r => c.DeleteRule(r.Id));

        Read("profiles", () => c.Profiles);
        Act<ImportWireGuardRequest>("profile.import", (r, _) => Task.FromResult<object?>(c.ImportWireGuard(r)));
        Act<SaveProxyRequest>("profile.proxy", (r, _) => Task.FromResult<object?>(c.SaveProxy(r)));
        Do<IdRequest>("profile.delete", r => c.DeleteProfile(r.Id));
        Act<IdRequest>("profile.test", async (r, ct) => await c.TestProfileAsync(r.Id, ct));
        Read("routing", () => c.RoutingRules);
        Act<RoutingRule>("routing.save", async (r, ct) => { await c.SaveRoutingRuleAsync(r, ct); return null; });
        Act<IdRequest>("routing.delete", async (r, ct) => { await c.DeleteRoutingRuleAsync(r.Id, ct); return null; });

        Read("lan.subnets", LanScanner.Subnets);
        Read("lan.devices", () => c.Devices);
        Act<LanScanRequest>("lan.scan", async (r, ct) => await c.ScanAsync(r.Subnet, ct));
        return m;
    }

    static PipeSecurity Security()
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        foreach (var sid in new[] { new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), Admins, WindowsIdentity.GetCurrent().User! })
            s.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        return s;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        core.SnapshotReady += s => Broadcast("snapshot", s);
        notifier.Published += n => Broadcast("notification", n);
        bool first = true;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                // FirstPipeInstance: refuse to start if another program already squats on the name.
                pipe = NamedPipeServerStreamAcl.Create(options.PipeName, PipeDirection.InOut, MaxClients, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0), 64 * 1024, 64 * 1024, Security());
                first = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogError(e, "IPC pipe could not be created"); await Task.Delay(2000, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); continue; }
            try { await pipe.WaitForConnectionAsync(ct); }
            catch (Exception e) when (e is OperationCanceledException or IOException) { await pipe.DisposeAsync(); continue; }
            _ = Task.Run(() => ServeAsync(pipe, ct), ct);
        }
    }

    void Broadcast<T>(string name, T body)
    {
        var targets = _clients.Values.Where(c => c.Subscribed).ToList();
        if (targets.Count == 0) return;
        var msg = new IpcMessage { Method = name, Body = JsonSerializer.SerializeToElement(body, IpcProtocol.Json) };
        foreach (var c in targets) c.Out.Writer.TryWrite(msg);
    }

    enum Role { Reader, Administrator, Elevated }

    /// <summary>
    /// Reads the caller's token on a separate thread that ends right away. Impersonation could otherwise flow into the
    /// async code that follows, and commands would run with the caller's identity instead of the service's.
    /// </summary>
    static Role RoleOf(NamedPipeServerStream pipe)
    {
        var role = Role.Reader;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                WindowsIdentity? caller = null;
                pipe.RunAsClient(() => caller = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate));
                using var id = caller!;
                if (new WindowsPrincipal(id).IsInRole(Admins)) role = Role.Elevated;
                // UAC keeps the Administrators group in a standard token as deny-only: still an administrator, just not elevated.
                else if (id.Claims.Any(c => c.Type == ClaimTypes.DenyOnlySid && c.Value == Admins.Value)) role = Role.Administrator;
            }
            catch (Exception e) { error = e; }
        }) { IsBackground = true };
        t.UnsafeStart(); // Does not capture the execution context.
        t.Join();
        return error is null ? role : throw new IOException("The caller could not be identified.", error);
    }

    async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        int id = Interlocked.Increment(ref _next);
        // Snapshots may be dropped for a stalled client; the bound keeps it from consuming service memory.
        var client = new Client(Channel.CreateBounded<IpcMessage>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest }));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var ct = cts.Token;
        _clients[id] = client;
        try
        {
            await using var owned = pipe;
            Role? role = null;
            var writer = Task.Run(async () => { await foreach (var m in client.Out.Reader.ReadAllAsync(ct)) await IpcProtocol.WriteAsync(pipe, m, ct); }, ct);
            _ = writer.ContinueWith(_ => cts.Cancel(), TaskScheduler.Default);
            using var busy = new SemaphoreSlim(8);
            while (await IpcProtocol.ReadAsync(pipe, IpcProtocol.MaxRequestFrame, ct) is { } req)
            {
                role ??= RoleOf(pipe); // Windows allows impersonation only after the first read.
                if (req.Id is null || req.Method is null) throw new InvalidDataException("Invalid request.");
                if (req.Method == "subscribe") { if (!client.Subscribed) { client.Subscribed = true; core.AddWatcher(); } client.Out.Writer.TryWrite(new IpcMessage { Id = req.Id }); continue; }
                await busy.WaitAsync(ct);
                _ = Task.Run(async () => { try { client.Out.Writer.TryWrite(await HandleAsync(req, role.Value, ct)); } finally { busy.Release(); } }, ct);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or JsonException or ObjectDisposedException)
        {
            if (e is InvalidDataException or JsonException) log.LogWarning("IPC client sent invalid data: {Reason}", e.Message);
        }
        catch (Exception e) { log.LogError(e, "IPC client failed"); }
        finally
        {
            cts.Cancel();
            _clients.TryRemove(id, out _);
            if (client.Subscribed) core.RemoveWatcher();
        }
    }

    async Task<IpcMessage> HandleAsync(IpcMessage req, Role role, CancellationToken ct)
    {
        try
        {
            if (!_methods.TryGetValue(req.Method!, out var m)) throw new NexusException("Unknown command.");
            if (m.Changes && role == Role.Reader) throw new NexusException("Only an administrator of this PC can change NEXUS settings.");
            if (m.Changes && core.Settings.RequireElevationForChanges && role != Role.Elevated) throw new NexusException("Changes are locked. Restart NEXUS as administrator to change settings.");
            await core.Ready.WaitAsync(TimeSpan.FromSeconds(30), ct);
            var result = await m.Run(req.Body, ct);
            return new IpcMessage { Id = req.Id, Body = result is null ? null : JsonSerializer.SerializeToElement(result, result.GetType(), IpcProtocol.Json) };
        }
        catch (NexusException e) { return new IpcMessage { Id = req.Id, Error = e.Message }; }
        catch (JsonException) { return new IpcMessage { Id = req.Id, Error = "The request data is not valid." }; }
        catch (Exception e) when (!ct.IsCancellationRequested) { log.LogError(e, "Command {Method} failed", req.Method); return new IpcMessage { Id = req.Id, Error = "Unexpected error. Details are in the NEXUS log." }; }
    }
}
