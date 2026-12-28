using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Nexus.Tests;

/// <summary>
/// A virus scanner can hold newly built files for many seconds when they are first loaded, and then the first connection
/// of the new program to the internet. That belongs before the tests:
/// in the middle of them it stops everything, and tests with a time limit fail for no reason of their own.
/// </summary>
static class WarmUp
{
#pragma warning disable CA2255 // xUnit 2 has no hook that runs before all tests of an assembly.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Run()
    {
        var time = Stopwatch.StartNew();
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
            try { Assembly.Load(AssemblyName.GetAssemblyName(file)); }
            catch (Exception e) when (e is BadImageFormatException or IOException) { } // Native libraries, and files that only the test runner loads.
        using (var first = new TcpClient())
            try { first.ConnectAsync("1.1.1.1", 443).Wait(TimeSpan.FromSeconds(20)); } catch (AggregateException) { } // Offline: only the live tests need the internet.
        if (time.Elapsed.TotalSeconds > 3) Console.WriteLine($"The new program was held for {time.Elapsed.TotalSeconds:0} s before the tests, probably by a virus scanner.");
    }
}
