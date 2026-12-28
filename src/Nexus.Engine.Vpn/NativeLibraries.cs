using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Nexus.Application;

namespace Nexus.Engine.Vpn;

/// <summary>Loads driver libraries from the installation folder only, and only when they are the exact official builds.</summary>
static class NativeLibraries
{
    // SHA-256 of the signed amd64 binaries published on wintun.net (0.14.1) and download.wireguard.com (1.1).
    static readonly Dictionary<string, string> Pinned = new() { ["wintun.dll"] = "e5da8447dc2c320edc0fc52fa01885c103de8c118481f683643cacc3220dafce", ["wireguard.dll"] = "b1b85e072c45d81358be29d94c599dc76652f912be8c0f0a41e2d5d89a6461d3" };
    static readonly Dictionary<string, nint> Loaded = [];

    public static nint Load(string file)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(file, out var h)) return h;
            var path = Path.Combine(AppContext.BaseDirectory, file);
            if (!File.Exists(path)) throw new NexusException($"{file} is missing. Repair the NEXUS installation.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); // Held open so the file cannot change between check and load.
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(Pinned[file], StringComparison.OrdinalIgnoreCase))
                throw new NexusException($"{file} is not the official signed version and was not loaded.");
            return Loaded[file] = NativeLibrary.Load(path);
        }
    }
}

static class Adapters
{
    /// <summary>
    /// After a program with an adapter has ended suddenly, Windows can need half a minute to remove it, and refuses a new one
    /// with the same identity until then. A lack of rights does not change by waiting.
    /// </summary>
    public static async Task<T> CreateAsync<T>(Func<T> create, ILogger log, CancellationToken ct, int limitMs = 40_000, int pauseMs = 1000)
    {
        var t = Stopwatch.StartNew();
        for (bool first = true; ; first = false)
        {
            try { return create(); }
            catch (Win32Exception e) when (t.ElapsedMilliseconds < limitMs && e.NativeErrorCode != 5)
            {
                if (first) log.LogWarning("{Message} ({Code}). An earlier one may still be going away; trying again", e.Message, e.NativeErrorCode);
            }
            await Task.Delay(pauseMs, ct).ConfigureAwait(false);
        }
    }
}
