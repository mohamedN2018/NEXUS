using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Engine.Firewall;

public sealed record DropEvent(ulong FilterId, string? AppPath, System.Net.IPAddress Remote, int RemotePort, int Protocol);

/// <summary>
/// Thin wrapper over a dynamic Windows Filtering Platform session. Windows deletes every object of such a session
/// when the process ends for any reason, so a crash can never leave the PC blocked. Windows Firewall rules live in
/// other sublayers and are not touched.
/// </summary>
sealed unsafe partial class Wfp : IDisposable
{
    // New identifiers on every start: fixed ones would collide with another running copy, such as a test next to the installed service.
    static readonly Guid Provider = Guid.NewGuid();
    internal static readonly Dictionary<FilterGroup, (Guid Key, ushort Weight, string Name)> Sublayers = new()
    {
        [FilterGroup.Lock] = (Guid.NewGuid(), 0xF800, "NEXUS Internet Lock"),
        [FilterGroup.KillSwitch] = (Guid.NewGuid(), 0xF000, "NEXUS Kill Switch"),
        [FilterGroup.Ipv6Block] = (Guid.NewGuid(), 0xE800, "NEXUS IPv6 Leak Protection"),
        [FilterGroup.DnsGuard] = (Guid.NewGuid(), 0xE000, "NEXUS DNS Leak Protection"),
        [FilterGroup.VpnOnly] = (Guid.NewGuid(), 0xDC00, "NEXUS VPN-only Programs"),
        [FilterGroup.Quota] = (Guid.NewGuid(), 0xD800, "NEXUS Data Allowance"),
        [FilterGroup.AppIpv6Block] = (Guid.NewGuid(), 0xD400, "NEXUS Speed Limits"),
        [FilterGroup.Addresses] = (Guid.NewGuid(), 0xD200, "NEXUS Countries and Dangerous Addresses"),
        [FilterGroup.Incoming] = (Guid.NewGuid(), 0xD100, "NEXUS Incoming Connections"),
        [FilterGroup.Rules] = (Guid.NewGuid(), 0xD000, "NEXUS Firewall Rules"),
        [FilterGroup.Check] = (Guid.NewGuid(), 0xCF00, "NEXUS Check"),
    };
    static readonly Dictionary<FilterLayer, Guid> Layers = new()
    {
        [FilterLayer.OutboundV4] = new("c38d57d1-05a7-4c33-904f-7fbceee60e82"),
        [FilterLayer.OutboundV6] = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4"),
        [FilterLayer.InboundV4] = new("e1cd9fe7-f4b5-4273-96c0-592e487b8650"),
        [FilterLayer.InboundV6] = new("a3b42c97-9f04-4672-b87e-cee9c483257f"),
    };
    static readonly Guid CondApp = new("d78e1e87-8644-4ea5-9437-d809ecefc971"), CondRemoteAddress = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045"),
        CondRemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b"), CondProtocol = new("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7"),
        CondInterface = new("4cd62a49-59c3-4969-b7f3-bda5d32890a4"), CondFlags = new("632ce23b-5167-435c-86d7-e903684aa80c");

    nint _engine, _events;
    NetEventCallback? _callback;

    public Wfp()
    {
        fixed (char* name = "NEXUS")
        {
            byte* session = stackalloc byte[72];
            new Span<byte>(session, 72).Clear();
            *(char**)(session + 16) = name;
            *(uint*)(session + 32) = 1; // FWPM_SESSION_FLAG_DYNAMIC
            *(uint*)(session + 36) = 5000;
            Check(FwpmEngineOpen0(null, 10, 0, session, out _engine), "Open filter engine");
            try
            {
                byte* p = stackalloc byte[64];
                new Span<byte>(p, 64).Clear();
                *(Guid*)p = Provider;
                *(char**)(p + 16) = name;
                Check(FwpmProviderAdd0(_engine, p, 0), "Add provider");
                byte* s = stackalloc byte[72];
                foreach (var (key, weight, title) in Sublayers.Values)
                    fixed (char* t = title)
                    fixed (Guid* prov = &Provider)
                    {
                        new Span<byte>(s, 72).Clear();
                        *(Guid*)s = key;
                        *(char**)(s + 16) = t;
                        *(Guid**)(s + 40) = prov;
                        *(ushort*)(s + 64) = weight;
                        Check(FwpmSubLayerAdd0(_engine, s, 0), "Add sublayer");
                    }
            }
            catch { Dispose(); throw; }
        }
    }

    ulong? _markFilter;
    int _marks = Random.Shared.Next(1 << 14);
    /// <summary>An address inside this PC that the newest change blocks. Changes reach the network part of Windows in order, so once it is blocked, everything before it is in force as well.</summary>
    public System.Net.IPAddress? Mark { get; private set; }

