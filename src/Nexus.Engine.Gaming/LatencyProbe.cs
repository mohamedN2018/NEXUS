using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Nexus.Domain;

namespace Nexus.Engine.Gaming;

/// <summary>Counters that Windows keeps for one TCP connection. Differences between two reads describe the time between them.</summary>
public readonly record struct TcpPath(ulong SumRttMs, ulong CountRtt, ulong Retransmitted, ulong MinRttMs = 0)
{
    /// <summary>Mean round trip of the segments since an earlier read, or null when none was measured.</summary>
    public double? RttSince(TcpPath earlier) => CountRtt > earlier.CountRtt && SumRttMs >= earlier.SumRttMs ? (double)(SumRttMs - earlier.SumRttMs) / (CountRtt - earlier.CountRtt) : null;
}

/// <summary>Reads the round-trip times that Windows measures for existing connections. Nothing is sent. Needs administrator rights.</summary>
public static unsafe partial class TcpRtt
{
    // TCP_ESTATS_PATH_ROD_v0 has 40 counters. Windows refuses any other size.
    const int PathStats = 3, RodSize = 40 * 4, PktsRetrans = 5, MinRtt = 30, SumRtt = 31, CountRtt = 32;

    [LibraryImport("iphlpapi.dll")] private static partial uint SetPerTcpConnectionEStats(byte* row, int type, byte* rw, uint rwVersion, uint rwSize, uint offset);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetPerTcpConnectionEStats(byte* row, int type, byte* rw, uint rwVersion, uint rwSize, byte* ros, uint rosVersion, uint rosSize, byte* rod, uint rodVersion, uint rodSize);
    [LibraryImport("iphlpapi.dll")] private static partial uint SetPerTcp6ConnectionEStats(byte* row, int type, byte* rw, uint rwVersion, uint rwSize, uint offset);
    [LibraryImport("iphlpapi.dll")] private static partial uint GetPerTcp6ConnectionEStats(byte* row, int type, byte* rw, uint rwVersion, uint rwSize, byte* ros, uint rosVersion, uint rosSize, byte* rod, uint rodVersion, uint rodSize);

    /// <summary>Null when the connection is gone or Windows refuses. The first call switches the measurement on for this connection.</summary>
    public static TcpPath? Read(IPEndPoint local, IPEndPoint remote)
    {
        bool v4 = local.AddressFamily == AddressFamily.InterNetwork;
        byte* row = stackalloc byte[52];
        new Span<byte>(row, 52).Clear();
        *(uint*)row = 5; // Established
        // MIB_TCPROW: state, address, port, address, port. MIB_TCP6ROW has a scope after each address.
        int a = v4 ? 4 : 16, step = v4 ? 8 : 24;
        for (int i = 0; i < 2; i++)
        {
            var ep = i == 0 ? local : remote;
            ep.Address.TryWriteBytes(new Span<byte>(row + 4 + i * step, a), out _);
            BinaryPrimitives.WriteUInt16BigEndian(new Span<byte>(row + 4 + i * step + (v4 ? 4 : 20), 2), (ushort)ep.Port);
        }
        byte on = 0, one = 1;
        byte* rod = stackalloc byte[RodSize];
        uint rc = v4 ? GetPerTcpConnectionEStats(row, PathStats, &on, 0, 1, null, 0, 0, rod, 0, RodSize) : GetPerTcp6ConnectionEStats(row, PathStats, &on, 0, 1, null, 0, 0, rod, 0, RodSize);
        if (rc != 0) return null;
        if (on == 0)
        {
            rc = v4 ? SetPerTcpConnectionEStats(row, PathStats, &one, 0, 1, 0) : SetPerTcp6ConnectionEStats(row, PathStats, &one, 0, 1, 0);
            return rc == 0 ? new TcpPath(0, 0, 0) : null;
        }
        var v = (uint*)rod;
        return new TcpPath(v[SumRtt], v[CountRtt], v[PktsRetrans], v[MinRtt]);
    }
}

/// <summary>One echo request at a time, from a chosen local address, which decides the path that Windows takes.</summary>
public static unsafe partial class Icmp
{
    enum SizeAnswer { Fits, TooBig, Lost }

