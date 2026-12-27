using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Nexus.Domain;

namespace Nexus.Engine.Vpn;

public sealed record WireGuardStats(DateTimeOffset? LastHandshake, ulong TxBytes, ulong RxBytes);

/// <summary>Kernel WireGuard through the official WireGuardNT library. The adapter vanishes when the process ends.</summary>
sealed unsafe class WireGuardAdapter : IDisposable
{
    const int InterfaceSize = 80, PeerSize = 136, AllowedIpSize = 24;
    static nint F(string name) => NativeLibrary.GetExport(NativeLibraries.Load("wireguard.dll"), name);
    nint _h;

    public ulong Luid { get; }

    public WireGuardAdapter(string name, Guid id)
    {
        fixed (char* n = name)
        fixed (char* t = "NEXUS")
            _h = ((delegate* unmanaged[Stdcall]<char*, char*, Guid*, nint>)F("WireGuardCreateAdapter"))(n, t, &id);
        if (_h == 0) throw new Win32Exception(Marshal.GetLastSystemError(), "WireGuard adapter could not be created");
        ulong luid;
        ((delegate* unmanaged[Stdcall]<nint, ulong*, void>)F("WireGuardGetAdapterLUID"))(_h, &luid);
        Luid = luid;
    }

    /// <summary>Binary layout from wireguard.h: interface (80), peer (136), then one 24-byte entry per allowed range.</summary>
    public static byte[] Serialize(WireGuardConfig c, IPEndPoint endpoint)
    {
        var b = new byte[InterfaceSize + PeerSize + AllowedIpSize * c.AllowedIps.Count];
        var s = b.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(s, 2u | 8u | (c.ListenPort is null ? 0u : 4u)); // private key, replace peers, port
        BinaryPrimitives.WriteUInt16LittleEndian(s[4..], (ushort)(c.ListenPort ?? 0));
        Convert.FromBase64String(c.PrivateKey).CopyTo(s[6..]);
        BinaryPrimitives.WriteUInt32LittleEndian(s[72..], 1);
        var p = s[InterfaceSize..];
        BinaryPrimitives.WriteUInt32LittleEndian(p, 1u | 8u | 32u | (c.PresharedKey is null ? 0u : 2u) | (c.KeepAlive is null ? 0u : 4u));
        Convert.FromBase64String(c.PeerPublicKey).CopyTo(p[8..]);
        if (c.PresharedKey is not null) Convert.FromBase64String(c.PresharedKey).CopyTo(p[40..]);
        BinaryPrimitives.WriteUInt16LittleEndian(p[72..], (ushort)(c.KeepAlive ?? 0));
        NetConfig.WriteSockaddr(p.Slice(76, 28), endpoint);
        BinaryPrimitives.WriteUInt32LittleEndian(p[128..], (uint)c.AllowedIps.Count);
        for (int i = 0; i < c.AllowedIps.Count; i++)
        {
            var a = p[(PeerSize + i * AllowedIpSize)..];
            c.AllowedIps[i].Address.GetAddressBytes().CopyTo(a);
            BinaryPrimitives.WriteUInt16LittleEndian(a[16..], (ushort)(c.AllowedIps[i].Address.AddressFamily == AddressFamily.InterNetwork ? 2 : 23));
            a[18] = (byte)c.AllowedIps[i].PrefixLength;
        }
        return b;
    }

    public void Configure(WireGuardConfig c, IPEndPoint endpoint)
    {
        var b = Serialize(c, endpoint);
        try
        {
            // WireGuardNT requires an 8-byte aligned buffer.
            byte* mem = (byte*)NativeMemory.AlignedAlloc((nuint)b.Length, 8);
            try
            {
                b.CopyTo(new Span<byte>(mem, b.Length));
                if (((delegate* unmanaged[Stdcall]<nint, byte*, uint, int>)F("WireGuardSetConfiguration"))(_h, mem, (uint)b.Length) == 0)
                    throw new Win32Exception(Marshal.GetLastSystemError(), "WireGuard rejected the configuration");
            }
            finally { CryptographicOperations.ZeroMemory(new Span<byte>(mem, b.Length)); NativeMemory.AlignedFree(mem); }
        }
        finally { CryptographicOperations.ZeroMemory(b); }
    }

    public void SetUp(bool up)
    {
        if (((delegate* unmanaged[Stdcall]<nint, int, int>)F("WireGuardSetAdapterState"))(_h, up ? 1 : 0) == 0)
            throw new Win32Exception(Marshal.GetLastSystemError(), "WireGuard adapter state could not be changed");
    }

    public WireGuardStats Stats()
    {
        uint size = 64 * 1024;
        byte* mem = (byte*)NativeMemory.AlignedAlloc(size, 8);
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, byte*, uint*, int>)F("WireGuardGetConfiguration"))(_h, mem, &size) == 0)
                throw new Win32Exception(Marshal.GetLastSystemError(), "WireGuard state could not be read");
            byte* p = mem + InterfaceSize;
            ulong hs = *(ulong*)(p + 120);
            return new WireGuardStats(hs == 0 ? null : DateTimeOffset.FromFileTime((long)hs), *(ulong*)(p + 104), *(ulong*)(p + 112));
        }
        finally { CryptographicOperations.ZeroMemory(new Span<byte>(mem, 64 * 1024)); NativeMemory.AlignedFree(mem); }
    }

    public static bool RemoveDriver() => ((delegate* unmanaged[Stdcall]<int>)F("WireGuardDeleteDriver"))() != 0;

    public void Dispose()
    {
        if (_h == 0) return;
        ((delegate* unmanaged[Stdcall]<nint, void>)F("WireGuardCloseAdapter"))(_h);
        _h = 0;
    }
}