    /// <summary>Atomically swaps one group of filters; on any error the previous filters stay in force.</summary>
    public Dictionary<ulong, FilterSpec> Replace(FilterGroup group, IEnumerable<ulong> old, IReadOnlyList<FilterSpec> specs)
    {
        Check(FwpmTransactionBegin0(_engine, 0), "Begin transaction");
        try
        {
            foreach (var id in old) Check(FwpmFilterDeleteById0(_engine, id), "Delete filter");
            var ids = new Dictionary<ulong, FilterSpec>();
            foreach (var s in specs) if (Add(group, s) is { } id) ids[id] = s;
            int n = (_marks + 1) & 0x3FFF; // 127.77.64.0 to 127.77.127.255. Nothing uses these addresses.
            var mark = new System.Net.IPAddress([127, 77, (byte)(64 + (n >> 8)), (byte)n]);
            if (_markFilter is { } before) Check(FwpmFilterDeleteById0(_engine, before), "Delete filter");
            var now = Add(FilterGroup.Check, new FilterSpec { Name = "Check", Layer = FilterLayer.OutboundV4, Permit = false, Weight = 15, Protocol = 6, Remote = new Cidr(mark, 32) });
            Check(FwpmTransactionCommit0(_engine), "Commit");
            (_marks, _markFilter, Mark) = (n, now, mark);
            return ids;
        }
        catch { FwpmTransactionAbort0(_engine); throw; }
    }

    ulong? Add(FilterGroup group, FilterSpec s)
    {
        int ranges = s.Ranges?.Count ?? 0;
        // Six fixed conditions, then one of 40 bytes with 64 bytes of data for each range.
        byte* cond = (byte*)NativeMemory.AllocZeroed((nuint)(40 * (6 + ranges) + 64 * ranges));
        byte* mem = stackalloc byte[96]; // Backing storage for values passed by pointer.
        new Span<byte>(mem, 96).Clear();
        char* kernel = stackalloc char[8];
        (FilterCompiler.Kernel + "\0").CopyTo(new Span<char>(kernel, 8));
        int n = 0;
        nint appId = 0;
        void Cond(byte* c, Guid field, uint match, uint type, ulong value) { byte* e = c + 40 * n++; *(Guid*)e = field; *(uint*)(e + 16) = match; *(uint*)(e + 24) = type; *(ulong*)(e + 32) = value; }
        try
        {
            if (s.LoopbackOnly) Cond(cond, CondFlags, 6 /* FLAGS_ALL_SET */, 3, 1);
            if (s.AppPath == FilterCompiler.Kernel)
            {
                // Its name is no file, so Windows cannot look it up: a blob with the name itself.
                *(uint*)(mem + 72) = (uint)(FilterCompiler.Kernel.Length + 1) * 2;
                *(char**)(mem + 80) = kernel;
                Cond(cond, CondApp, 0, 12, (ulong)(mem + 72));
            }
            else if (s.AppPath is not null)
            {
                uint rc = FwpmGetAppIdFromFileName0(s.AppPath, out appId);
                if (rc is 2 or 3 or 15 or 21 or 53 or 55 or 67 or 1005 or 1006 or 1167) return null; // An uninstalled program, or one on a missing drive, has no traffic to filter. The caller renews the filters when it returns.
                Check(rc, "Application id");
                Cond(cond, CondApp, 0, 12, (ulong)appId);
            }
            if (s.Protocol is { } proto) Cond(cond, CondProtocol, 0, 1, proto);
            if (s.RemotePort is { } port)
            {
                if (port.From == port.To) Cond(cond, CondRemotePort, 0, 2, port.From);
                else
                {
                    *(uint*)mem = 2; *(ushort*)(mem + 8) = port.From; *(uint*)(mem + 16) = 2; *(ushort*)(mem + 24) = port.To;
                    Cond(cond, CondRemotePort, 5, 0x102, (ulong)mem);
                }
            }
            if (s.Remote is { } net)
            {
                byte* a = mem + 32;
                var bytes = net.Address.GetAddressBytes();
                if (bytes.Length == 4)
                {
                    *(uint*)a = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                    *(uint*)(a + 4) = net.PrefixLength == 0 ? 0 : uint.MaxValue << (32 - net.PrefixLength);
                    Cond(cond, CondRemoteAddress, 0, 0x100, (ulong)a);
                }
                else
                {
                    bytes.CopyTo(new Span<byte>(a, 16));
                    a[16] = (byte)net.PrefixLength;
                    Cond(cond, CondRemoteAddress, 0, 0x101, (ulong)a);
                }
            }
            for (int i = 0; i < ranges; i++)
            {
                byte* r = cond + 40 * (6 + ranges) + 64 * i; // FWP_RANGE0 with the two addresses behind it.
                var (from, to) = s.Ranges![i];
                if (from.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    *(uint*)r = *(uint*)(r + 16) = 3;
                    *(uint*)(r + 8) = BinaryPrimitives.ReadUInt32BigEndian(from.GetAddressBytes());
                    *(uint*)(r + 24) = BinaryPrimitives.ReadUInt32BigEndian(to.GetAddressBytes());
                }
                else
                {
                    *(uint*)r = *(uint*)(r + 16) = 11;
                    from.TryWriteBytes(new Span<byte>(r + 32, 16), out _); *(byte**)(r + 8) = r + 32;
                    to.TryWriteBytes(new Span<byte>(r + 48, 16), out _); *(byte**)(r + 24) = r + 48;
                }
                Cond(cond, CondRemoteAddress, 5, 0x102, (ulong)r);
            }
            if (s.InterfaceLuid is { } luid) { *(ulong*)(mem + 64) = luid; Cond(cond, CondInterface, 0, 4, (ulong)(mem + 64)); }

            byte* f = stackalloc byte[200];
            new Span<byte>(f, 200).Clear();
            fixed (char* name = "NEXUS: " + s.Name)
            fixed (Guid* prov = &Provider)
            {
                *(char**)(f + 16) = name;
                *(Guid**)(f + 40) = prov;
                *(Guid*)(f + 64) = Layers[s.Layer];
                *(Guid*)(f + 80) = Sublayers[group].Key;
                *(uint*)(f + 96) = 1;          // Weight as FWP_UINT8
                *(f + 104) = s.Weight;
                *(int*)(f + 112) = n;
                *(byte**)(f + 120) = n == 0 ? null : cond;
                *(uint*)(f + 128) = s.Permit ? 0x1002u : 0x1001u;
                Check(FwpmFilterAdd0(_engine, f, 0, out ulong id), $"Add filter '{s.Name}'");
                return id;
            }
        }
        finally { NativeMemory.Free(cond); if (appId != 0) FwpmFreeMemory0(ref appId); }
    }

