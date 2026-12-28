using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Security.Cryptography;

namespace Nexus.Engine.Vpn;

/// <summary>
/// One TCP connection terminated inside NEXUS (RFC 9293 subset). The other end is this PC's own TCP stack across a
/// lossless in-memory adapter, so there is flow control and retransmission but no congestion control.
/// Terminating here means no listening port, so no firewall product has to accept inbound connections.
/// </summary>
sealed class TcpFlow : Stream
{
    const byte Fin = 1, Syn = 2, Rst = 4, Psh = 8, Ack = 16;
    const int ReceiveMax = 512 * 1024, SendMax = 512 * 1024, Scale = 4, Attempts = 12;
    const long FirstRto = 300, MaxRto = 5000;

    sealed class Segment { public uint Seq; public byte[] Data = []; public int Length; public bool Fin; }

    readonly object _gate = new();
    readonly IPacketDevice _device;
    readonly uint _localIp, _remoteIp;
    readonly ushort _localPort, _remotePort;
    readonly Pipe _rx = new(new PipeOptions(pauseWriterThreshold: 0, resumeWriterThreshold: 0, useSynchronizationContext: false));
    readonly Queue<Segment> _unacked = new();
    readonly uint _iss = BinaryPrimitives.ReadUInt32LittleEndian(RandomNumberGenerator.GetBytes(4));
    TaskCompletionSource _writable = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _established = new(TaskCreationOptions.RunContinuationsAsynchronously);

    uint _irs, _sndUna, _sndNxt, _sndWnd, _rcvNxt, _recover, _advertised;
    int _peerScale, _mss = 536, _unread, _dupAcks, _tries;
    bool _scaling, _active, _isEstablished, _finSent, _finAcked, _finReceived, _dead, _waiting;
    long _progress = Environment.TickCount64, _rto = FirstRto, _closedAt;

    public TcpFlow(IPacketDevice device, uint localIp, ushort localPort, uint remoteIp, ushort remotePort)
    {
        (_device, _localIp, _localPort, _remoteIp, _remotePort) = (device, localIp, localPort, remoteIp, remotePort);
        _sndUna = _sndNxt = _recover = _iss;
    }

    public Task Established => _established.Task;
    /// <summary>True when nothing more can arrive and the entry may be forgotten.</summary>
    public bool Finished { get { lock (_gate) return _dead || (_closedAt != 0 && Environment.TickCount64 - _closedAt > 2000); } }

    static int Diff(uint a, uint b) => (int)(a - b);

    /// <summary>Opens a connection from this side. The product only accepts connections; tests use both roles.</summary>
    internal void Connect() { lock (_gate) { _active = true; _sndNxt = _iss + 1; SendSyn(); } }

    /// <summary>Handles one packet from the adapter. Returns false when a new SYN should replace this finished flow.</summary>
    public bool OnPacket(in IpPacket p)
    {
        lock (_gate)
        {
            byte flags = p.TcpFlags;
            uint seq = p.TcpSeq, ack = p.TcpAck;
            if (_dead) return (flags & (Syn | Ack)) != Syn;
            if ((flags & Rst) != 0)
            {
                // Accept a reset only at the expected position, so stray packets cannot kill a connection.
                if (_active && !_isEstablished ? ack == _sndNxt : Diff(seq, _rcvNxt) is >= 0 and < ReceiveMax) Die(new IOException("The application closed the connection."), sendReset: false);
                return true;
            }
            if ((flags & Syn) != 0) return OnSyn(p, flags, seq, ack);
            if ((flags & Ack) == 0) return true;
            OnAck(p, ack);
            if (_dead || !_isEstablished) return true;

            var data = p.TcpPayload;
            bool fin = (flags & Fin) != 0;
            if (data.Length == 0 && !fin) { if (Diff(seq, _rcvNxt) < 0) SendAck(); return true; } // Keepalives and window probes want an answer.
            int skip = Diff(_rcvNxt, seq);
            if (skip < 0) { SendAck(); return true; } // A gap: the duplicate ACK asks for the missing part.
            if (skip < data.Length && !_finReceived)
            {
                var fresh = data[skip..];
                int room = ReceiveMax - _unread;
                if (fresh.Length > room) { fresh = fresh[..room]; fin = false; }
                if (fresh.Length > 0)
                {
                    fresh.CopyTo(_rx.Writer.GetSpan(fresh.Length));
                    _rx.Writer.Advance(fresh.Length);
                    _unread += fresh.Length;
                    _rcvNxt += (uint)fresh.Length;
                    _ = _rx.Writer.FlushAsync();
                }
            }
            if (fin && !_finReceived && seq + (uint)data.Length == _rcvNxt) { _finReceived = true; _rcvNxt++; _rx.Writer.Complete(); CheckClosed(); }
            SendAck();
            return true;
        }
    }

