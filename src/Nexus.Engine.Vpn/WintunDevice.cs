using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Nexus.Engine.Vpn;

interface IPacketDevice
{
    void Write(ReadOnlySpan<byte> packet);
}

/// <summary>Layer-3 TUN adapter through the official Wintun library. The adapter vanishes when the process ends.</summary>
sealed unsafe class WintunDevice : IPacketDevice, IDisposable
{
    public delegate void PacketHandler(Span<byte> packet);

    static nint F(string name) => NativeLibrary.GetExport(NativeLibraries.Load("wintun.dll"), name);
    nint _adapter, _session;
    readonly nint _allocate, _send, _receive, _release;
    readonly EventWaitHandle _stop = new(false, EventResetMode.ManualReset);
    readonly ReaderWriterLockSlim _life = new();
    Thread? _reader;

    public ulong Luid { get; }

    public WintunDevice(string name, Guid id)
    {
        fixed (char* n = name)
        fixed (char* t = "NEXUS")
            _adapter = ((delegate* unmanaged[Stdcall]<char*, char*, Guid*, nint>)F("WintunCreateAdapter"))(n, t, &id);
        if (_adapter == 0) throw new Win32Exception(Marshal.GetLastSystemError(), "Wintun adapter could not be created");
        ulong luid;
        ((delegate* unmanaged[Stdcall]<nint, ulong*, void>)F("WintunGetAdapterLUID"))(_adapter, &luid);
        Luid = luid;
        (_allocate, _send, _receive, _release) = (F("WintunAllocateSendPacket"), F("WintunSendPacket"), F("WintunReceivePacket"), F("WintunReleaseReceivePacket"));
    }

    public void Start(PacketHandler handler)
    {
        _session = ((delegate* unmanaged[Stdcall]<nint, uint, nint>)F("WintunStartSession"))(_adapter, 0x400000);
        if (_session == 0) throw new Win32Exception(Marshal.GetLastSystemError(), "Wintun session could not be started");
        _reader = new Thread(() => ReadLoop(handler)) { IsBackground = true, Name = "Wintun", Priority = ThreadPriority.AboveNormal };
        _reader.Start();
    }

    void ReadLoop(PacketHandler handler)
    {
        nint wait = ((delegate* unmanaged[Stdcall]<nint, nint>)F("WintunGetReadWaitEvent"))(_session);
        using var readable = new EventWaitHandle(false, EventResetMode.AutoReset);
        readable.SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(wait, ownsHandle: false);
        var handles = new WaitHandle[] { _stop, readable };
        while (!_stop.WaitOne(0))
        {
            uint size;
            byte* p = ((delegate* unmanaged[Stdcall]<nint, uint*, byte*>)_receive)(_session, &size);
            if (p != null)
            {
                try { handler(new Span<byte>(p, (int)size)); }
                catch (Exception) { } // One malformed packet must not stop the tunnel.
                finally { ((delegate* unmanaged[Stdcall]<nint, byte*, void>)_release)(_session, p); }
                continue;
            }
            if (Marshal.GetLastSystemError() == 38) return; // ERROR_HANDLE_EOF: the adapter is going away.
            WaitHandle.WaitAny(handles, 1000);
        }
    }

    public void Write(ReadOnlySpan<byte> packet)
    {
        _life.EnterReadLock();
        try
        {
            if (_session == 0) return;
            byte* p = ((delegate* unmanaged[Stdcall]<nint, uint, byte*>)_allocate)(_session, (uint)packet.Length);
            if (p == null) return; // Ring full: dropping is normal IP behaviour, TCP recovers.
            packet.CopyTo(new Span<byte>(p, packet.Length));
            ((delegate* unmanaged[Stdcall]<nint, byte*, void>)_send)(_session, p);
        }
        finally { _life.ExitReadLock(); }
    }

    public static bool RemoveDriver() => ((delegate* unmanaged[Stdcall]<int>)F("WintunDeleteDriver"))() != 0;

    public void Dispose()
    {
        _stop.Set();
        _reader?.Join(3000);
        _life.EnterWriteLock();
        try
        {
            if (_session != 0) ((delegate* unmanaged[Stdcall]<nint, void>)F("WintunEndSession"))(_session);
            if (_adapter != 0) ((delegate* unmanaged[Stdcall]<nint, void>)F("WintunCloseAdapter"))(_adapter);
            _session = _adapter = 0;
        }
        finally { _life.ExitWriteLock(); }
    }
}
