using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nexus.Application;
using Nexus.Domain;

namespace Nexus.Infrastructure;

/// <summary>One serialized connection in WAL mode. Every value is passed as a parameter.</summary>
public sealed class SqliteRepository : IRepository, IDisposable
{
    const int SchemaVersion = 2;
    readonly SqliteConnection _db;
    readonly object _gate = new();

    public SqliteRepository(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA cache_size=-1024; PRAGMA temp_store=MEMORY;");
        long version = Scalar("PRAGMA user_version");
        if (version > SchemaVersion) throw new InvalidOperationException($"Database version {version} was created by a newer NEXUS.");
        if (version < 1)
            Exec("""
                BEGIN;
                CREATE TABLE document(kind TEXT NOT NULL, id TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY(kind,id)) WITHOUT ROWID;
                CREATE TABLE secret(id TEXT PRIMARY KEY, cipher BLOB NOT NULL) WITHOUT ROWID;
                CREATE TABLE connection(at INTEGER NOT NULL, app TEXT NOT NULL, remote TEXT NOT NULL, domain TEXT, json TEXT NOT NULL);
                CREATE INDEX ix_connection_at ON connection(at);
                CREATE TABLE dns(at INTEGER NOT NULL, name TEXT NOT NULL, app TEXT, json TEXT NOT NULL);
                CREATE INDEX ix_dns_at ON dns(at);
                CREATE TABLE blocked(at INTEGER NOT NULL, app TEXT, remote TEXT NOT NULL, json TEXT NOT NULL);
                CREATE INDEX ix_blocked_at ON blocked(at);
                CREATE TABLE site_check(at INTEGER NOT NULL, host TEXT NOT NULL, json TEXT NOT NULL);
                CREATE INDEX ix_site_check ON site_check(host, at);
                CREATE TABLE notification(at INTEGER NOT NULL, json TEXT NOT NULL);
                CREATE TABLE audit(at INTEGER NOT NULL, action TEXT NOT NULL, detail TEXT NOT NULL);
                CREATE TABLE usage(hour INTEGER PRIMARY KEY, down INTEGER NOT NULL, up INTEGER NOT NULL);
                PRAGMA user_version=1;
                COMMIT;
                """);
        else if (version < SchemaVersion) Backup(path, version);
        // Upgrades only add tables, so the data of an older version stays readable as it is.
        if (version < 2)
            Exec("""
                BEGIN;
                CREATE TABLE app_usage(hour INTEGER NOT NULL, app TEXT NOT NULL, down INTEGER NOT NULL, up INTEGER NOT NULL, PRIMARY KEY(hour, app)) WITHOUT ROWID;
                CREATE TABLE record(at INTEGER NOT NULL, kind TEXT NOT NULL, json TEXT NOT NULL);
                CREATE INDEX ix_record ON record(kind, at);
                PRAGMA user_version=2;
                COMMIT;
                """);
    }

    void Backup(string path, long version)
    {
        var file = $"{path}.v{version}.bak";
        if (!File.Exists(file)) Exec("VACUUM INTO $f", ("$f", file));
    }

    static string J<T>(T v) => JsonSerializer.Serialize(v, IpcProtocol.Json);
    static T P<T>(string s) => JsonSerializer.Deserialize<T>(s, IpcProtocol.Json)!;

    void Exec(string sql, params (string, object?)[] args)
    {
        lock (_gate) { using var c = Command(sql, args); c.ExecuteNonQuery(); }
    }

    long Scalar(string sql) { lock (_gate) { using var c = Command(sql, []); return Convert.ToInt64(c.ExecuteScalar()); } }

