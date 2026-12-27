using Nexus.Engine.Dns;

namespace Nexus.Engine.Dns;

public sealed record CacheHit(byte[] Response, bool Stale);

/// <summary>Bounded LRU cache honouring TTLs (RFC 2308 for negative answers, RFC 8767 for serving stale data).</summary>
public sealed class DnsCache(TimeProvider time, int capacity = 4096)
{
    static readonly TimeSpan StaleWindow = TimeSpan.FromHours(1);
    sealed record Entry(string Key, byte[] Response, int[] TtlOffsets, DateTimeOffset Stored, DateTimeOffset Expires);
    readonly object _gate = new();
    readonly Dictionary<string, LinkedListNode<Entry>> _map = [];
    readonly LinkedList<Entry> _lru = [];

    public int Count { get { lock (_gate) return _map.Count; } }
    public static string Key(DnsQuestion q) => $"{q.Name}|{q.Type}|{q.Class}";

    public CacheHit? Get(DnsQuestion q, ushort id)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(Key(q), out var n)) return null;
            var now = time.GetUtcNow();
            var e = n.Value;
            if (now > e.Expires + StaleWindow) { _map.Remove(e.Key); _lru.Remove(n); return null; }
            _lru.Remove(n);
            _lru.AddLast(n);
            bool stale = now >= e.Expires;
            return new CacheHit(DnsMessage.Reissue(e.Response, e.TtlOffsets, id, (uint)(now - e.Stored).TotalSeconds, stale ? 30u : null), stale);
        }
    }

    public void Put(byte[] response, DnsMessage m)
    {
        if (m.Truncated || m.Rcode is not (DnsRcode.NoError or DnsRcode.NxDomain)) return;
        uint ttl;
        if (m.Answers.Count > 0) ttl = m.Answers.Min(a => a.Ttl);
        else
        {
            var soa = m.Authority.FirstOrDefault(a => a.Type == (ushort)DnsType.SOA);
            if (soa is null) return; // A negative answer without SOA must not be cached.
            ttl = Math.Min(Math.Min(soa.Ttl, uint.TryParse(soa.Text, out var min) ? min : 60), 900);
        }
        if (ttl == 0) return;
        var now = time.GetUtcNow();
        var e = new Entry(Key(m.Question), response, m.WithTtl.Select(r => r.TtlOffset).ToArray(), now, now.AddSeconds(Math.Min(ttl, 86400)));
        lock (_gate)
        {
            if (_map.Remove(e.Key, out var old)) _lru.Remove(old);
            _map[e.Key] = _lru.AddLast(e);
            if (_map.Count > capacity) { _map.Remove(_lru.First!.Value.Key); _lru.RemoveFirst(); }
        }
    }

    public void Clear() { lock (_gate) { _map.Clear(); _lru.Clear(); } }
}