    bool OnSyn(in IpPacket p, byte flags, uint seq, uint ack)
    {
        if (_active)
        {
            if ((flags & Ack) == 0 || ack != _iss + 1) return true;
            if (!_isEstablished) { Options(p); _rcvNxt = seq + 1; _sndUna = ack; _sndWnd = p.TcpWindow; Establish(); }
            SendAck();
            return true;
        }
        if ((flags & Ack) != 0) return true;
        if (_sndNxt != _iss)
        {
            if (seq != _irs) return false; // The program reuses the port for a new connection.
            if (!_isEstablished) SendSyn();
            return true;
        }
        Options(p);
        (_irs, _rcvNxt) = (seq, seq + 1);
        _sndWnd = p.TcpWindow;
        _sndNxt = _iss + 1;
        SendSyn();
        return true;
    }

    void Options(in IpPacket p)
    {
        var o = p.TcpOptions;
        while (o.Length > 0)
        {
            if (o[0] == 0) break;
            if (o[0] == 1) { o = o[1..]; continue; }
            if (o.Length < 2 || o[1] < 2 || o[1] > o.Length) break;
            if (o[0] == 2 && o[1] == 4) _mss = Math.Clamp(BinaryPrimitives.ReadUInt16BigEndian(o[2..]), (ushort)256, (ushort)1460);
            if (o[0] == 3 && o[1] == 3) (_scaling, _peerScale) = (true, Math.Min((int)o[2], 14));
            o = o[o[1]..];
        }
    }

    void Establish() { _isEstablished = true; (_tries, _rto, _progress) = (0, FirstRto, Environment.TickCount64); _established.TrySetResult(); Wake(); }

    void OnAck(in IpPacket p, uint ack)
    {
        if (Diff(ack, _sndNxt) > 0) { SendAck(); return; }
        uint window = (uint)p.TcpWindow << (_scaling ? _peerScale : 0);
        if (!_isEstablished) { if (ack != _iss + 1) return; _sndUna = ack; _sndWnd = window; Establish(); return; }
        int advanced = Diff(ack, _sndUna);
        if (advanced < 0) return;
        bool sameWindow = window == _sndWnd;
        _sndWnd = window;
        if (advanced > 0)
        {
            _sndUna = ack;
            while (_unacked.TryPeek(out var s) && Diff(ack, s.Seq + (uint)s.Length + (s.Fin ? 1u : 0u)) >= 0)
            {
                _unacked.Dequeue();
                if (s.Fin) { _finAcked = true; CheckClosed(); }
                else ArrayPool<byte>.Shared.Return(s.Data);
            }
            (_dupAcks, _tries, _rto, _progress) = (0, 0, FirstRto, Environment.TickCount64);
            if (Diff(_recover, ack) > 0) ResendFirst(); // More was lost in the same burst.
        }
        else if (_unacked.Count > 0 && sameWindow && p.TcpPayload.Length == 0 && ++_dupAcks == 3) { _recover = _sndNxt; ResendFirst(); }
        Wake();
    }

    void Wake() { if (!_waiting) return; _waiting = false; var w = _writable; _writable = new(TaskCreationOptions.RunContinuationsAsynchronously); w.TrySetResult(); }
    void CheckClosed() { if (_finAcked && _finReceived && _closedAt == 0) _closedAt = Environment.TickCount64; }

    void ResendFirst() { if (_unacked.TryPeek(out var s)) { _progress = Environment.TickCount64; Emit((byte)(Ack | (s.Fin ? Fin : Psh)), s.Seq, s.Data.AsSpan(0, s.Length)); } }

    /// <summary>Retransmission and zero-window probing; called several times a second.</summary>
    public void Tick(long now)
    {
        lock (_gate)
        {
            if (_dead || now - _progress < _rto) return;
            bool synPending = !_isEstablished && _sndNxt != _iss, probe = _unacked.Count == 0 && _waiting && _sndWnd == 0;
            if (!synPending && !probe && _unacked.Count == 0) return;
            _progress = now;
            _rto = Math.Min(_rto * 2, MaxRto);
            // A closed window may legitimately last forever; lost segments may not.
            if (probe) { Emit(Ack, _sndNxt - 1, []); return; }
            if (++_tries > Attempts) { Die(new IOException("The application stopped answering."), sendReset: true); return; }
            if (synPending) SendSyn();
            else { _recover = _sndNxt; ResendFirst(); }
        }
    }