    [LibraryImport("iphlpapi.dll")] private static partial nint IcmpCreateFile();
    [LibraryImport("iphlpapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IcmpCloseHandle(nint h);
    [LibraryImport("iphlpapi.dll", SetLastError = true)] private static partial uint IcmpSendEcho2Ex(nint h, nint ev, nint apc, nint ctx, uint source, uint dest, byte* data, ushort size, byte* options, byte* reply, uint replySize, uint timeout);

    static double? Send(IPAddress target, IPAddress? source, int timeoutMs)
    {
        nint h = IcmpCreateFile();
        if (h == -1) return null;
        try
        {
            byte* data = stackalloc byte[32], reply = stackalloc byte[256];
            for (int i = 0; i < 32; i++) data[i] = (byte)('a' + i % 23);
            new Span<byte>(reply, 256).Clear();
            long t = Stopwatch.GetTimestamp();
            uint n = IcmpSendEcho2Ex(h, 0, 0, 0, source is null ? 0 : BitConverter.ToUInt32(source.GetAddressBytes()), BitConverter.ToUInt32(target.GetAddressBytes()), data, 32, null, reply, 256, (uint)timeoutMs);
            double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            if (n == 0 || *(uint*)(reply + 4) != 0 || *(uint*)reply != BitConverter.ToUInt32(target.GetAddressBytes())) return null; // An answer from a router on the way is not an answer of the server.
            uint whole = *(uint*)(reply + 8);
            return Math.Clamp(ms, whole, whole + 1); // Windows reports whole milliseconds only.
        }
        finally { IcmpCloseHandle(h); }
    }

    /// <summary>Sends one packet that routers may not split. Size is the whole IP packet.</summary>
    static SizeAnswer SendWhole(IPAddress target, IPAddress? source, int size, int timeoutMs)
    {
        nint h = IcmpCreateFile();
        if (h == -1) return SizeAnswer.Lost;
        try
        {
            var data = new byte[size - 28]; // 20 bytes IP header and 8 bytes ICMP header.
            var reply = new byte[size + 256];
            byte* options = stackalloc byte[16];
            new Span<byte>(options, 16).Clear();
            (options[0], options[2]) = (128, 2); // Time to live, "don't fragment".
            fixed (byte* d = data, r = reply)
            {
                uint n = IcmpSendEcho2Ex(h, 0, 0, 0, source is null ? 0 : BitConverter.ToUInt32(source.GetAddressBytes()), BitConverter.ToUInt32(target.GetAddressBytes()), d, (ushort)data.Length, options, r, (uint)reply.Length, (uint)timeoutMs);
                uint status = n == 0 ? (uint)Marshal.GetLastPInvokeError() : *(uint*)(r + 4);
                return status == 11009 ? SizeAnswer.TooBig : n != 0 && status == 0 ? SizeAnswer.Fits : SizeAnswer.Lost;
            }
        }
        finally { IcmpCloseHandle(h); }
    }

    /// <summary>Finds the largest packet that reaches the target in one piece. Path is null when the target does not answer pings.</summary>
    public static Task<(int? Path, bool Silent)> PathMtuAsync(IPAddress target, IPAddress? source, CancellationToken ct) => Task.Run<(int?, bool)>(() =>
    {
        bool silent = false; // Large packets disappear without a message. Programs then wait instead of sending smaller ones.
        bool Fits(int size)
        {
            for (int i = 0; i < 3; i++)
            {
                ct.ThrowIfCancellationRequested();
                switch (SendWhole(target, source, size, 1000)) { case SizeAnswer.Fits: return true; case SizeAnswer.TooBig: return false; }
            }
            silent = true;
            return false;
        }
        int low = 576, high = 1500;
        if (!Fits(low)) return (null, false);
        if (Fits(high)) return (high, false);
        while (high - low > 1) { int mid = (low + high) / 2; if (Fits(mid)) low = mid; else high = mid; }
        return (low, silent);
    }, ct);

    /// <summary>Round trip in milliseconds, or null without an answer. IPv4 only.</summary>
    public static Task<double?> PingAsync(IPAddress target, IPAddress? source, int timeoutMs = 1000) =>
        target.AddressFamily == AddressFamily.InterNetwork ? Task.Run(() => Send(target, source, timeoutMs)) : Task.FromResult<double?>(null);
}

/// <summary>Traffic of one connection of the game since the last look.</summary>
public readonly record struct GameFlow(TransportProtocol Protocol, IPEndPoint Local, IPEndPoint Remote, long Bytes);

/// <summary>
/// Decides which address is the game server. Games also talk to shops, voice chat and statistics, so the choice goes to
/// the address with the most traffic over the last seconds, and real-time UDP counts more than web connections.
/// </summary>
public sealed class ServerFinder
{
    readonly Dictionary<(TransportProtocol, IPEndPoint), (double Score, GameFlow Flow)> _seen = [];
    public GameFlow? Current { get; private set; }

    public GameFlow? Update(IEnumerable<GameFlow> flows)
    {
        foreach (var k in _seen.Keys.ToList()) _seen[k] = (_seen[k].Score * 0.7, _seen[k].Flow);
        foreach (var f in flows)
        {
            if (f.Remote.Port is 53 or 123 || f.Bytes <= 0) continue;
            double weight = f.Protocol == TransportProtocol.Udp ? (f.Remote.Port == 443 ? 0.3 : 4) : f.Remote.Port is 80 or 443 ? 0.1 : 2;
            var k = (f.Protocol, f.Remote);
            _seen[k] = ((_seen.TryGetValue(k, out var old) ? old.Score : 0) + f.Bytes * weight, f);
        }
        foreach (var k in _seen.Where(p => p.Value.Score < 50).Select(p => p.Key).ToList()) _seen.Remove(k);
        if (_seen.Count == 0) { Current = null; return null; }
        var best = _seen.Values.MaxBy(v => v.Score);
        // The present server stays unless another one is clearly ahead; otherwise the figures would jump between two.
        if (Current is { } c && _seen.TryGetValue((c.Protocol, c.Remote), out var now) && best.Score < now.Score * 2) best = now;
        Current = best.Flow;
        return Current;
    }
}
