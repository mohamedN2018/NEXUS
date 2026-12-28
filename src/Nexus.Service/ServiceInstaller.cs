using System.Diagnostics;
using System.Text;

namespace Nexus.Service;

/// <summary>Registers the Windows service. Called by the setup program with administrator rights.</summary>
static class ServiceInstaller
{
    public const string Name = "NEXUS";

    public static bool Exists => Sc("query", Name) == 0;

    public static int Install(string exe)
    {
        Stop();
        bool exists = Exists;
        string bin = $"\"{exe}\"";
        int rc = exists ? Sc("config", Name, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem") : Sc("create", Name, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem", "DisplayName=", "NEXUS Network Service");
        if (rc != 0) return rc;
        Sc("description", Name, "Network monitoring, encrypted DNS, firewall and tunnel engine for NEXUS.");
        // Two restarts, then give up and hand the network back to Windows.
        Sc("failure", Name, "reset=", "3600", "actions=", "restart/1000/restart/5000/run/1000", "command=", $"\"{exe}\" --restore");
        Sc("failureflag", Name, "1");
        return Sc("start", Name);
    }

    public static void Stop() { Sc("stop", Name); WaitStopped(); }
    public static void Uninstall() { Stop(); Sc("delete", Name); }

    static void WaitStopped()
    {
        for (int i = 0; i < 100 && Output("query", Name) is var o && o.Contains("STATE", StringComparison.Ordinal) && !o.Contains("STOPPED", StringComparison.Ordinal); i++) Thread.Sleep(200);
    }

    static int Sc(params string[] args) => Run(args).Code;
    static string Output(params string[] args) => Run(args).Text;

    static (int Code, string Text) Run(string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.Default };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, text);
    }
}
