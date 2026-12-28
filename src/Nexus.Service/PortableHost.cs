using System.Diagnostics;
using System.Net;
using System.Security;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexus.Application;
using Nexus.Infrastructure;

namespace Nexus.Service;

/// <summary>
/// Does for the portable copy what Windows does for the installed service: runs it, starts it again after a crash, and
/// hands the network back when it stays down.
/// </summary>
static class PortableHost
{
    public static int Run(string exe, string data, string pipe, IEnumerable<string> more)
    {
        if (Portable.Running(pipe)) return 0;
        // The data folder lies in a place the user can write to. A link there would send protected files somewhere else.
        if (new DirectoryInfo(data) is { Exists: true, LinkTarget: not null }) return 6;
        new AppPaths(data).Harden();
        string[] where = ["--data", data, "--pipe", pipe];
        for (int crashes = 0; ;)
        {
            var up = Stopwatch.StartNew();
            if (Start(exe, [.. where, "--portable-worker", .. more]) == 0) break;
            if (up.Elapsed > TimeSpan.FromHours(1)) crashes = 0;
            if (++crashes > 2) break;
            Thread.Sleep(crashes == 1 ? 1000 : 5000);
        }
        int rc = Start(exe, [.. where, "--restore"]);
        if (rc == 0) BootRestore.Remove(pipe);
        return rc;
    }

    internal static int Start(string exe, IEnumerable<string> args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory })!;
        p.WaitForExit();
        return p.ExitCode;
    }
}

/// <summary>Lets the window end the portable copy. The installed service is stopped by Windows only.</summary>
sealed class PortableModule(IHostApplicationLifetime life) : IServiceModule
{
    public void Register(IpcMethods m) => m.Act(Portable.ExitCommand, ct =>
    {
        _ = Task.Run(async () => { await Task.Delay(300); life.StopApplication(); }); // The answer goes out first.
        return Task.FromResult<object?>(null);
    });
}

/// <summary>
/// Windows DNS settings outlive a power cut, and nothing starts the portable copy after the next boot. So while they are
/// changed, a scheduled task stands by that puts them back at boot. It runs only Windows' own programs with fixed values,
/// never a file from the portable folder, because that folder is writable for every program of the user.
/// </summary>
sealed class PortableJournal(INetworkJournal inner, string pipe, string folder, ILogger<PortableJournal> log) : INetworkJournal
{
    readonly object _gate = new();
    string? _saved = ""; // Unlike null, so that a task left behind by a crash is removed as well.

    public IReadOnlyList<JournalEntry> Pending() => inner.Pending();
    public void Begin(JournalEntry entry)
    {
        inner.Begin(entry);
        if (!Sync()) { inner.Complete(entry.Key); throw new NexusException("Windows did not accept the task that restores DNS after a power cut, so DNS was not changed."); }
    }
    public void Complete(string key) { inner.Complete(key); if (!Sync()) log.LogWarning("The restore task could not be updated"); }

    bool Sync()
    {
        lock (_gate)
        {
            var dns = inner.Pending().Where(e => e.Kind == "dns").ToList();
            string? xml = dns.Count == 0 ? null : BootRestore.Xml(dns, pipe);
            if (xml == _saved) return true;
            if (xml is null) BootRestore.Remove(pipe); else if (!BootRestore.Create(xml, pipe, folder)) return false;
            _saved = xml;
            return true;
        }
    }
}

static class BootRestore
{
    static readonly string System32 = Environment.SystemDirectory;
    public static string TaskName(string pipe) => "NEXUS restore DNS " + pipe;

    public static bool Create(string xml, string pipe, string folder)
    {
        var file = Path.Combine(folder, "restore-task.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try { return PortableHost.Start(Path.Combine(System32, "schtasks.exe"), ["/Create", "/TN", TaskName(pipe), "/XML", file, "/F"]) == 0; }
        finally { File.Delete(file); }
    }

    public static void Remove(string pipe) => PortableHost.Start(Path.Combine(System32, "schtasks.exe"), ["/Delete", "/TN", TaskName(pipe), "/F"]); // Fails without harm when there is none.

    internal static string Xml(IEnumerable<JournalEntry> entries, string pipe)
    {
        var actions = new StringBuilder();
        void Exec(string file, string args) => actions.Append($"<Exec><Command>{SecurityElement.Escape(Path.Combine(System32, file))}</Command><Arguments>{SecurityElement.Escape(args)}</Arguments></Exec>");
        foreach (var e in entries)
        {
            string name = e.Data["name"];
            if (name.Contains('"', StringComparison.Ordinal)) throw new NexusException("The name of a network adapter is not valid.");
            foreach (var (family, saved) in new[] { ("ipv4", e.Data["v4"]), ("ipv6", e.Data["v6"]) })
            {
                var servers = saved.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(x => IPAddress.TryParse(x, out var ip) ? ip : null).OfType<IPAddress>().ToList();
                if (servers.Count == 0) Exec("netsh.exe", $"interface {family} set dnsservers name=\"{name}\" source=dhcp");
                for (int i = 0; i < servers.Count; i++)
                    Exec("netsh.exe", i == 0 ? $"interface {family} set dnsservers name=\"{name}\" source=static address={servers[0]} validate=no" : $"interface {family} add dnsservers name=\"{name}\" address={servers[i]} index={i + 1} validate=no");
            }
        }
        Exec("schtasks.exe", $"/Delete /TN \"{TaskName(pipe)}\" /F");
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Puts the DNS settings of Windows back if this PC was switched off while NEXUS had changed them. NEXUS removes this task itself.</Description></RegistrationInfo>
              <Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowStartOnDemand>true</AllowStartOnDemand><ExecutionTimeLimit>PT5M</ExecutionTimeLimit></Settings>
              <Actions Context="Author">{actions}</Actions>
            </Task>
            """;
    }
}