    uint Window() { int free = Math.Max(0, ReceiveMax - _unread); return (uint)Math.Min(free >> (_scaling ? Scale : 0), 65535); }

    void SendSyn()
    {
        bool scale = _active || _scaling;
        Span<byte> options = [2, 4, 1460 >> 8, 1460 & 255, 1, 3, 3, Scale];
        _device.Write(IpPacket.BuildTcp(_localIp, _localPort, _remoteIp, _remotePort, _iss, _active ? 0 : _rcvNxt, _active ? Syn : (byte)(Syn | Ack), 65535, scale ? options : options[..4], []));
    }

    void SendAck() => Emit(Ack, _sndNxt, []);

    void Emit(byte flags, uint seq, ReadOnlySpan<byte> data)
    {
        uint w = Window();
        _advertised = w << (_scaling ? Scale : 0);
        _device.Write(IpPacket.BuildTcp(_localIp, _localPort, _remoteIp, _remotePort, seq, _rcvNxt, flags, (ushort)w, [], data));
    }

    void Die(Exception reason, bool sendReset)
    {
        if (_dead) return;
        if (sendReset && _sndNxt != _iss) Emit(Rst | Ack, _sndNxt, []);
        _dead = true;
        while (_unacked.TryDequeue(out var s)) if (!s.Fin) ArrayPool<byte>.Shared.Return(s.Data);
        if (!_finReceived) { _finReceived = true; _rx.Writer.Complete(reason); }
        _established.TrySetException(reason);
        _ = _established.Task.Exception; // Observed: a flow may die before anyone waits for it.
        Wake();
    }

    /// <summary>Resets the connection, so the application sees a failure at once.</summary>
    public void Abort() { lock (_gate) Die(new IOException("The connection was aborted."), sendReset: true); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        var r = await _rx.Reader.ReadAsync(ct).ConfigureAwait(false);
        int n = (int)Math.Min(r.Buffer.Length, buffer.Length);
        r.Buffer.Slice(0, n).CopyTo(buffer.Span);
        _rx.Reader.AdvanceTo(r.Buffer.GetPosition(n));
        if (n > 0)
            lock (_gate)
            {
                _unread -= n;
                // Tell the sender about new room, but only in useful steps.
                if (!_dead && !_finReceived && ReceiveMax - _unread - (int)_advertised >= ReceiveMax / 4) SendAck();
            }
        return n;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        while (data.Length > 0)
        {
            Task wait;
            lock (_gate)
            {
                if (_dead || _finSent) throw new IOException("The connection is closed.");
                while (data.Length > 0 && _isEstablished)
                {
                    int room = (int)Math.Min(_sndWnd, SendMax) - Diff(_sndNxt, _sndUna), n = Math.Min(Math.Min(room, _mss), data.Length);
                    // Avoid tiny segments while the window is nearly full.
                    if (n <= 0 || (n < _mss && n < data.Length && _unacked.Count > 0)) break;
                    var s = new Segment { Seq = _sndNxt, Data = ArrayPool<byte>.Shared.Rent(n), Length = n };
                    data.Span[..n].CopyTo(s.Data);
                    data = data[n..];
                    if (_unacked.Count == 0) _progress = Environment.TickCount64;
                    _unacked.Enqueue(s);
                    _sndNxt += (uint)n;
                    Emit((byte)(Ack | (data.Length == 0 ? Psh : 0)), s.Seq, s.Data.AsSpan(0, n));
                }
                if (data.Length == 0) return;
                if (!_waiting) { _waiting = true; if (_unacked.Count == 0) _progress = Environment.TickCount64; }
                wait = _writable.Task;
            }
            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Half-close: no more data from this side, reading continues.</summary>
    public void CompleteWrites()
    {
        lock (_gate)
        {
            if (_dead || _finSent || !_isEstablished) return;
            _finSent = true;
            if (_unacked.Count == 0) _progress = Environment.TickCount64;
            _unacked.Enqueue(new Segment { Seq = _sndNxt, Fin = true });
            _sndNxt++;
            Emit(Fin | Ack, _sndNxt - 1, []);
        }
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
    public override int Read(byte[] b, int o, int c) => ReadAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] b, int o, int c) => WriteAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => ReadAsync(b.AsMemory(o, c), ct).AsTask();
    public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) => WriteAsync(b.AsMemory(o, c), ct).AsTask();
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
}
