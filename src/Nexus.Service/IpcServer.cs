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
    const int MaxClients = 32, MaxPerUser = 8;
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(10);
    static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    readonly ConcurrentDictionary<int, Client> _clients = new();
    readonly Dictionary<string, int> _perUser = [];
    readonly Lazy<IReadOnlyDictionary<string, (bool Changes, Func<JsonElement?, CancellationToken, Task<object?>> Run)>> _methods = new(() => Build(core));
    int _next;

    sealed record Client(Channel<IpcMessage> Out) { public bool Subscribed; }

    static IReadOnlyDictionary<string, (bool Changes, Func<JsonElement?, CancellationToken, Task<object?>> Run)> Build(NexusCore c)
    {
        var m = new IpcMethods();
        RegisterCore(c, m);
        foreach (var x in c.Modules) x.Register(m);
        return m.All;
    }

    static void RegisterCore(NexusCore c, IpcMethods m)
    {
        m.Read("snapshot", c.Snapshot);
        m.Read("samples", c.Monitor.Samples);
        m.Read("connections", c.Monitor.Connections);
        m.Read("apps", c.Monitor.Applications);
        m.Act<SetAccessRequest>("app.access", async (r, ct) => { await c.SetAccessAsync(r, ct); return null; });
        m.ReadArg<TalkRequest>("talks", c.Talks);
        m.ReadArg<HistoryQuery>("history.connections", c.Repository.QueryConnections);
        m.ReadArg<HistoryQuery>("history.dns", c.Repository.QueryDns);
        m.ReadArg<HistoryQuery>("history.blocked", c.Repository.QueryBlocked);
        m.ReadArg<LimitRequest>("history.audit", r => c.Repository.QueryAudit(r.Limit));
        m.ReadArg<LimitRequest>("history.notifications", r => c.Repository.QueryNotifications(r.Limit));
        m.ReadArg<LimitRequest>("history.usage", r => c.Repository.QueryUsage(DateTimeOffset.UtcNow.AddHours(-r.Limit)));

        m.Read("sites", () => c.Sites.Sites);
        m.Act<AddSiteRequest>("site.add", (r, _) => Task.FromResult<object?>(c.Sites.Add(r.Host, r.IntervalSeconds)));
        m.Do<HostRequest>("site.remove", r => c.Sites.Remove(r.Host));
        m.Act<HostRequest>("site.check", async (r, ct) => DomainPattern.TryNormalizeHost(r.Host, out var h) ? await c.Sites.CheckAsync(h, ct) : throw new NexusException("Enter a valid website address, for example example.com."));
        m.ReadArg<HostRequest>("site.history", r => c.Repository.QuerySiteChecks(r.Host, 200));
        m.Act<FixRequest>("site.fix", async (r, ct) => await c.FixAsync(r, ct));
        m.Read("overrides", () => c.Overrides);
        m.Act<HostRequest>("override.revert", async (r, ct) => { await c.RevertAsync(r.Host, ct); return null; });
        m.Act<HostRequest>("dns.compare", async (r, ct) => DomainPattern.TryNormalizeHost(r.Host, out var h) ? await c.DnsEngine.CompareAsync(h, ct) : throw new NexusException("Enter a valid domain."));

        m.Act("dns.health", async ct => { await c.DnsEngine.CheckHealthAsync(ct); return c.DnsEngine.Status; });
        m.Act("dns.flush", _ => { c.DnsEngine.FlushCache(); return Task.FromResult<object?>(null); });
        m.Act("leaks.test", async ct => await c.TestLeaksAsync(ct));
        m.Act("publicip.refresh", async _ => await c.RefreshPublicIpAsync());

        m.Read("settings", () => c.Settings);
        // These have their own commands. A page that was opened earlier must not take them back.
        m.Act<NexusSettings>("settings.save", async (s, ct) => { await c.UpdateSettingsAsync(now => s with { TrafficControl = now.TrafficControl, VpnOnlyApps = now.VpnOnlyApps, FirewallPolicy = now.FirewallPolicy, AllowedApps = now.AllowedApps }, ct); return c.Settings; });
        m.Act<SetModeRequest>("mode.set", async (r, ct) => { await c.SetModeAsync(r.Mode, ct); return null; });
        m.Act("network.restore", async _ => { await c.RestoreNetworkAsync(); return null; });

        m.Read("rules", () => c.Rules);
        m.Do<FirewallRule>("rule.save", c.SaveRule);
        m.Do<IdRequest>("rule.delete", r => c.DeleteRule(r.Id));

        m.Read("profiles", () => c.Profiles);
        m.Act<ImportWireGuardRequest>("profile.import", (r, _) => Task.FromResult<object?>(c.ImportWireGuard(r)));
        m.Act<SaveProxyRequest>("profile.proxy", (r, _) => Task.FromResult<object?>(c.SaveProxy(r)));
        m.Act<IdRequest>("profile.delete", async (r, ct) => { await c.DeleteProfileAsync(r.Id, ct); return null; });
        m.Act<IdRequest>("profile.test", async (r, ct) => await c.TestProfileAsync(r.Id, ct));
        m.Read("routing", () => c.RoutingRules);
        m.Act<RoutingRule>("routing.save", async (r, ct) => { await c.SaveRoutingRuleAsync(r, ct); return null; });
        m.Act<IdRequest>("routing.delete", async (r, ct) => { await c.DeleteRoutingRuleAsync(r.Id, ct); return null; });

        m.Read("lan.subnets", LanScanner.Subnets);
        m.Read("lan.devices", () => c.Devices);
        m.Act<LanScanRequest>("lan.scan", async (r, ct) => await c.ScanAsync(r.Subnet, ct));
    }

    static PipeSecurity Security()
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        // Full control includes adding another end to the pipe. The signed-in user gets it only where the service itself runs
        // without administrator rights, in tests. The owner is what the window checks before it sends anything.
        using var me = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(me).IsInRole(Admins);
        foreach (var sid in elevated ? new[] { new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), Admins } : [me.User!])
            s.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        s.SetOwner(elevated ? Admins : me.User!);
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
            // One account must not take all the places, or nobody could see or change the protection any more.
            string user = PipeClient.UserOf(pipe);
            bool full;
            lock (_perUser) if (!(full = _perUser.GetValueOrDefault(user) >= MaxPerUser)) _perUser[user] = _perUser.GetValueOrDefault(user) + 1;
            if (full) { log.LogWarning("Too many connections of one user"); await pipe.DisposeAsync(); continue; }
            _ = Task.Run(async () => { try { await ServeAsync(pipe, ct); } finally { lock (_perUser) if (--_perUser[user] <= 0) _perUser.Remove(user); } }, CancellationToken.None);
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
            using var silent = new Timer(_ => { try { cts.Cancel(); } catch (ObjectDisposedException) { } }, null, Silence, Timeout.InfiniteTimeSpan);
            while (await IpcProtocol.ReadAsync(pipe, IpcProtocol.MaxRequestFrame, ct) is { } req)
            {
                silent.Change(Timeout.Infinite, Timeout.Infinite); // Whoever has asked something may stay.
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
            if (!_methods.Value.TryGetValue(req.Method!, out var m)) throw new NexusException("Unknown command.");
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
