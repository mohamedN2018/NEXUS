using System.Runtime.InteropServices;

namespace Nexus.Engine.Monitoring;

public sealed record ProcessIdentity(int Pid, string Name, string? Path)
{
    public string Key => Path ?? Name;
}

/// <summary>Maps process ids to executables. Entries are dropped when a pid leaves the socket table, so reused pids resolve again.</summary>
public sealed partial class ProcessResolver
{
    readonly Dictionary<int, ProcessIdentity> _cache = [];

    public ProcessIdentity Resolve(int pid)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(pid, out var hit)) return hit;
            var id = Lookup(pid);
            // An exited process can still be named by a later ETW event for the same pid, so failures are not cached.
            if (id.Path is not null || pid is 0 or 4) _cache[pid] = id;
            return id;
        }
    }

    public void Retain(HashSet<int> alive)
    {
        lock (_cache)
            foreach (var pid in _cache.Keys.Where(p => !alive.Contains(p)).ToList()) _cache.Remove(pid);
    }

    static ProcessIdentity Lookup(int pid)
    {
        if (pid is 0 or 4) return new(pid, "System", null);
        nint h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
        if (h == 0) return new(pid, $"PID {pid}", null);
        try
        {
            var buf = new char[1024];
            uint n = (uint)buf.Length;
            if (!QueryFullProcessImageName(h, 0, buf, ref n)) return new(pid, $"PID {pid}", null);
            var path = new string(buf, 0, (int)n);
            return new(pid, System.IO.Path.GetFileNameWithoutExtension(path), path);
        }
        finally { CloseHandle(h); }
    }

    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryFullProcessImageName(nint h, uint flags, [Out] char[] name, ref uint size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
}
