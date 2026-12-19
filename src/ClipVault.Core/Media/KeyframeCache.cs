using System.Globalization;
using ClipVault.Config;
using Microsoft.Data.Sqlite;

namespace ClipVault.Media;

// 关键帧全量列表 SQLite 缓存（与媒体库共用 data/library.db，表 keyframe_cache）：键=完整路径，大小/修改时间不符即失效；只保存全量非空结果；容量 LRU + 保留天数滚动过期；读写失败按未命中处理。
public sealed class KeyframeCache
{
    private const long MillisecondsPerDay = 86_400_000L;
    private const string SchemaSql =
        "CREATE TABLE IF NOT EXISTS keyframe_cache (path TEXT PRIMARY KEY, file_size INTEGER NOT NULL, mtime_ticks INTEGER NOT NULL, " +
        "keyframes TEXT NOT NULL, last_access INTEGER NOT NULL DEFAULT 0); " +
        "CREATE INDEX IF NOT EXISTS idx_keyframe_cache_access ON keyframe_cache(last_access);";
    private const string PruneSql =
        "DELETE FROM keyframe_cache WHERE last_access < $cutoff OR path NOT IN (SELECT path FROM keyframe_cache ORDER BY last_access DESC LIMIT $cap);";

    private readonly Func<DateTimeOffset> _clock;
    private int _capacity, _ttlDays;

    public string DbPath { get; }
    public int Capacity => _capacity;
    public int TtlDays => _ttlDays;

    public KeyframeCache(string dbPath, int capacity, int ttlDays, Func<DateTimeOffset>? clock = null)
    {
        DbPath = Path.GetFullPath(dbPath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _capacity = Math.Clamp(capacity, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity);
        _ttlDays = Math.Clamp(ttlDays, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays);
    }

    public void ApplySettings(int capacity, int ttlDays)
    {
        _capacity = Math.Clamp(capacity, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity);
        _ttlDays = Math.Clamp(ttlDays, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays);
        TryWithConn(conn => Prune(conn, NowMs()));
    }

    public void PruneExpired() => TryWithConn(conn => Prune(conn, NowMs()));
    public int Count() =>
        TryWithConn(conn => Convert.ToInt32(Scalar(conn, "SELECT COUNT(*) FROM keyframe_cache"), CultureInfo.InvariantCulture), 0);
    public void Clear() => TryWithConn(conn => Exec(conn, "DELETE FROM keyframe_cache;"));

    public bool TryGet(string filePath, long fileSize, long mtimeUtcTicks, out IReadOnlyList<double> keyframes)
    {
        keyframes = Array.Empty<double>();
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string key = Path.GetFullPath(filePath);
        long now = NowMs();
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            Prune(conn, now);
            long size, mtime;
            string text;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT file_size, mtime_ticks, keyframes FROM keyframe_cache WHERE path=$p";
                cmd.Parameters.AddWithValue("$p", key);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                size = reader.GetInt64(0);
                mtime = reader.GetInt64(1);
                text = reader.GetString(2);
            }
            if (size != fileSize || mtime != mtimeUtcTicks)
            {
                Delete(conn, key);
                return false;
            }
            var parsed = Deserialize(text);
            if (parsed.Count == 0) return false;
            Touch(conn, key, now);
            keyframes = parsed;
            return true;
        }
        catch
        {
            return false; /* 缓存不可用时按未命中处理 */
        }
    }

    public void Put(string filePath, long fileSize, long mtimeUtcTicks, IReadOnlyList<double> keyframes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || keyframes.Count == 0) return;
        string key = Path.GetFullPath(filePath);
        string text = Serialize(keyframes);
        long now = NowMs();
        TryWithConn(conn =>
        {
            using var tx = conn.BeginTransaction();
            long maxAccess = Convert.ToInt64(
                Scalar(conn, "SELECT COALESCE(MAX(last_access), 0) FROM keyframe_cache", tx),
                CultureInfo.InvariantCulture);
            long access = Math.Max(now, maxAccess + 1);
            Exec(conn,
                "INSERT INTO keyframe_cache(path, file_size, mtime_ticks, keyframes, last_access) VALUES($p, $size, $mtime, $data, $access) " +
                "ON CONFLICT(path) DO UPDATE SET file_size=excluded.file_size, mtime_ticks=excluded.mtime_ticks, " +
                "keyframes=excluded.keyframes, last_access=excluded.last_access;",
                tx,
                ("$p", key), ("$size", fileSize), ("$mtime", mtimeUtcTicks), ("$data", text), ("$access", access));
            PruneInTransaction(conn, tx, now);
            tx.Commit();
        });
    }

    public static string Serialize(IReadOnlyList<double> keyframes) =>
        string.Join(',', keyframes.Select(k => k.ToString("R", CultureInfo.InvariantCulture)));

    public static IReadOnlyList<double> Deserialize(string text)
    {
        var result = new List<double>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
                && t >= 0
                && !double.IsNaN(t)
                && !double.IsInfinity(t))
                result.Add(t);
        return result;
    }

    private long NowMs() => _clock().ToUnixTimeMilliseconds();
    private long ExpireCutoffMs(long nowMs) => nowMs - _ttlDays * MillisecondsPerDay;

    private void Prune(SqliteConnection conn, long nowMs)
    {
        using var tx = conn.BeginTransaction();
        PruneInTransaction(conn, tx, nowMs);
        tx.Commit();
    }

    private void PruneInTransaction(SqliteConnection conn, SqliteTransaction tx, long nowMs) =>
        Exec(conn, PruneSql, tx, ("$cutoff", ExpireCutoffMs(nowMs)), ("$cap", _capacity));

    private SqliteConnection Open()
    {
        string? dir = Path.GetDirectoryName(DbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var conn = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DbPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
            }.ToString());
        conn.Open();
        Exec(conn, "PRAGMA busy_timeout=5000;");
        return conn;
    }

    private static void EnsureSchema(SqliteConnection conn) => Exec(conn, SchemaSql);
    private static void Touch(SqliteConnection conn, string key, long nowMs) =>
        Exec(conn,
            "UPDATE keyframe_cache SET last_access = MAX($now, (SELECT COALESCE(MAX(last_access), 0) + 1 FROM keyframe_cache)) WHERE path = $p;",
            null,
            ("$now", nowMs),
            ("$p", key));
    private static void Delete(SqliteConnection conn, string key) =>
        Exec(conn, "DELETE FROM keyframe_cache WHERE path=$p", null, ("$p", key));

    private void TryWithConn(Action<SqliteConnection> action)
    {
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            action(conn);
        }
        catch
        {
            /* 缓存不可用或清理失败不影响调用方 */
        }
    }

    private T TryWithConn<T>(Func<SqliteConnection, T> action, T fallback)
    {
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            return action(conn);
        }
        catch
        {
            return fallback;
        }
    }

    private static object? Scalar(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static int Exec(SqliteConnection conn, string sql, SqliteTransaction? tx = null, params (string Name, object Value)[] ps)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteNonQuery();
    }
}
