using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Monitoring;

public enum FlowEventKind { Sent, Received, Connected, Accepted, Disconnected, Retransmitted }

public readonly record struct FlowEvent(FlowEventKind Kind, FlowKey Key, uint Bytes);
public sealed record DnsClientEvent(int Pid, string Name, uint Type, uint Status, string Results);
public sealed record ProcessStartEvent(int Pid, string Path);

/// <summary>
/// Real-time ETW session on three documented manifest providers: Microsoft-Windows-Kernel-Network (byte counts per
/// process, no payload), Microsoft-Windows-DNS-Client (completed queries) and Microsoft-Windows-Kernel-Process (the
/// file of a program that starts, without its command line). Needs administrator or SYSTEM.
/// </summary>
public sealed unsafe partial class EtwNetworkTrace : IDisposable
{
    public const string DefaultSession = "NEXUS-Network-Trace";
    /// <summary>A second service with its own pipe, as in tests, must not end the trace of the installed one.</summary>
    public static string SessionFor(string pipe) => pipe == IpcProtocol.PipeName ? DefaultSession : $"{DefaultSession}-{pipe}";
    static readonly Guid KernelNetwork = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    static readonly Guid DnsClient = new("1c95126e-7eea-49a9-a3fe-a378b03ddb4d");
    static readonly Guid KernelProcess = new("22fb2cd6-0e7b-422b-a0c7-2fad1fd0e716");

    readonly string _name;
    readonly Action<FlowEvent> _onFlow;
    readonly Action<DnsClientEvent> _onDns;
    readonly Action<ProcessStartEvent>? _onProcess;
    readonly EventRecordCallback _callback; // Kept in a field so the GC cannot collect it while ETW holds the pointer.
    ulong _session, _consumer;
    Thread? _thread;

    public EtwNetworkTrace(Action<FlowEvent> onFlow, Action<DnsClientEvent> onDns, string session = DefaultSession, Action<ProcessStartEvent>? onProcess = null)
    {
        _name = session;
        _onFlow = onFlow;
        _onDns = onDns;
        _onProcess = onProcess;
        _callback = OnRecord;
    }

    public void Start()
    {
        StopSession(_name); // A crashed run leaves its session behind; ETW sessions outlive processes.
        var props = Properties();
        fixed (byte* p = props)
        {
            uint rc = StartTrace(out _session, _name, p);
            // "Already exists" after StopSession means that we lack the rights to stop it.
            Check(rc == 183 ? 5 : rc, "StartTrace");
            try
            {
                // First, so that a program is known before its traffic arrives.
                if (_onProcess is not null) Check(EnableTraceEx2(_session, KernelProcess, 1, 4, 0x10, 0, 0, 0), "Enable Kernel-Process");
                Check(EnableTraceEx2(_session, KernelNetwork, 1, 4, 0x30, 0, 0, 0), "Enable Kernel-Network");
                Check(EnableTraceEx2(_session, DnsClient, 1, 4, 0, 0, 0, 0), "Enable DNS-Client");
                byte* log = stackalloc byte[448];
                new Span<byte>(log, 448).Clear();
                fixed (char* name = _name)
                {
                    *(char**)(log + 8) = name;
                    *(uint*)(log + 28) = 0x100 | 0x10000000; // REAL_TIME | EVENT_RECORD
                    *(nint*)(log + 424) = Marshal.GetFunctionPointerForDelegate(_callback);
                    _consumer = OpenTrace(log);
                }
                if (_consumer == ulong.MaxValue) throw new Win32Exception(Marshal.GetLastPInvokeError(), "OpenTrace failed");
            }
            catch { StopSession(_name); throw; }
        }
        _thread = new Thread(() => { ulong h = _consumer; ProcessTrace(&h, 1, 0, 0); }) { IsBackground = true, Name = "ETW" };
        _thread.Start();
    }