    /// <summary>FWP_E_TIMEOUT: another program held the lock for changes too long.</summary>
    public const int Busy = unchecked((int)0x80320012);

    public void Subscribe(Action<DropEvent> handler)
    {
        _callback = (_, e) =>
        {
            try
            {
                if (*(uint*)(e + 104) != 3) return; // CLASSIFY_DROP
                uint flags = *(uint*)(e + 8);
                bool v6 = *(uint*)(e + 12) == 1;
                var ip = v6 ? new System.Net.IPAddress(new ReadOnlySpan<byte>(e + 36, 16)) : new System.Net.IPAddress(BinaryPrimitives.ReverseEndianness(*(uint*)(e + 36)));
                int blob = *(int*)(e + 64);
                string? app = (flags & 0x20) != 0 && blob > 2 ? DevicePath.ToDos(Encoding.Unicode.GetString(*(byte**)(e + 72), blob - 2)) : null;
                handler(new DropEvent(**(ulong**)(e + 112), app, ip, *(ushort*)(e + 54), *(e + 16)));
            }
            catch (Exception) { } // Never unwind into native code.
        };
        byte* sub = stackalloc byte[32];
        new Span<byte>(sub, 32).Clear();
        Check(FwpmNetEventSubscribe1(_engine, sub, Marshal.GetFunctionPointerForDelegate(_callback), 0, out _events), "Subscribe to events");
    }

    static void Check(uint rc, string what)
    {
        if (rc != 0) throw new Win32Exception(unchecked((int)rc), $"{what} failed (0x{rc:X8})");
    }

    public void Dispose()
    {
        if (_engine == 0) return;
        if (_events != 0) FwpmNetEventUnsubscribe0(_engine, _events);
        FwpmEngineClose0(_engine);
        _engine = _events = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void NetEventCallback(nint context, byte* netEvent);
    [LibraryImport("fwpuclnt.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint FwpmEngineOpen0(string? server, uint authn, nint identity, byte* session, out nint engine);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmEngineClose0(nint engine);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmProviderAdd0(nint engine, byte* provider, nint sd);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmSubLayerAdd0(nint engine, byte* sublayer, nint sd);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmFilterAdd0(nint engine, byte* filter, nint sd, out ulong id);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmFilterDeleteById0(nint engine, ulong id);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmTransactionBegin0(nint engine, uint flags);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmTransactionCommit0(nint engine);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmTransactionAbort0(nint engine);
    [LibraryImport("fwpuclnt.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint FwpmGetAppIdFromFileName0(string path, out nint blob);
    [LibraryImport("fwpuclnt.dll")] private static partial void FwpmFreeMemory0(ref nint p);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmNetEventSubscribe1(nint engine, byte* sub, nint callback, nint context, out nint handle);
    [LibraryImport("fwpuclnt.dll")] private static partial uint FwpmNetEventUnsubscribe0(nint engine, nint handle);
}
