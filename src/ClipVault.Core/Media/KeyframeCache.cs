using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ClipVault.Media;

/// <summary>
/// 关键帧全量列表的 SQLite 缓存：与媒体库共用 data/library.db，独立表 keyframe_cache。
/// 键 = 完整路径；文件大小或修改时间不符即失效重算；只保存全量非空结果；容量上限内按最近使用淘汰。
/// 缓存读写失败不抛异常，调用方按未命中处理。
/// </summary>
public sealed class KeyframeCache
{
    public const int DefaultCapacity = 200;

    public string DbPath { get; }
    public int Capacity { get; }

    public KeyframeCache(string dbPath, int capacity = DefaultCapacity)
    {
        DbPath = Path.GetFullPath(dbPath);
        Capacity = capacity > 0 ? capacity : DefaultCapacity;
    }

    /// <summary>命中且文件身份（大小 + 修改时间）一致时返回缓存列表并刷新最近使用；否则返回 false。</summary>
    public bool TryGet(string filePath, long fileSize, long mtimeUtcTicks, out IReadOnlyList<double> keyframes)
    {
        keyframes = Array.Empty<double>();
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string key = Path.GetFullPath(filePath);
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            long size = 0;
            long mtime = 0;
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
                Delete(key);
                return false;
            }
            var parsed = Deserialize(text);
            if (parsed.Count == 0) return false;
            Touch(key);
            keyframes = parsed;
            return true;
        }
        catch
        {
            // 缓存不可用时按未命中处理
            return false;
        }
    }

    /// <summary>写入全量关键帧列表（空列表不入缓存），并淘汰超出容量的最久未用条目。</summary>
    public void Put(string filePath, long fileSize, long mtimeUtcTicks, IReadOnlyList<double> keyframes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || keyframes.Count == 0) return;
        string key = Path.GetFullPath(filePath);
        string text = Serialize(keyframes);
        try
        {
            using var conn = Open();
            EnsureSchema(conn);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO keyframe_cache(path, file_size, mtime_ticks, keyframes, last_access)
                    VALUES($p, $size, $mtime, $data, (SELECT COALESCE(MAX(last_access), 0) + 1 FROM keyframe_cache))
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
                cmd.ExecuteNonQuery();
            }
            using (var prune = conn.CreateCommand())
            {
                prune.Transaction = tx;
                prune.CommandText = """
                    DELETE FROM keyframe_cache WHERE path NOT IN (
                        SELECT path FROM keyframe_cache ORDER BY last_access DESC LIMIT $cap
                    );
                    """;
                prune.Parameters.AddWithValue("$cap", Capacity);
                prune.ExecuteNonQuery();
            }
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

    private void Touch(string key)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE keyframe_cache
            SET last_access = (SELECT COALESCE(MAX(last_access), 0) + 1 FROM keyframe_cache)
            WHERE path = $p;
            """;
        cmd.Parameters.AddWithValue("$p", key);
        cmd.ExecuteNonQuery();
    }

    private void Delete(string key)
    {
        using var conn = Open();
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
