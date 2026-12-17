using System.Globalization;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Library;

/// <summary>
/// 媒体库 SQLite 存储：建表、入库（自动回填技术参数）、元数据增删改查、FTS5 同步。
/// 单文件 data/library.db，WAL 模式，外键级联。
/// </summary>
public sealed class LibraryStore
{
    public const int SchemaVersion = 1;
    public const string StatusOnline = "online";
    public const string StatusMissing = "missing";
    public const string RoleActor = "actor";
    public const string RoleDirector = "director";

    public string DbPath { get; }

    public LibraryStore(string dbPath)
    {
        DbPath = Path.GetFullPath(dbPath);
    }

    private SqliteConnection Open()
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        Exec(conn, "PRAGMA busy_timeout=5000;");
        return conn;
    }

    public void Initialize()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        using var conn = Open();
        Exec(conn, "PRAGMA journal_mode=WAL;");
        using var tx = conn.BeginTransaction();
        Exec(conn, """
            CREATE TABLE IF NOT EXISTS entries (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                code TEXT NOT NULL DEFAULT '',
                title TEXT NOT NULL DEFAULT '',
                duration REAL NOT NULL DEFAULT 0,
                width INTEGER NOT NULL DEFAULT 0,
                height INTEGER NOT NULL DEFAULT 0,
                fps REAL NOT NULL DEFAULT 0,
                video_codec TEXT NOT NULL DEFAULT '',
                video_profile TEXT NOT NULL DEFAULT '',
                pixel_format TEXT NOT NULL DEFAULT '',
                audio_codec TEXT NOT NULL DEFAULT '',
                audio_sample_rate INTEGER NOT NULL DEFAULT 0,
                audio_channels INTEGER NOT NULL DEFAULT 0,
                bitrate INTEGER NOT NULL DEFAULT 0,
                file_size INTEGER NOT NULL DEFAULT 0,
                container TEXT NOT NULL DEFAULT '',
                file_path TEXT NOT NULL,
                fingerprint TEXT NOT NULL DEFAULT '',
                file_status TEXT NOT NULL DEFAULT 'online',
                file_mtime_utc TEXT NOT NULL DEFAULT '',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_entries_code ON entries(code);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_code ON entries(code) WHERE code <> '';
            CREATE INDEX IF NOT EXISTS idx_entries_fingerprint ON entries(fingerprint);
            CREATE INDEX IF NOT EXISTS idx_entries_duration ON entries(duration);
            CREATE INDEX IF NOT EXISTS idx_entries_size ON entries(width, height);
            CREATE INDEX IF NOT EXISTS idx_entries_file_status ON entries(file_status);

            CREATE TABLE IF NOT EXISTS people (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                role TEXT NOT NULL CHECK(role IN ('actor','director')),
                UNIQUE(name, role)
            );
            CREATE INDEX IF NOT EXISTS idx_people_name ON people(name);

            CREATE TABLE IF NOT EXISTS categories (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            );
            CREATE INDEX IF NOT EXISTS idx_categories_name ON categories(name);

            CREATE TABLE IF NOT EXISTS entry_people (
                entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
                person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(entry_id, person_id)
            );
            CREATE INDEX IF NOT EXISTS idx_entry_people_person ON entry_people(person_id);

            CREATE TABLE IF NOT EXISTS entry_categories (
                entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
                category_id INTEGER NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(entry_id, category_id)
            );
            CREATE INDEX IF NOT EXISTS idx_entry_categories_category ON entry_categories(category_id);

            CREATE VIRTUAL TABLE IF NOT EXISTS entries_fts USING fts5(
                code, title, people, categories, tokenize='unicode61'
            );
            """);
        Exec(conn, $"PRAGMA user_version={SchemaVersion};");
        tx.Commit();
    }

    // ---------------------------------------------------------------- 入库

    public IngestResult Ingest(string path, MediaInfo? info, string fingerprint)
    {
        path = Path.GetFullPath(path);
        var mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).ToString("o") : "";
        var now = NowIso();

        using var conn = Open();
        using var tx = conn.BeginTransaction();

        long? existingId = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT id FROM entries
                WHERE file_path = $path OR ($fp <> '' AND fingerprint = $fp)
                ORDER BY (file_path = $path) DESC, id ASC
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$path", path);
            cmd.Parameters.AddWithValue("$fp", fingerprint ?? "");
            var r = cmd.ExecuteScalar();
            if (r is long l) existingId = l;
        }

        long id;
        bool created;
        if (existingId is long eid)
        {
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE entries SET
                    duration=$duration, width=$width, height=$height, fps=$fps,
                    video_codec=$vc, video_profile=$vp, pixel_format=$pf,
                    audio_codec=$ac, audio_sample_rate=$asr, audio_channels=$ach,
                    bitrate=$br, file_size=$fs, container=$container,
                    file_path=$path, fingerprint=$fp, file_status='online',
                    file_mtime_utc=$mtime, updated_at=$now
                WHERE id=$id
                """;
            BindTechnical(upd, info, path, fingerprint, mtime, now);
            upd.Parameters.AddWithValue("$id", eid);
            upd.ExecuteNonQuery();
            id = eid;
            created = false;
        }
        else
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO entries (
                    duration, width, height, fps, video_codec, video_profile, pixel_format,
                    audio_codec, audio_sample_rate, audio_channels, bitrate, file_size, container,
                    file_path, fingerprint, file_status, file_mtime_utc, created_at, updated_at
                ) VALUES (
                    $duration, $width, $height, $fps, $vc, $vp, $pf,
                    $ac, $asr, $ach, $br, $fs, $container,
                    $path, $fp, 'online', $mtime, $now, $now
                );
                SELECT last_insert_rowid();
                """;
            BindTechnical(ins, info, path, fingerprint, mtime, now);
            id = (long)ins.ExecuteScalar()!;
            created = true;
            SyncFts(conn, tx, id);
        }

        tx.Commit();
        return new IngestResult { EntryId = id, Created = created, Entry = GetById(id)! };
    }

    private static void BindTechnical(SqliteCommand cmd, MediaInfo? info, string path, string? fp, string mtime, string now)
    {
        var v = info?.Video;
        var a = info?.Audio;
        cmd.Parameters.AddWithValue("$duration", info?.Duration ?? 0);
        cmd.Parameters.AddWithValue("$width", v?.Width ?? 0);
        cmd.Parameters.AddWithValue("$height", v?.Height ?? 0);
        cmd.Parameters.AddWithValue("$fps", v?.Fps ?? 0);
        cmd.Parameters.AddWithValue("$vc", v?.Codec ?? "");
        cmd.Parameters.AddWithValue("$vp", v?.Profile ?? "");
        cmd.Parameters.AddWithValue("$pf", v?.PixelFormat ?? "");
        cmd.Parameters.AddWithValue("$ac", a?.Codec ?? "");
        cmd.Parameters.AddWithValue("$asr", a?.SampleRate ?? 0);
        cmd.Parameters.AddWithValue("$ach", a?.Channels ?? 0);
        cmd.Parameters.AddWithValue("$br", info?.BitRate ?? 0);
        cmd.Parameters.AddWithValue("$fs", info?.Size ?? 0);
        cmd.Parameters.AddWithValue("$container", info?.ContainerText ?? "");
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$fp", fp ?? "");
        cmd.Parameters.AddWithValue("$mtime", mtime);
        cmd.Parameters.AddWithValue("$now", now);
    }

    // ---------------------------------------------------------------- 查询

    public List<LibraryEntry> GetAll()
    {
        using var conn = Open();
        var list = ReadEntries(conn, "SELECT * FROM entries ORDER BY updated_at DESC, id DESC");
        LoadRelations(conn, list);
        return list;
    }

    public LibraryEntry? GetById(long id)
    {
        using var conn = Open();
        var list = ReadEntries(conn, "SELECT * FROM entries WHERE id=$id", ("$id", id));
        if (list.Count == 0) return null;
        LoadRelations(conn, list);
        return list[0];
    }

    /// <summary>按原片路径或内容指纹查找已有条目。</summary>
    public LibraryEntry? FindByPathOrFingerprint(string path, string fingerprint)
    {
        path = Path.GetFullPath(path);
        using var conn = Open();
        var list = ReadEntries(conn,
            """
            SELECT * FROM entries
            WHERE file_path=$path OR ($fp <> '' AND fingerprint=$fp)
            ORDER BY (file_path=$path) DESC, id ASC LIMIT 1
            """,
            ("$path", path), ("$fp", fingerprint ?? ""));
        if (list.Count == 0) return null;
        LoadRelations(conn, list);
        return list[0];
    }

    public long CountEntries()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM entries";
        return (long)cmd.ExecuteScalar()!;
    }

    // ---------------------------------------------------------------- 更新

    /// <summary>录入/修改元数据：编号、标题、演员、导演、类别。</summary>
    public void UpdateMetadata(long id, string? code, string? title,
        IEnumerable<string>? actors, IEnumerable<string>? directors, IEnumerable<string>? categories)
    {
        code = (code ?? "").Trim();
        title = (title ?? "").Trim();
        var actorList = NormalizeNames(actors);
        var directorList = NormalizeNames(directors);
        var categoryList = NormalizeNames(categories);
        var now = NowIso();

        using var conn = Open();
        using var tx = conn.BeginTransaction();

        using (var exists = conn.CreateCommand())
        {
            exists.Transaction = tx;
            exists.CommandText = "SELECT COUNT(*) FROM entries WHERE id=$id";
            exists.Parameters.AddWithValue("$id", id);
            if ((long)exists.ExecuteScalar()! == 0)
                throw new InvalidOperationException("条目不存在或已被删除");
        }

        if (code.Length > 0)
        {
            using var dup = conn.CreateCommand();
            dup.Transaction = tx;
            dup.CommandText = "SELECT id FROM entries WHERE code=$code AND id<>$id LIMIT 1";
            dup.Parameters.AddWithValue("$code", code);
            dup.Parameters.AddWithValue("$id", id);
            var dupId = dup.ExecuteScalar();
            if (dupId != null)
                throw new InvalidOperationException($"编号已存在：{code}");
        }

        try
        {
            using (var upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE entries SET code=$code, title=$title, updated_at=$now WHERE id=$id";
                upd.Parameters.AddWithValue("$code", code);
                upd.Parameters.AddWithValue("$title", title);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$id", id);
                upd.ExecuteNonQuery();
            }

            ReplaceLinks(conn, tx, id, RoleActor, actorList);
            ReplaceLinks(conn, tx, id, RoleDirector, directorList);
            ReplaceCategories(conn, tx, id, categoryList);
            CleanupOrphans(conn, tx);
            SyncFts(conn, tx, id);
            tx.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            try { tx.Rollback(); } catch { /* ignore */ }
            throw new InvalidOperationException(code.Length > 0 ? $"编号已存在：{code}" : "保存失败：数据约束冲突", ex);
        }
    }

    /// <summary>重新探测原片并回填技术参数。</summary>
    public void UpdateTechnical(long id, string path, MediaInfo? info, string fingerprint)
    {
        path = Path.GetFullPath(path);
        var mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).ToString("o") : "";
        var status = File.Exists(path) ? StatusOnline : StatusMissing;
        var now = NowIso();

        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = """
            UPDATE entries SET
                duration=$duration, width=$width, height=$height, fps=$fps,
                video_codec=$vc, video_profile=$vp, pixel_format=$pf,
                audio_codec=$ac, audio_sample_rate=$asr, audio_channels=$ach,
                bitrate=$br, file_size=$fs, container=$container,
                file_path=$path, fingerprint=$fp, file_status=$status,
                file_mtime_utc=$mtime, updated_at=$now
            WHERE id=$id
            """;
        BindTechnical(upd, info, path, fingerprint, mtime, now);
        upd.Parameters.Add(new SqliteParameter("$status", status));
        upd.Parameters.AddWithValue("$id", id);
        upd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>检查所有原片的文件状态，更新在线/丢失标记，返回状态发生变化的条目数。</summary>
    public int RefreshFileStatuses()
    {
        using var conn = Open();
        var rows = new List<(long Id, string Path, string Status)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, file_path, file_status FROM entries";
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
        }

        int changed = 0;
        using var tx = conn.BeginTransaction();
        foreach (var row in rows)
        {
            bool exists;
            try { exists = File.Exists(row.Path); }
            catch { exists = false; }
            var status = exists ? StatusOnline : StatusMissing;
            if (string.Equals(status, row.Status, StringComparison.OrdinalIgnoreCase)) continue;
            using var upd = conn.CreateCommand();
            upd.Transaction = tx;
            upd.CommandText = "UPDATE entries SET file_status=$s WHERE id=$id";
            upd.Parameters.AddWithValue("$s", status);
            upd.Parameters.AddWithValue("$id", row.Id);
            upd.ExecuteNonQuery();
            changed++;
        }
        tx.Commit();
        return changed;
    }

    // ---------------------------------------------------------------- 删除

    public bool Delete(long id)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var delFts = conn.CreateCommand())
        {
            delFts.Transaction = tx;
            delFts.CommandText = "DELETE FROM entries_fts WHERE rowid=$id";
            delFts.Parameters.AddWithValue("$id", id);
            delFts.ExecuteNonQuery();
        }
        int affected;
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM entries WHERE id=$id";
            del.Parameters.AddWithValue("$id", id);
            affected = del.ExecuteNonQuery();
        }
        CleanupOrphans(conn, tx);
        tx.Commit();
        return affected > 0;
    }

    // ---------------------------------------------------------------- 关联与 FTS

    private static void ReplaceLinks(SqliteConnection conn, SqliteTransaction tx, long entryId, string role, List<string> names)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = """
                DELETE FROM entry_people
                WHERE entry_id=$id AND person_id IN (SELECT id FROM people WHERE role=$role)
                """;
            del.Parameters.AddWithValue("$id", entryId);
            del.Parameters.AddWithValue("$role", role);
            del.ExecuteNonQuery();
        }

        for (int i = 0; i < names.Count; i++)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO people(name, role) VALUES($name, $role);
                INSERT OR REPLACE INTO entry_people(entry_id, person_id, position)
                SELECT $id, id, $pos FROM people WHERE name=$name AND role=$role;
                """;
            ins.Parameters.AddWithValue("$name", names[i]);
            ins.Parameters.AddWithValue("$role", role);
            ins.Parameters.AddWithValue("$id", entryId);
            ins.Parameters.AddWithValue("$pos", i);
            ins.ExecuteNonQuery();
        }
    }

    private static void ReplaceCategories(SqliteConnection conn, SqliteTransaction tx, long entryId, List<string> names)
    {
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM entry_categories WHERE entry_id=$id";
            del.Parameters.AddWithValue("$id", entryId);
            del.ExecuteNonQuery();
        }

        for (int i = 0; i < names.Count; i++)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT OR IGNORE INTO categories(name) VALUES($name);
                INSERT OR REPLACE INTO entry_categories(entry_id, category_id, position)
                SELECT $id, id, $pos FROM categories WHERE name=$name;
                """;
            ins.Parameters.AddWithValue("$name", names[i]);
            ins.Parameters.AddWithValue("$id", entryId);
            ins.Parameters.AddWithValue("$pos", i);
            ins.ExecuteNonQuery();
        }
    }

    private static void CleanupOrphans(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM people WHERE id NOT IN (SELECT person_id FROM entry_people);
            DELETE FROM categories WHERE id NOT IN (SELECT category_id FROM entry_categories);
            """;
        cmd.ExecuteNonQuery();
    }

    private static void SyncFts(SqliteConnection conn, SqliteTransaction tx, long entryId)
    {
        string code = "", title = "", peopleText = "", catsText = "";
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT code, title FROM entries WHERE id=$id";
            q.Parameters.AddWithValue("$id", entryId);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                code = r.GetString(0);
                title = r.GetString(1);
            }
        }
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = """
                SELECT p.role, p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id
                WHERE ep.entry_id=$id ORDER BY ep.position
                """;
            q.Parameters.AddWithValue("$id", entryId);
            var names = new List<string>();
            using var r = q.ExecuteReader();
            while (r.Read()) names.Add(r.GetString(1));
            peopleText = string.Join(" ", names);
        }
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = """
                SELECT c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id
                WHERE ec.entry_id=$id ORDER BY ec.position
                """;
            q.Parameters.AddWithValue("$id", entryId);
            var names = new List<string>();
            using var r = q.ExecuteReader();
            while (r.Read()) names.Add(r.GetString(0));
            catsText = string.Join(" ", names);
        }

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM entries_fts WHERE rowid=$id";
            del.Parameters.AddWithValue("$id", entryId);
            del.ExecuteNonQuery();
        }
        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO entries_fts(rowid, code, title, people, categories) VALUES($id, $code, $title, $people, $cats)";
            ins.Parameters.AddWithValue("$id", entryId);
            ins.Parameters.AddWithValue("$code", code);
            ins.Parameters.AddWithValue("$title", title);
            ins.Parameters.AddWithValue("$people", peopleText);
            ins.Parameters.AddWithValue("$cats", catsText);
            ins.ExecuteNonQuery();
        }
    }

    // ---------------------------------------------------------------- 行映射

    private static List<LibraryEntry> ReadEntries(SqliteConnection conn, string sql, params (string Name, object Value)[] args)
    {
        var list = new List<LibraryEntry>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new LibraryEntry
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                Code = r.GetString(r.GetOrdinal("code")),
                Title = r.GetString(r.GetOrdinal("title")),
                DurationSeconds = r.GetDouble(r.GetOrdinal("duration")),
                Width = r.GetInt32(r.GetOrdinal("width")),
                Height = r.GetInt32(r.GetOrdinal("height")),
                Fps = r.GetDouble(r.GetOrdinal("fps")),
                VideoCodec = r.GetString(r.GetOrdinal("video_codec")),
                VideoProfile = r.GetString(r.GetOrdinal("video_profile")),
                PixelFormat = r.GetString(r.GetOrdinal("pixel_format")),
                AudioCodec = r.GetString(r.GetOrdinal("audio_codec")),
                AudioSampleRate = r.GetInt32(r.GetOrdinal("audio_sample_rate")),
                AudioChannels = r.GetInt32(r.GetOrdinal("audio_channels")),
                BitRate = r.GetInt64(r.GetOrdinal("bitrate")),
                FileSize = r.GetInt64(r.GetOrdinal("file_size")),
                Container = r.GetString(r.GetOrdinal("container")),
                FilePath = r.GetString(r.GetOrdinal("file_path")),
                Fingerprint = r.GetString(r.GetOrdinal("fingerprint")),
                FileStatus = r.GetString(r.GetOrdinal("file_status")),
                FileModifiedUtc = r.GetString(r.GetOrdinal("file_mtime_utc")),
                CreatedAt = r.GetString(r.GetOrdinal("created_at")),
                UpdatedAt = r.GetString(r.GetOrdinal("updated_at")),
            });
        }
        return list;
    }

    private static void LoadRelations(SqliteConnection conn, List<LibraryEntry> entries)
    {
        if (entries.Count == 0) return;
        var map = entries.ToDictionary(e => e.Id);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ep.entry_id, p.role, p.name
                FROM entry_people ep JOIN people p ON p.id = ep.person_id
                ORDER BY ep.entry_id, ep.position
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (!map.TryGetValue(r.GetInt64(0), out var e)) continue;
                var role = r.GetString(1);
                var name = r.GetString(2);
                if (role == RoleActor) e.Actors.Add(name);
                else if (role == RoleDirector) e.Directors.Add(name);
            }
        }
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ec.entry_id, c.name
                FROM entry_categories ec JOIN categories c ON c.id = ec.category_id
                ORDER BY ec.entry_id, ec.position
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (map.TryGetValue(r.GetInt64(0), out var e))
                    e.Categories.Add(r.GetString(1));
            }
        }
    }

    // ---------------------------------------------------------------- 工具

    public static List<string> NormalizeNames(IEnumerable<string>? names)
    {
        var result = new List<string>();
        if (names == null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            var name = (raw ?? "").Trim();
            if (name.Length == 0) continue;
            if (seen.Add(name)) result.Add(name);
        }
        return result;
    }

    /// <summary>把界面输入的逗号/顿号/分号/换行分隔文本拆成名称列表。</summary>
    public static List<string> ParseNameList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        var parts = text.Split(new[] { ',', '，', '、', ';', '；', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        return NormalizeNames(parts);
    }

    private static string NowIso() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
