using System.Security.Principal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Nexus.Application;
using Nexus.Engine.Connectivity;
using Nexus.Engine.Dns;
using Nexus.Engine.Firewall;
using Nexus.Engine.Monitoring;
using Nexus.Engine.Vpn;
using Nexus.Infrastructure;
using Nexus.Service;

bool elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
string exe = Environment.ProcessPath!;
string? Option(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

if (args.Contains("--portable"))
{
    // Started by the window with one administrator prompt. Without these rights nothing would work.
    if (!elevated) return 5;
    return PortableHost.Run(Path.GetFullPath(Option("--data") ?? Portable.Data), Option("--pipe") ?? Portable.PipeName, args.Contains("--verbose") ? ["--verbose"] : []);
}
bool portable = args.Contains("--portable-worker");
if (args.Contains("--stop")) { ServiceInstaller.Stop(); return 0; }
if (args.Contains("--install"))
{
    ServiceInstaller.Stop();
    var target = new AppPaths();
    target.Harden(fresh: !ServiceInstaller.Exists);
    if (args.Contains("--consent-driver"))
    {
        using var repo = new SqliteRepository(target.Database);
        repo.SaveSettings(repo.LoadSettings() with { DriverConsent = true });
    }
    return ServiceInstaller.Install(exe);
}
if (args.Contains("--restore") || args.Contains("--uninstall"))
{
    if (args.Contains("--uninstall")) ServiceInstaller.Uninstall();
    // With another data folder but no pipe name, the trace cannot be known; the installed service may own the default one.
    if (Option("--pipe") is { } other) EtwNetworkTrace.StopSession(EtwNetworkTrace.SessionFor(other));
    else if (Option("--data") is null) EtwNetworkTrace.StopSession();
    var p = new AppPaths(Option("--data"));
    var journal = new NetworkJournal(p.Journal);
    using var logs = new FileLoggerProvider(p.Logs);
    using var factory = LoggerFactory.Create(b => b.AddProvider(logs));
    var (undone, failed) = new NetworkRestorer(journal, [new SystemDns(journal), new RouteRollback()], factory.CreateLogger<NetworkRestorer>()).RestoreAll();
    Console.WriteLine($"Restored: {undone}, failed: {failed}");
    if (args.Contains("--uninstall")) try { TunnelManager.RemoveDrivers(); } catch (NexusException) { } // In use by another product, or never installed.
    return failed == 0 ? 0 : 1;
}

var paths = new AppPaths(Option("--data"));
bool clean = !elevated || Option("--data") is not null || paths.Harden();
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddWindowsService(o => o.ServiceName = ServiceInstaller.Name);
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new FileLoggerProvider(paths.Logs));
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
// For support cases only: names every destination that passes the packet engine.
builder.Logging.SetMinimumLevel(args.Contains("--verbose") ? LogLevel.Debug : LogLevel.Information);
var s = builder.Services;
s.AddSingleton(paths);
s.AddSingleton(new ServiceIdentity(exe, elevated));
s.AddSingleton(new IpcOptions(Option("--pipe") ?? IpcProtocol.PipeName));
s.AddSingleton(UpdateFeed.From(Option("--update-feed")));
s.AddSingleton(TimeProvider.System);
s.AddSingleton<INotifier, Notifier>();
s.AddSingleton<IRepository>(_ => new SqliteRepository(paths.Database));
s.AddSingleton<ISecretProtector, DpapiProtector>();
s.AddSingleton<INetworkJournal>(p => portable ? new PortableJournal(new NetworkJournal(paths.Journal), Option("--pipe")!, paths.Root, p.GetRequiredService<ILogger<PortableJournal>>()) : new NetworkJournal(paths.Journal));
s.AddSingleton(_ => new DomainMap());
s.AddSingleton<SystemDns>();
s.AddSingleton<ISystemDns>(p => p.GetRequiredService<SystemDns>());
s.AddSingleton<IRollbackHandler>(p => p.GetRequiredService<SystemDns>());
s.AddSingleton<IRollbackHandler, RouteRollback>();
s.AddSingleton<NetworkRestorer>();
s.AddSingleton<ProfileStore>();
s.AddSingleton<IProfileSource>(p => p.GetRequiredService<ProfileStore>());
s.AddSingleton(p => new FirewallEngine(exe, p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<FirewallEngine>>()));
s.AddSingleton<IFirewallEngine>(p => p.GetRequiredService<FirewallEngine>());
s.AddSingleton(p => new TunnelManager(p.GetRequiredService<IProfileSource>(), p.GetRequiredService<IFirewallEngine>(), p.GetRequiredService<INetworkJournal>(), p.GetRequiredService<INotifier>(), TimeProvider.System, exe, p.GetRequiredService<ILogger<TunnelManager>>()));
s.AddSingleton<IEgress>(p => p.GetRequiredService<TunnelManager>());
s.AddSingleton<IRouteConnector>(p => p.GetRequiredService<TunnelManager>());
s.AddSingleton(p => new MonitoringEngine(p.GetRequiredService<DomainMap>(), p.GetRequiredService<INotifier>(), TimeProvider.System, p.GetRequiredService<ILogger<MonitoringEngine>>()) { TraceSession = EtwNetworkTrace.SessionFor(Option("--pipe") ?? IpcProtocol.PipeName) });
s.AddSingleton<LanScanner>();
s.AddSingleton<DnsService>();
s.AddSingleton<IDnsService>(p => p.GetRequiredService<DnsService>());
s.AddSingleton<ISiteProber>(p => new SiteProber(p.GetRequiredService<IDnsService>(), p.GetRequiredService<IEgress>(), p.GetRequiredService<IRouteConnector>()));
s.AddSingleton<ConnectionFixer>();
s.AddSingleton<SiteMonitor>();
s.AddSingleton<NexusCore>();
s.AddSingleton<IpcServer>();
s.AddSingleton<TrafficModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<TrafficModule>());
s.AddSingleton<UsageModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<UsageModule>());
s.AddSingleton<GamingModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<GamingModule>());
s.AddSingleton<SecurityModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<SecurityModule>());
s.AddSingleton<AskModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<AskModule>());
s.AddSingleton<AddressModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<AddressModule>());
s.AddSingleton<IServiceModule, UpdateModule>();
s.AddSingleton<WatchModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<WatchModule>());
s.AddSingleton<SituationModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<SituationModule>());
s.AddSingleton<IServiceModule, BackupModule>();
s.AddSingleton<IServiceModule, LanModule>();
s.AddSingleton<IntelligenceModule>();
s.AddSingleton<IServiceModule>(p => p.GetRequiredService<IntelligenceModule>());
if (portable) s.AddSingleton<IServiceModule, PortableModule>();
s.AddHostedService<Worker>();
s.Configure<HostOptions>(o => { o.ShutdownTimeout = TimeSpan.FromSeconds(20); o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost; });
var host = builder.Build();
if (!clean) host.Services.GetRequiredService<ILogger<AppPaths>>().LogWarning("The data folder held files of another account. Their permissions were reset, and a network journal among them was put aside");
await host.RunAsync();
return Environment.ExitCode;

namespace Nexus.Service
{
    sealed class Worker(NexusCore core, IEnumerable<IServiceModule> modules, ISiteProber prober, IpcServer ipc, ILogger<Worker> log) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            try
            {
                core.Prober = prober;
                core.Modules = [.. modules];
                // The UI must be able to connect even when starting a tunnel takes a while.
                var server = ipc.RunAsync(ct);
                await core.StartAsync(ct);
                await Task.WhenAll(server, core.RunAsync(ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception e)
            {
                log.LogCritical(e, "Service failed");
                Environment.ExitCode = 1; // A non-zero exit lets Windows apply the configured recovery actions.
                throw;
            }
        }

        public override async Task StopAsync(CancellationToken ct) { await base.StopAsync(ct); await core.StopAsync(); }
    }
}