    SqliteCommand Command(string sql, (string, object?)[] args)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (k, v) in args) c.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return c;
    }

    List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var c = Command(sql, args);
            using var r = c.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    void Batch<T>(string sql, IReadOnlyList<T> items, Func<T, (string, object?)[]> bind)
    {
        if (items.Count == 0) return;
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            foreach (var i in items) { using var c = Command(sql, bind(i)); c.Transaction = tx; c.ExecuteNonQuery(); }
            tx.Commit();
        }
    }

    public NexusSettings LoadSettings() => LoadAll<NexusSettings>("settings").FirstOrDefault() ?? new NexusSettings();
    public void SaveSettings(NexusSettings s) => Upsert("settings", "current", s);

    public IReadOnlyList<T> LoadAll<T>(string kind) => Query("SELECT json FROM document WHERE kind=$k ORDER BY id", r => P<T>(r.GetString(0)), ("$k", kind));
    public void Upsert<T>(string kind, string id, T value) => Exec("INSERT INTO document VALUES($k,$i,$j) ON CONFLICT(kind,id) DO UPDATE SET json=$j", ("$k", kind), ("$i", id), ("$j", J(value)));
    public void Delete(string kind, string id) => Exec("DELETE FROM document WHERE kind=$k AND id=$i", ("$k", kind), ("$i", id));
    public void SaveSecret(string id, byte[] cipher) => Exec("INSERT INTO secret VALUES($i,$c) ON CONFLICT(id) DO UPDATE SET cipher=$c", ("$i", id), ("$c", cipher));
    public byte[]? LoadSecret(string id) => Query("SELECT cipher FROM secret WHERE id=$i", r => (byte[])r[0], ("$i", id)).FirstOrDefault();
    public void DeleteSecret(string id) => Exec("DELETE FROM secret WHERE id=$i", ("$i", id));

    static long Ms(DateTimeOffset t) => t.ToUnixTimeMilliseconds();
    static string? Like(string? s) => string.IsNullOrWhiteSpace(s) ? null : "%" + s.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    static int Cap(int n) => Math.Clamp(n, 1, 10_000);

    public void AddConnections(IReadOnlyList<ConnectionInfo> closed) =>
        Batch("INSERT INTO connection VALUES($t,$a,$r,$d,$j)", closed, c => [("$t", Ms(c.LastSeen)), ("$a", c.ProcessName), ("$r", c.RemoteAddress), ("$d", c.Domain), ("$j", J(c))]);
    public IReadOnlyList<ConnectionInfo> QueryConnections(HistoryQuery q) =>
        Query("SELECT json FROM connection WHERE at>=$s AND ($q IS NULL OR app LIKE $q ESCAPE '\\' OR remote LIKE $q ESCAPE '\\' OR domain LIKE $q ESCAPE '\\') ORDER BY at DESC LIMIT $n",
            r => P<ConnectionInfo>(r.GetString(0)), ("$s", q.Since is { } s ? Ms(s) : 0), ("$q", Like(q.Search)), ("$n", Cap(q.Limit)));

    public IReadOnlyList<Talk> QueryTalks(string? app, string? path, DateTimeOffset since) =>
        Query("""
            SELECT app, json_extract(json,'$.executablePath') AS p, remote, MAX(domain), json_extract(json,'$.remotePort') AS port, COUNT(*), SUM(json_extract(json,'$.bytesSent')), SUM(json_extract(json,'$.bytesReceived')), MAX(at)
            FROM connection WHERE at>=$s AND ($a IS NULL OR app=$a) GROUP BY app, p, remote, port HAVING $p IS NULL OR p=$p COLLATE NOCASE ORDER BY 9 DESC LIMIT 5000
            """,
            r => new Talk(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt32(4), r.GetInt64(5), r.IsDBNull(6) ? 0 : r.GetInt64(6), r.IsDBNull(7) ? 0 : r.GetInt64(7), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(8))),
            ("$s", Ms(since)), ("$a", app), ("$p", path));

    public void AddDnsQueries(IReadOnlyList<DnsQueryRecord> items) =>
        Batch("INSERT INTO dns VALUES($t,$n,$a,$j)", items, d => [("$t", Ms(d.At)), ("$n", d.Name), ("$a", d.ProcessName), ("$j", J(d))]);
    public IReadOnlyList<DnsQueryRecord> QueryDns(HistoryQuery q) =>
        Query("SELECT json FROM dns WHERE at>=$s AND ($q IS NULL OR name LIKE $q ESCAPE '\\' OR app LIKE $q ESCAPE '\\') ORDER BY at DESC LIMIT $n",
            r => P<DnsQueryRecord>(r.GetString(0)), ("$s", q.Since is { } s ? Ms(s) : 0), ("$q", Like(q.Search)), ("$n", Cap(q.Limit)));

    public void AddBlocked(IReadOnlyList<BlockedConnection> items) =>
        Batch("INSERT INTO blocked VALUES($t,$a,$r,$j)", items, b => [("$t", Ms(b.At)), ("$a", b.Application), ("$r", b.RemoteAddress), ("$j", J(b))]);
    public IReadOnlyList<BlockedConnection> QueryBlocked(HistoryQuery q) =>
        Query("SELECT json FROM blocked WHERE at>=$s AND ($q IS NULL OR app LIKE $q ESCAPE '\\' OR remote LIKE $q ESCAPE '\\') ORDER BY at DESC LIMIT $n",
            r => P<BlockedConnection>(r.GetString(0)), ("$s", q.Since is { } s ? Ms(s) : 0), ("$q", Like(q.Search)), ("$n", Cap(q.Limit)));

    public void AddSiteCheck(SiteCheck c) => Exec("INSERT INTO site_check VALUES($t,$h,$j)", ("$t", Ms(c.At)), ("$h", c.Host), ("$j", J(c)));
    public IReadOnlyList<SiteCheck> QuerySiteChecks(string host, int limit) =>
        Query("SELECT json FROM site_check WHERE host=$h ORDER BY at DESC LIMIT $n", r => P<SiteCheck>(r.GetString(0)), ("$h", host), ("$n", Cap(limit)));

    public void AddNotification(Notification n) => Exec("INSERT INTO notification VALUES($t,$j)", ("$t", Ms(n.At)), ("$j", J(n)));
    public IReadOnlyList<Notification> QueryNotifications(int limit) =>
        Query("SELECT json FROM notification ORDER BY at DESC LIMIT $n", r => P<Notification>(r.GetString(0)), ("$n", Cap(limit)));

    public void AddAudit(string action, string detail) => Exec("INSERT INTO audit VALUES($t,$a,$d)", ("$t", Ms(DateTimeOffset.UtcNow)), ("$a", action), ("$d", detail));
    public IReadOnlyList<AuditEntry> QueryAudit(int limit) =>
        Query("SELECT at,action,detail FROM audit ORDER BY at DESC LIMIT $n", r => new AuditEntry(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetString(1), r.GetString(2)), ("$n", Cap(limit)));

    public void AddUsage(DateTimeOffset hour, long down, long up) =>
        Exec("INSERT INTO usage VALUES($h,$d,$u) ON CONFLICT(hour) DO UPDATE SET down=down+$d, up=up+$u", ("$h", Ms(hour)), ("$d", down), ("$u", up));
    public IReadOnlyList<UsageBucket> QueryUsage(DateTimeOffset since) =>
        Query("SELECT hour,down,up FROM usage WHERE hour>=$s ORDER BY hour", r => new UsageBucket(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetInt64(1), r.GetInt64(2)), ("$s", Ms(since)));

    public void AddAppUsage(DateTimeOffset hour, IReadOnlyList<AppUsage> items) =>
        Batch("INSERT INTO app_usage VALUES($h,$a,$d,$u) ON CONFLICT(hour,app) DO UPDATE SET down=down+$d, up=up+$u", items, i => [("$h", Ms(hour)), ("$a", i.App), ("$d", i.Down), ("$u", i.Up)]);
    public IReadOnlyList<AppUsage> QueryAppUsage(DateTimeOffset since, DateTimeOffset until) =>
        Query("SELECT app,SUM(down),SUM(up) FROM app_usage WHERE hour>=$s AND hour<$e GROUP BY app ORDER BY SUM(down)+SUM(up) DESC", r => new AppUsage(r.GetString(0), r.GetInt64(1), r.GetInt64(2)), ("$s", Ms(since)), ("$e", Ms(until)));
    public IReadOnlyList<UsageBucket> QueryAppUsageByHour(DateTimeOffset since, DateTimeOffset until, string? app) =>
        Query("SELECT hour,SUM(down),SUM(up) FROM app_usage WHERE hour>=$s AND hour<$e AND ($a IS NULL OR app=$a COLLATE NOCASE) GROUP BY hour ORDER BY hour", r => new UsageBucket(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetInt64(1), r.GetInt64(2)), ("$s", Ms(since)), ("$e", Ms(until)), ("$a", app));

    public DateTimeOffset? FirstAppUsage() => Query("SELECT MIN(hour) FROM app_usage", r => r.IsDBNull(0) ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0))).FirstOrDefault();

    public void AddRecord<T>(string kind, DateTimeOffset at, T value) => Exec("INSERT INTO record VALUES($t,$k,$j)", ("$t", Ms(at)), ("$k", kind), ("$j", J(value)));
    public IReadOnlyList<T> QueryRecords<T>(string kind, DateTimeOffset since, int limit) =>
        Query("SELECT json FROM record WHERE kind=$k AND at>=$s ORDER BY at DESC, rowid DESC LIMIT $n", r => P<T>(r.GetString(0)), ("$k", kind), ("$s", Ms(since)), ("$n", Cap(limit)));

    /// <summary>Bounds history by age and by row count, so a busy machine cannot grow the file without limit.</summary>
    public void Trim(int days)
    {
        long cut = Ms(DateTimeOffset.UtcNow.AddDays(-days));
        foreach (var (table, rows) in new[] { ("connection", 200_000), ("dns", 200_000), ("blocked", 50_000), ("site_check", 100_000), ("notification", 5_000), ("audit", 5_000), ("record", 100_000) })
            Exec($"DELETE FROM {table} WHERE at<$c OR rowid <= (SELECT MAX(rowid) FROM {table}) - {rows}", ("$c", cut));
        foreach (var table in new[] { "usage", "app_usage" }) Exec($"DELETE FROM {table} WHERE hour<$c", ("$c", Ms(DateTimeOffset.UtcNow.AddDays(-366))));
    }

    public void Dispose() { lock (_gate) _db.Dispose(); }
}
