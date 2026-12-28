using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Nexus.Tests;

/// <summary>
/// A virus scanner can hold newly built files for many seconds when they are first loaded. That belongs before the tests:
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
        if (time.Elapsed.TotalSeconds > 3) Console.WriteLine($"New files were held for {time.Elapsed.TotalSeconds:0} s before the tests, probably by a virus scanner.");
    }
}