    static byte[] Properties()
    {
        const int header = 120;
        var b = new byte[header + 2 * 256];
        var s = b.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, b.Length);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], 1);          // QPC clock
        BinaryPrimitives.WriteInt32LittleEndian(s[44..], 0x20000);    // WNODE_FLAG_TRACED_GUID
        BinaryPrimitives.WriteInt32LittleEndian(s[48..], 64);         // 64 KB buffers
        BinaryPrimitives.WriteInt32LittleEndian(s[52..], 8);
        BinaryPrimitives.WriteInt32LittleEndian(s[56..], 64);
        BinaryPrimitives.WriteInt32LittleEndian(s[64..], 0x100);      // REAL_TIME_MODE
        BinaryPrimitives.WriteInt32LittleEndian(s[68..], 1);          // flush every second
        BinaryPrimitives.WriteInt32LittleEndian(s[116..], header);    // LoggerNameOffset
        return b;
    }

    void OnRecord(byte* rec)
    {
        // An exception must never cross back into native ETW code.
        try
        {
            ushort id = *(ushort*)(rec + 40);
            var data = new ReadOnlySpan<byte>(*(byte**)(rec + 96), *(ushort*)(rec + 86));
            var provider = *(Guid*)(rec + 24);
            if (provider == KernelNetwork) { if (ParseFlow(id, data) is { } f) _onFlow(f); }
            else if (provider == DnsClient && id == 3008 && ParseDns(*(int*)(rec + 12), data) is { } d) _onDns(d);
            else if (provider == KernelProcess && id == 1 && ParseProcessStart(*(rec + 42), data) is { } s) _onProcess?.Invoke(s);
        }
        catch (Exception) { }
    }

    /// <summary>Fixed layout: PID, size, daddr, saddr, dport, sport (ports big-endian).</summary>
    public static FlowEvent? ParseFlow(ushort id, ReadOnlySpan<byte> d)
    {
        (FlowEventKind kind, TransportProtocol proto, bool v6)? m = id switch
        {
            10 => (FlowEventKind.Sent, TransportProtocol.Tcp, false),
            11 => (FlowEventKind.Received, TransportProtocol.Tcp, false),
            12 => (FlowEventKind.Connected, TransportProtocol.Tcp, false),
            13 => (FlowEventKind.Disconnected, TransportProtocol.Tcp, false),
            14 => (FlowEventKind.Retransmitted, TransportProtocol.Tcp, false),
            15 => (FlowEventKind.Accepted, TransportProtocol.Tcp, false),
            26 => (FlowEventKind.Sent, TransportProtocol.Tcp, true),
            27 => (FlowEventKind.Received, TransportProtocol.Tcp, true),
            28 => (FlowEventKind.Connected, TransportProtocol.Tcp, true),
            29 => (FlowEventKind.Disconnected, TransportProtocol.Tcp, true),
            30 => (FlowEventKind.Retransmitted, TransportProtocol.Tcp, true),
            31 => (FlowEventKind.Accepted, TransportProtocol.Tcp, true),
            42 => (FlowEventKind.Sent, TransportProtocol.Udp, false),
            43 => (FlowEventKind.Received, TransportProtocol.Udp, false),
            58 => (FlowEventKind.Sent, TransportProtocol.Udp, true),
            59 => (FlowEventKind.Received, TransportProtocol.Udp, true),
            _ => null,
        };
        if (m is not { } x) return null;
        int a = x.v6 ? 16 : 4;
        if (d.Length < 8 + 2 * a + 4) return null;
        int pid = BinaryPrimitives.ReadInt32LittleEndian(d);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
        UInt128 daddr = x.v6 ? FlowKey.V6(d[8..]) : FlowKey.V4(d[8..]), saddr = x.v6 ? FlowKey.V6(d[(8 + a)..]) : FlowKey.V4(d[(8 + a)..]);
        ushort dport = BinaryPrimitives.ReadUInt16BigEndian(d[(8 + 2 * a)..]), sport = BinaryPrimitives.ReadUInt16BigEndian(d[(10 + 2 * a)..]);
        return new FlowEvent(x.kind, new FlowKey(x.proto, pid, saddr, sport, daddr, dport), size);
    }

    /// <summary>Event 3008: QueryName, QueryType, QueryOptions (64-bit), QueryStatus, QueryResults.</summary>
    public static DnsClientEvent? ParseDns(int pid, ReadOnlySpan<byte> d)
    {
        var name = ReadString(ref d);
        if (name is null || d.Length < 16) return null;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(d), status = BinaryPrimitives.ReadUInt32LittleEndian(d[12..]);
        d = d[16..];
        return new DnsClientEvent(pid, name, type, status, ReadString(ref d) ?? "");
    }

    /// <summary>Event 1. Version 3 added sequence numbers, token fields and a security identifier of variable length before the name.</summary>
    public static ProcessStartEvent? ParseProcessStart(byte version, ReadOnlySpan<byte> d)
    {
        int name = version switch { 0 => 20, 1 or 2 => 24, _ => 48 };
        if (version >= 3) { if (d.Length < name + 8) return null; name += 8 + 4 * d[name + 1]; }
        if (d.Length < name + 2) return null;
        int pid = BinaryPrimitives.ReadInt32LittleEndian(d);
        d = d[name..];
        return ReadString(ref d) is { } path && path.StartsWith('\\') ? new ProcessStartEvent(pid, DevicePath.ToDos(path)) : null;
    }

    static string? ReadString(ref ReadOnlySpan<byte> d)
    {
        var chars = MemoryMarshal.Cast<byte, char>(d);
        int end = chars.IndexOf('\0');
        if (end < 0) return null;
        var s = new string(chars[..end]);
        d = d[((end + 1) * 2)..];
        return s;
    }

    /// <summary>A killed service leaves its trace session running in Windows. Start, --restore and uninstall end it.</summary>
    public static void StopSession(string session = DefaultSession) { var p = Properties(); fixed (byte* b = p) ControlTrace(0, session, b, 1); }

    /// <summary>
    /// Ends traces of NEXUS copies that are gone. Windows gives a provider to eight sessions at most, and a ninth one starts without
    /// an error but never hears anything. A copy that runs has its pipe.
    /// </summary>
    public static IReadOnlyList<string> StopLeftBehind(string own)
    {
        var pipes = Directory.GetFiles(@"\\.\pipe\").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var old = LeftBehind(Sessions(), own, p => pipes.Contains(p));
        foreach (var name in old) StopSession(name);
        return old;
    }

    public static IReadOnlyList<string> LeftBehind(IEnumerable<string> sessions, string own, Func<string, bool> pipeExists) => [.. sessions.Where(n =>
        n != own && (n == DefaultSession ? !pipeExists(IpcProtocol.PipeName) : n.StartsWith(DefaultSession + "-", StringComparison.Ordinal) && !pipeExists(n[(DefaultSession.Length + 1)..])))];

    static List<string> Sessions()
    {
        const int Most = 64, Header = 120, Names = 2048; // Windows runs at most 64 sessions.
        var names = new List<string>();
        var block = (byte*)NativeMemory.AllocZeroed(Most, Header + Names);
        try
        {
            var each = stackalloc byte*[Most];
            for (int i = 0; i < Most; i++)
            {
                var p = each[i] = block + i * (Header + Names);
                *(int*)p = Header + Names;
                *(int*)(p + 112) = Header + Names / 2; // LogFileNameOffset
                *(int*)(p + 116) = Header;             // LoggerNameOffset
            }
            if (QueryAllTraces(each, Most, out uint n) is not (0 or 234)) return names; // 234: there are more than fit.
            for (int i = 0; i < Math.Min(n, Most); i++) names.Add(new string((char*)(each[i] + *(int*)(each[i] + 116))));
        }
        finally { NativeMemory.Free(block); }
        return names;
    }

    static void Check(uint rc, string what) { if (rc != 0) throw new Win32Exception((int)rc, $"{what} failed: {new Win32Exception((int)rc).Message}"); }

    public void Dispose()
    {
        if (_session == 0) return;
        StopSession(_name);
        if (_consumer is not 0 and not ulong.MaxValue) CloseTrace(_consumer);
        _thread?.Join(3000);
        _session = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void EventRecordCallback(byte* record);
    [LibraryImport("advapi32.dll", EntryPoint = "StartTraceW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint StartTrace(out ulong handle, string name, byte* props);
    [LibraryImport("advapi32.dll", EntryPoint = "ControlTraceW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint ControlTrace(ulong handle, string name, byte* props, uint code);
    [LibraryImport("advapi32.dll", EntryPoint = "QueryAllTracesW")] private static partial uint QueryAllTraces(byte** all, uint count, out uint found);
    [LibraryImport("advapi32.dll")] private static partial uint EnableTraceEx2(ulong handle, in Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, nint parameters);
    [LibraryImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)] private static partial ulong OpenTrace(byte* logfile);
    [LibraryImport("advapi32.dll")] private static partial uint ProcessTrace(ulong* handles, uint count, nint start, nint end);
    [LibraryImport("advapi32.dll")] private static partial uint CloseTrace(ulong handle);
}
