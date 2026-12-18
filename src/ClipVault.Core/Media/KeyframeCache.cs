using System.Globalization;
using System.Text;
using ClipVault.Config;
using Microsoft.Data.Sqlite;

namespace ClipVault.Media;

/// <summary>
/// 关键帧全量列表的 SQLite 缓存：与媒体库共用 data/library.db，独立表 keyframe_cache。
/// 键 = 完整路径；文件大小或修改时间不符即失效重算；只保存全量非空结果。
/// 淘汰规则：超出容量上限（按最近使用 LRU）或超过保留天数（按最近使用时间滚动过期），任一超限即删除。
/// 容量与保留天数来自应用设置，可通过 <see cref="ApplySettings"/> 热更新。缓存读写失败不抛异常，按未命中处理。
/// </summary>
public sealed class KeyframeCache
{
    public const int DefaultCapacity = 200;
    public const int DefaultTtlDays = 7;
    private const long MillisecondsPerDay = 86_400_000L;

    private readonly Func<DateTimeOffset> _clock;
    private int _capacity;
    private int _ttlDays;

    public string DbPath { get; }
    public int Capacity => _capacity;
    public int TtlDays => _ttlDays;

    public KeyframeCache(
        string dbPath,
        int capacity = DefaultCapacity,
        int ttlDays = DefaultTtlDays,
        Func<DateTimeOffset>? clock = null)
    {
        DbPath = Path.GetFullPath(dbPath);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _capacity = Math.Clamp(capacity, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity);
        _ttlDays = Math.Clamp(ttlDays, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays);
    }

    /// <summary>应用新的容量与保留天数（收敛到合法范围），并立即清理过期与超量条目。</summary>
    public void ApplySettings(int capacity, int ttlDays)
    {
        _capacity = Math.Clamp(capacity, AppConfig.MinKeyframeCacheCapacity, AppConfig.MaxKeyframeCacheCapacity);
        _ttlDays = Math.Clamp(ttlDays, AppConfig.MinKeyframeCacheTtlDays, AppConfig.MaxKeyframeCacheTtlDays);
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            Prune(conn, NowMs());
        }
        catch
        {
            // 缓存不可用不影响设置保存
        }
    }

    /// <summary>清理已超过保留天数的条目（应用启动或设置保存时调用）；读写在每次访问时也会顺带清理。</summary>
    public void PruneExpired()
    {
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            Prune(conn, NowMs());
        }
        catch
        {
            // 忽略清理失败
        }
    }

    /// <summary>当前缓存条目数（设置界面展示用）；不可用返回 0。</summary>
    public int Count()
    {
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM keyframe_cache";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>清空全部关键帧缓存（设置界面的“清理缓存”按钮）。</summary>
    public void Clear()
    {
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            Exec(conn, "DELETE FROM keyframe_cache;");
        }
        catch
        {
            // 忽略清理失败
        }
    }

    /// <summary>命中且未过期、文件身份（大小 + 修改时间）一致时返回缓存列表并刷新最近使用；否则返回 false。</summary>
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
            long size;
            long mtime;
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
            // 缓存不可用时按未命中处理
            return false;
        }
    }

    /// <summary>写入全量关键帧列表（空列表不入缓存），并淘汰过期与超出容量的最久未用条目。</summary>
    public void Put(string filePath, long fileSize, long mtimeUtcTicks, IReadOnlyList<double> keyframes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || keyframes.Count == 0) return;
        string key = Path.GetFullPath(filePath);
        string text = Serialize(keyframes);
        long now = NowMs();
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            using var tx = conn.BeginTransaction();
            long maxAccess;
            using (var maxCmd = conn.CreateCommand())
            {
                maxCmd.Transaction = tx;
                maxCmd.CommandText = "SELECT COALESCE(MAX(last_access), 0) FROM keyframe_cache";
                maxAccess = Convert.ToInt64(maxCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            long access = Math.Max(now, maxAccess + 1);
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO keyframe_cache(path, file_size, mtime_ticks, keyframes, last_access)
                    VALUES($p, $size, $mtime, $data, $access)
                    ON CONFLICT(path) DO UPDATE SET
                        file_size=excluded.file_size,
                        mtime_ticks=excluded.mtime_ticks,
                        keyframes=excluded.keyframes,
                        last_access=excluded.last_access;
                    """;
                cmd.Parameters.AddWithValue("$p", key);
                cmd.Parameters.AddWithValue("$size", fileSize);
                cmd.Parameters.AddWithValue("$mtime", mtimeUtcTicks);
                cmd.Parameters.AddWithValue("$data", text);
                cmd.Parameters.AddWithValue("$access", access);
                cmd.ExecuteNonQuery();
            }
            PruneInTransaction(conn, tx, now);
            tx.Commit();
        }
        catch
        {
            // 缓存写入失败不影响关键帧使用
        }
    }

    public static string Serialize(IReadOnlyList<double> keyframes)
    {
        var sb = new StringBuilder(keyframes.Count * 10);
        for (int i = 0; i < keyframes.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(keyframes[i].ToString("R", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    public static IReadOnlyList<double> Deserialize(string text)
    {
        var result = new List<double>();
        if (string.IsNullOrEmpty(text)) return result;
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
                && t >= 0 && !double.IsNaN(t) && !double.IsInfinity(t))
            {
                result.Add(t);
            }
        }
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

    private void PruneInTransaction(SqliteConnection conn, SqliteTransaction tx, long nowMs)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM keyframe_cache
            WHERE last_access < $cutoff
               OR path NOT IN (
                   SELECT path FROM keyframe_cache ORDER BY last_access DESC LIMIT $cap
               );
            """;
        cmd.Parameters.AddWithValue("$cutoff", ExpireCutoffMs(nowMs));
        cmd.Parameters.AddWithValue("$cap", _capacity);
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        string? dir = Path.GetDirectoryName(DbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        Exec(conn, "PRAGMA busy_timeout=5000;");
        return conn;
    }

    private static void EnsureSchema(SqliteConnection conn)
    {
        Exec(conn, """
            CREATE TABLE IF NOT EXISTS keyframe_cache (
                path TEXT PRIMARY KEY,
                file_size INTEGER NOT NULL,
                mtime_ticks INTEGER NOT NULL,
                keyframes TEXT NOT NULL,
                last_access INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_keyframe_cache_access ON keyframe_cache(last_access);
            """);
    }

    private static void Touch(SqliteConnection conn, string key, long nowMs)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE keyframe_cache
            SET last_access = MAX($now, (SELECT COALESCE(MAX(last_access), 0) + 1 FROM keyframe_cache))
            WHERE path = $p;
            """;
        cmd.Parameters.AddWithValue("$now", nowMs);
        cmd.Parameters.AddWithValue("$p", key);
        cmd.ExecuteNonQuery();
    }

    private static void Delete(SqliteConnection conn, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM keyframe_cache WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", key);
        cmd.ExecuteNonQuery();
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
