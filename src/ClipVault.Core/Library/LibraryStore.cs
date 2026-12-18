using System.Globalization;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Library;

/// <summary>
/// 媒体库 SQLite 存储：建表、入库（自动回填技术参数）、元数据增删改查、FTS5 同步。
/// 单文件 data/library.db，WAL 模式，外键级联。
/// </summary>
public sealed partial class LibraryStore
{
    public const int SchemaVersion = 2;
    public const string StatusOnline = "online";
    public const string StatusMissing = "missing";
    /// <summary>尚无原片的占位条目；不会被文件状态刷新误标为丢失。</summary>
    public const string StatusPending = "pending";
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
                original_file_name TEXT NOT NULL DEFAULT '',
                placeholder_no INTEGER NOT NULL DEFAULT 0,
                title_is_placeholder INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_entries_code ON entries(code);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_code ON entries(code) WHERE code <> '';
            CREATE INDEX IF NOT EXISTS idx_entries_fingerprint ON entries(fingerprint);
            CREATE INDEX IF NOT EXISTS idx_entries_file_path ON entries(file_path);
            CREATE INDEX IF NOT EXISTS idx_entries_duration ON entries(duration);
            CREATE INDEX IF NOT EXISTS idx_entries_size ON entries(width, height);
            CREATE INDEX IF NOT EXISTS idx_entries_file_status ON entries(file_status);

            CREATE TABLE IF NOT EXISTS entry_numbering (
                name TEXT PRIMARY KEY,
                next_value INTEGER NOT NULL
            );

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
        // 旧库升级：只补列与编号表，不改动已有条目的元数据/指纹。
        EnsureColumn(conn, "entries", "original_file_name", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, "entries", "placeholder_no", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(conn, "entries", "title_is_placeholder", "INTEGER NOT NULL DEFAULT 0");
        Exec(conn, "INSERT OR IGNORE INTO entry_numbering(name, next_value) VALUES('placeholder', 1);");
        Exec(conn, $"UPDATE entries SET file_status='{StatusPending}' WHERE file_path='' AND file_status<>'{StatusPending}';");
        Exec(conn, $"PRAGMA user_version={SchemaVersion};");
        tx.Commit();
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table})";
        using var reader = check.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
        }
        Exec(conn, $"ALTER TABLE {table} ADD COLUMN {column} {definition}");
    }

    /// <summary>占位编号只在事务内递增，删除条目或清空重建都不回收。</summary>
    private static long NextPlaceholderNo(SqliteConnection conn, SqliteTransaction tx)
    {
        using var read = conn.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT next_value FROM entry_numbering WHERE name='placeholder'";
        long next = Convert.ToInt64(read.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var bump = conn.CreateCommand();
        bump.Transaction = tx;
        bump.CommandText = "UPDATE entry_numbering SET next_value=next_value+1 WHERE name='placeholder'";
        bump.ExecuteNonQuery();
        return next;
    }

    private static void ReservePlaceholderNo(SqliteConnection conn, SqliteTransaction tx, long used)
    {
        if (used <= 0) return;
        using var read = conn.CreateCommand();
        read.Transaction = tx;
        read.CommandText = "SELECT next_value FROM entry_numbering WHERE name='placeholder'";
        long next = Convert.ToInt64(read.ExecuteScalar(), CultureInfo.InvariantCulture);
        if (next > used) return;
        using var bump = conn.CreateCommand();
        bump.Transaction = tx;
        bump.CommandText = "UPDATE entry_numbering SET next_value=$value WHERE name='placeholder'";
        bump.Parameters.AddWithValue("$value", used + 1);
        bump.ExecuteNonQuery();
    }

    /// <summary>
    /// 手工建条目：无原片也能入库元数据；标题留空时写入全库唯一占位标题，状态为待关联。
    /// </summary>
    internal LibraryEntry CreateManual(string? code, string? title,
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
        if (code.Length > 0)
        {
            using var dup = conn.CreateCommand();
            dup.Transaction = tx;
            dup.CommandText = "SELECT id FROM entries WHERE code=$code LIMIT 1";
            dup.Parameters.AddWithValue("$code", code);
            if (dup.ExecuteScalar() != null)
                throw new InvalidOperationException($"编号已存在：{code}");
        }

        long placeholderNo = 0;
        if (title.Length == 0)
        {
            placeholderNo = NextPlaceholderNo(conn, tx);
            title = PlaceholderTitle.Format(placeholderNo);
        }

        long id;
        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO entries (
                    code, title, file_path, file_status, placeholder_no, title_is_placeholder,
                    created_at, updated_at
                ) VALUES (
                    $code, $title, '', $status, $placeholderNo, $isPlaceholder, $now, $now
                );
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$code", code);
            ins.Parameters.AddWithValue("$title", title);
            ins.Parameters.AddWithValue("$status", StatusPending);
            ins.Parameters.AddWithValue("$placeholderNo", placeholderNo);
            ins.Parameters.AddWithValue("$isPlaceholder", placeholderNo > 0 ? 1 : 0);
            ins.Parameters.AddWithValue("$now", now);
            id = (long)ins.ExecuteScalar()!;
        }

        ReplaceLinks(conn, tx, id, RoleActor, actorList);
        ReplaceLinks(conn, tx, id, RoleDirector, directorList);
        ReplaceCategories(conn, tx, id, categoryList);
        SyncFts(conn, tx, id);
        CleanupOrphans(conn, tx);
        tx.Commit();
        return GetById(id) ?? new LibraryEntry { Id = id, Title = title, FileStatus = StatusPending };
    }

    // ---------------------------------------------------------------- 入库

    /// <summary>入库核心（单条与批量共用）：单事务逐条按路径或内容指纹复用已有条目，否则新建并同步 FTS。</summary>
    internal List<IngestResult> IngestPrepared(IReadOnlyList<IngestBatchItem> items)
    {
        var results = new List<IngestResult>(items?.Count ?? 0);
        if (items == null || items.Count == 0) return results;

        var pairs = new List<(long Id, bool Created)>(items.Count);
        using var conn = Open();
        using (var tx = conn.BeginTransaction())
        {
            foreach (var item in items)
            {
                var (id, created) = UpsertEntry(conn, tx, item);
                pairs.Add((id, created));
            }
            tx.Commit();
        }

        // 一次性读回条目与关联，避免逐条查询
        var byId = new Dictionary<long, LibraryEntry>();
        using (var read = conn.CreateCommand())
        {
            var distinctIds = pairs.Select(p => p.Id).Distinct().ToList();
            foreach (var chunk in distinctIds.Chunk(400))
            {
                read.Parameters.Clear();
                var names = new List<string>();
                for (int i = 0; i < chunk.Length; i++)
                {
                    string n = $"$id{i}";
                    names.Add(n);
                    read.Parameters.AddWithValue(n, chunk[i]);
                }
                read.CommandText = $"SELECT * FROM entries WHERE id IN ({string.Join(",", names)})";
                foreach (var e in ReadEntriesFromCommand(read)) byId[e.Id] = e;
            }
        }
        LoadRelations(conn, byId.Values.ToList());

        foreach (var (id, created) in pairs)
        {
            byId.TryGetValue(id, out var entry);
            results.Add(new IngestResult
            {
                EntryId = id,
                Created = created,
                Entry = entry ?? new LibraryEntry { Id = id },
            });
        }
        return results;
    }

    /// <summary>单条入库（内部核心的便捷入口；生产调用方经 LibraryIntake 入库）。</summary>
    internal IngestResult Ingest(string path, MediaInfo? info, string fingerprint)
    {
        var results = IngestPrepared(new[]
        {
            new IngestBatchItem { Path = path, Info = info, Fingerprint = fingerprint ?? "" },
        });
        return results[0];
    }

    /// <summary>批量入库（单事务）；与单条入库共用 IngestPrepared 实现。</summary>
    internal List<IngestResult> IngestBatch(IReadOnlyList<IngestBatchItem> items) => IngestPrepared(items);

    private static (long Id, bool Created) UpsertEntry(SqliteConnection conn, SqliteTransaction tx, IngestBatchItem item)
    {
        string path = Path.GetFullPath(item.Path);
        string fingerprint = item.Fingerprint ?? "";
        var info = item.Info;
        string mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).ToString("o") : "";
        string now = NowIso();

        // 分两次走索引查询（路径优先、再指纹），替代 OR 全表扫描：
        // 重复入库 10k 条时旧写法随库规模平方级退化；两处查询都用 idx_entries_file_path / idx_entries_fingerprint。
        long? existingId = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id FROM entries WHERE file_path = $path ORDER BY id ASC LIMIT 1";
            cmd.Parameters.AddWithValue("$path", path);
            if (cmd.ExecuteScalar() is long byPath) existingId = byPath;
        }
        if (existingId is null && fingerprint.Length > 0)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id FROM entries WHERE fingerprint = $fp ORDER BY id ASC LIMIT 1";
            cmd.Parameters.AddWithValue("$fp", fingerprint);
            if (cmd.ExecuteScalar() is long byFp) existingId = byFp;
        }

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
                    file_mtime_utc=$mtime, original_file_name=$orig, updated_at=$now
                WHERE id=$id
                """;
            BindTechnical(upd, info, path, fingerprint, mtime, now);
            upd.Parameters.AddWithValue("$id", eid);
            upd.ExecuteNonQuery();
            return (eid, false);
        }

        // 文件名乱码/无意义时不猜标题：写占位标题，原文件名仍单独保留。
        string title = "";
        long placeholderNo = 0;
        if (TitleQuality.LooksGarbled(path))
        {
            placeholderNo = NextPlaceholderNo(conn, tx);
            title = PlaceholderTitle.Format(placeholderNo);
        }

        using (var ins = conn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO entries (
                    title, duration, width, height, fps, video_codec, video_profile, pixel_format,
                    audio_codec, audio_sample_rate, audio_channels, bitrate, file_size, container,
                    file_path, fingerprint, file_status, file_mtime_utc,
                    original_file_name, placeholder_no, title_is_placeholder, created_at, updated_at
                ) VALUES (
                    $title, $duration, $width, $height, $fps, $vc, $vp, $pf,
                    $ac, $asr, $ach, $br, $fs, $container,
                    $path, $fp, 'online', $mtime,
                    $orig, $placeholderNo, $isPlaceholder, $now, $now
                );
                SELECT last_insert_rowid();
                """;
            BindTechnical(ins, info, path, fingerprint, mtime, now);
            ins.Parameters.AddWithValue("$title", title);
            ins.Parameters.AddWithValue("$placeholderNo", placeholderNo);
            ins.Parameters.AddWithValue("$isPlaceholder", placeholderNo > 0 ? 1 : 0);
            long id = (long)ins.ExecuteScalar()!;
            SyncFts(conn, tx, id);
            return (id, true);
        }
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
        cmd.Parameters.AddWithValue("$orig", Path.GetFileName(path));
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$fp", fp ?? "");
        cmd.Parameters.AddWithValue("$mtime", mtime);
        cmd.Parameters.AddWithValue("$now", now);
    }

    // ---------------------------------------------------------------- 查询

    internal List<LibraryEntry> GetAll()
    {
        using var conn = Open();
        var list = ReadEntries(conn, "SELECT * FROM entries ORDER BY updated_at DESC, id DESC");
        LoadRelations(conn, list);
        return list;
    }

    internal LibraryEntry? GetById(long id)
    {
        using var conn = Open();
        var list = ReadEntries(conn, "SELECT * FROM entries WHERE id=$id", ("$id", id));
        if (list.Count == 0) return null;
        LoadRelations(conn, list);
        return list[0];
    }

    internal long CountEntries()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM entries";
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>媒体库统计：总条目数与丢失条目数。</summary>
    public LibraryStats GetStats() => new() { TotalEntries = CountEntries(), MissingCount = CountMissing() };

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
                upd.CommandText = """
                    UPDATE entries SET
                        code=$code, title=$title,
                        title_is_placeholder=CASE
                            WHEN placeholder_no > 0 AND $title = '未知视频' || printf('%03d', placeholder_no) THEN 1
                            ELSE 0 END,
                        updated_at=$now
                    WHERE id=$id
                    """;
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
    internal void UpdateTechnical(long id, string path, MediaInfo? info, string fingerprint)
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
                file_mtime_utc=$mtime, original_file_name=$orig, updated_at=$now
            WHERE id=$id
            """;
        BindTechnical(upd, info, path, fingerprint, mtime, now);
        upd.Parameters.Add(new SqliteParameter("$status", status));
        upd.Parameters.AddWithValue("$id", id);
        upd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>把本地文件关联到已有条目（占位条目拿到原片后走这里回填技术参数）。</summary>
    internal void LinkFile(long id, string path, MediaInfo? info, string fingerprint)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("原片不存在", path);
        fingerprint ??= "";

        using var conn = Open();
        using (var check = conn.CreateCommand())
        {
            check.CommandText = """
                SELECT id FROM entries
                WHERE id<>$id AND (file_path=$path OR ($fp<>'' AND fingerprint=$fp))
                LIMIT 1
                """;
            check.Parameters.AddWithValue("$id", id);
            check.Parameters.AddWithValue("$path", path);
            check.Parameters.AddWithValue("$fp", fingerprint);
            if (check.ExecuteScalar() is long other)
                throw new InvalidOperationException($"该原片已关联到其他条目（id={other}），未重复关联");
        }
        using (var exists = conn.CreateCommand())
        {
            exists.CommandText = "SELECT COUNT(*) FROM entries WHERE id=$id";
            exists.Parameters.AddWithValue("$id", id);
            if ((long)exists.ExecuteScalar()! == 0)
                throw new InvalidOperationException("条目不存在或已被删除");
        }
        UpdateTechnical(id, path, info, fingerprint);
    }

    /// <summary>检查所有原片的文件状态，更新在线/丢失标记，返回状态发生变化的条目数。</summary>
    public int RefreshFileStatuses()
    {
        using var conn = Open();
        var rows = new List<(long Id, string Path, string Status)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT id, file_path, file_status FROM entries WHERE file_status<>'{StatusPending}'";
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

    // ---------------------------------------------------------------- 搜索与筛选

    public SearchResult Search(EntryQuery query, int limit = 200, int offset = 0)
    {
        if (limit <= 0) limit = 200;
        if (limit > 10000) limit = 10000;
        if (offset < 0) offset = 0;

        var where = new List<string>();
        var ps = new List<(string Name, object Value)>();
        int pidx = 0;

        string? keyword = (query.Keyword ?? "").Trim();
        if (keyword.Length > 0)
        {
            var terms = keyword.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var term in terms)
            {
                string likeName = $"$kw{pidx}_like";
                string likeVal = "%" + EscapeLike(term) + "%";
                ps.Add((likeName, likeVal));
                var ors = new List<string>
                {
                    $"e.code LIKE {likeName} ESCAPE '\\'",
                    $"e.title LIKE {likeName} ESCAPE '\\'",
                    $@"EXISTS (SELECT 1 FROM entry_people ep JOIN people p ON p.id = ep.person_id
                                WHERE ep.entry_id = e.id AND p.name LIKE {likeName} ESCAPE '\')",
                    $@"EXISTS (SELECT 1 FROM entry_categories ec JOIN categories c ON c.id = ec.category_id
                                WHERE ec.entry_id = e.id AND c.name LIKE {likeName} ESCAPE '\')",
                };
                if (term.Any(char.IsLetterOrDigit))
                {
                    string ftsName = $"$kw{pidx}_fts";
                    ps.Add((ftsName, QuoteFts(term)));
                    ors.Add($"e.id IN (SELECT rowid FROM entries_fts WHERE entries_fts MATCH {ftsName})");
                }
                where.Add("(" + string.Join(" OR ", ors) + ")");
                pidx++;
            }
        }

        void AddContains(string columnExpr, string? value)
        {
            var v = (value ?? "").Trim();
            if (v.Length == 0) return;
            string name = $"$p{pidx++}";
            ps.Add((name, "%" + EscapeLike(v) + "%"));
            where.Add($"{columnExpr} LIKE {name} ESCAPE '\\'");
        }

        AddContains("e.code", query.Code);
        if (!string.IsNullOrWhiteSpace(query.Actor))
        {
            string name = $"$p{pidx++}";
            ps.Add((name, "%" + EscapeLike(query.Actor.Trim()) + "%"));
            where.Add($@"EXISTS (SELECT 1 FROM entry_people ep JOIN people p ON p.id = ep.person_id
                                WHERE ep.entry_id = e.id AND p.role = 'actor' AND p.name LIKE {name} ESCAPE '\')");
        }
        if (!string.IsNullOrWhiteSpace(query.Director))
        {
            string name = $"$p{pidx++}";
            ps.Add((name, "%" + EscapeLike(query.Director.Trim()) + "%"));
            where.Add($@"EXISTS (SELECT 1 FROM entry_people ep JOIN people p ON p.id = ep.person_id
                                WHERE ep.entry_id = e.id AND p.role = 'director' AND p.name LIKE {name} ESCAPE '\')");
        }
        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            string name = $"$p{pidx++}";
            ps.Add((name, "%" + EscapeLike(query.Category.Trim()) + "%"));
            where.Add($@"EXISTS (SELECT 1 FROM entry_categories ec JOIN categories c ON c.id = ec.category_id
                                WHERE ec.entry_id = e.id AND c.name LIKE {name} ESCAPE '\')");
        }

        if (query.MinDuration is double minDur)
        {
            ps.Add(("$minDur", minDur));
            where.Add("e.duration >= $minDur");
        }
        if (query.MaxDuration is double maxDur)
        {
            ps.Add(("$maxDur", maxDur));
            where.Add("e.duration <= $maxDur");
        }

        switch ((query.Resolution ?? "").Trim().ToLowerInvariant())
        {
            case "4k":
                where.Add("e.width >= 3840 AND e.height >= 2160");
                break;
            case "1080p":
                where.Add("e.width >= 1920 AND e.height >= 1080");
                break;
            case "720p":
                where.Add("e.width >= 1280 AND e.height >= 720");
                break;
            case "sd":
                where.Add("e.height > 0 AND e.height < 720");
                break;
        }

        if (!string.IsNullOrWhiteSpace(query.VideoCodec))
        {
            ps.Add(("$vcodec", query.VideoCodec.Trim().ToLowerInvariant()));
            where.Add("LOWER(e.video_codec) = $vcodec");
        }
        if (!string.IsNullOrWhiteSpace(query.AudioCodec))
        {
            var ac = query.AudioCodec.Trim().ToLowerInvariant();
            if (ac == "none")
            {
                where.Add("e.audio_codec = ''");
            }
            else
            {
                ps.Add(("$acodec", ac));
                where.Add("LOWER(e.audio_codec) = $acodec");
            }
        }
        if (!string.IsNullOrWhiteSpace(query.FileStatus))
        {
            ps.Add(("$status", query.FileStatus.Trim().ToLowerInvariant()));
            where.Add("e.file_status = $status");
        }
        switch ((query.EntryFlag ?? "").Trim().ToLowerInvariant())
        {
            case "pending":
                where.Add($"e.file_status = '{StatusPending}'");
                break;
            case "placeholder":
                where.Add("e.title_is_placeholder = 1");
                break;
        }

        string whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";

        using var conn = Open();
        int total, online, missing, pending;
        using (var stats = conn.CreateCommand())
        {
            stats.CommandText = $"""
                SELECT COUNT(*),
                       COALESCE(SUM(CASE WHEN e.file_status='online' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN e.file_status='missing' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN e.file_status='pending' THEN 1 ELSE 0 END), 0)
                FROM entries e {whereSql}
                """;
            foreach (var (name, value) in ps) stats.Parameters.AddWithValue(name, value);
            using var r = stats.ExecuteReader();
            r.Read();
            total = r.GetInt32(0);
            online = r.GetInt32(1);
            missing = r.GetInt32(2);
            pending = r.GetInt32(3);
        }

        var entries = new List<LibraryEntry>();
        if (total > 0 && offset < total)
        {
            using var page = conn.CreateCommand();
            page.CommandText = $"""
                SELECT e.* FROM entries e {whereSql}
                ORDER BY e.updated_at DESC, e.id DESC
                LIMIT $limit OFFSET $offset
                """;
            foreach (var (name, value) in ps) page.Parameters.AddWithValue(name, value);
            page.Parameters.AddWithValue("$limit", limit);
            page.Parameters.AddWithValue("$offset", offset);
            entries = ReadEntriesFromCommand(page);
            LoadRelations(conn, entries);
        }

        return new SearchResult
        {
            Entries = entries,
            TotalCount = total,
            OnlineCount = online,
            MissingCount = missing,
            PendingCount = pending,
            Offset = offset,
        };
    }

    // ---------------------------------------------------------------- 文件追踪与重定位

    internal List<LibraryEntry> GetMissingEntries(IReadOnlyCollection<long>? onlyIds = null)
    {
        using var conn = Open();
        var list = new List<LibraryEntry>();
        if (onlyIds != null && onlyIds.Count == 0) return list;
        using var cmd = conn.CreateCommand();
        if (onlyIds == null)
        {
            cmd.CommandText = "SELECT * FROM entries WHERE file_status='missing' ORDER BY id";
        }
        else
        {
            var names = new List<string>();
            int i = 0;
            foreach (var id in onlyIds)
            {
                string n = $"$id{i++}";
                names.Add(n);
                cmd.Parameters.AddWithValue(n, id);
            }
            cmd.CommandText = $"SELECT * FROM entries WHERE file_status='missing' AND id IN ({string.Join(",", names)}) ORDER BY id";
        }
        list = ReadEntriesFromCommand(cmd);
        LoadRelations(conn, list);
        return list;
    }

    internal int CountMissing()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM entries WHERE file_status='missing'";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>媒体库中所有条目原片路径所在目录（去重，含已丢失条目的历史目录）。</summary>
    internal List<string> GetHistoricalDirectories()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path FROM entries";
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var path = r.GetString(0);
            if (string.IsNullOrWhiteSpace(path)) continue;
            string? dir;
            try { dir = Path.GetDirectoryName(path); }
            catch { dir = null; }
            if (string.IsNullOrWhiteSpace(dir)) continue;
            if (seen.Add(dir!)) dirs.Add(dir!);
        }
        return dirs;
    }

    /// <summary>重定位命中：把条目原片引用改到新路径并标记在线。</summary>
    internal void RelocateEntry(long id, string newPath)
    {
        newPath = Path.GetFullPath(newPath);
        if (!File.Exists(newPath))
            throw new FileNotFoundException("原片不存在", newPath);
        var mtime = File.GetLastWriteTimeUtc(newPath).ToString("o");
        var now = NowIso();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE entries
            SET file_path=$path, file_status='online', file_mtime_utc=$mtime, updated_at=$now
            WHERE id=$id
            """;
        cmd.Parameters.AddWithValue("$path", newPath);
        cmd.Parameters.AddWithValue("$mtime", mtime);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Parameters.AddWithValue("$id", id);
        if (cmd.ExecuteNonQuery() == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
    }

    // ---------------------------------------------------------------- 备份导入

    /// <summary>
    /// 导入备份条目：replace=true 先清空媒体库再重建；false 合并进现有库
    /// （按非空编号或内容指纹匹配已有条目并合并元数据，其余新建）。
    /// </summary>
    /// <summary>
    /// 导入重建（完整操作）：合并或清空重建媒体库；结束后刷新文件状态并返回计数、缺失条目与缺失的新条目 ID。
    /// 缺失新原片的扫描重定位策略由备份 module 在导入后统一编排。
    /// </summary>
    public BackupApplyResult ApplyImport(IReadOnlyList<LibraryEntry> incoming, bool replace)
    {
        var apply = ImportEntries(incoming, replace);
        RefreshFileStatuses();
        apply.MissingCount = CountMissing();
        apply.MissingCreatedIds = GetMissingEntries(apply.CreatedIds).Select(e => e.Id).ToList();
        return apply;
    }

    internal BackupApplyResult ImportEntries(IReadOnlyList<LibraryEntry> incoming, bool replace)
    {
        var result = new BackupApplyResult();
        using var conn = Open();
        using var tx = conn.BeginTransaction();

        if (replace)
        {
            result.ReplacedCleared = Convert.ToInt32(ScalarTx(conn, tx, "SELECT COUNT(*) FROM entries"));
            foreach (var sql in new[]
                     {
                         "DELETE FROM entries_fts",
                         "DELETE FROM entry_categories",
                         "DELETE FROM entry_people",
                         "DELETE FROM entries",
                         "DELETE FROM people",
                         "DELETE FROM categories",
                     })
            {
                using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = sql;
                del.ExecuteNonQuery();
            }
        }

        var byCode = new Dictionary<string, long>(StringComparer.Ordinal);
        var byFp = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!replace)
        {
            using var q = conn.CreateCommand();
            q.Transaction = tx;
            q.CommandText = "SELECT id, code, fingerprint FROM entries";
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt64(0);
                var c = r.GetString(1);
                var f = r.GetString(2);
                if (c.Length > 0) byCode[c] = id;
                if (f.Length > 0) byFp[f] = id;
            }
        }

        var now = NowIso();
        foreach (var src in incoming)
        {
            string code = (src.Code ?? "").Trim();
            string title = (src.Title ?? "").Trim();
            string fp = src.Fingerprint ?? "";

            long? match = null;
            if (code.Length > 0 && byCode.TryGetValue(code, out var idByCode)) match = idByCode;
            else if (fp.Length > 0 && byFp.TryGetValue(fp, out var idByFp)) match = idByFp;

            if (match is long eid)
            {
                var meta = ReadMetaTx(conn, tx, eid);
                string mergedCode = meta.Code;
                if (mergedCode.Length == 0 && code.Length > 0 &&
                    (!byCode.TryGetValue(code, out var other) || other == eid))
                    mergedCode = code;
                string mergedTitle = meta.Title.Length > 0 ? meta.Title : title;

                var actors = NormalizeNames(meta.Actors.Concat(src.Actors ?? new List<string>()));
                var directors = NormalizeNames(meta.Directors.Concat(src.Directors ?? new List<string>()));
                var cats = NormalizeNames(meta.Categories.Concat(src.Categories ?? new List<string>()));

                using (var upd = conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE entries SET code=$code, title=$title, updated_at=$now WHERE id=$id";
                    upd.Parameters.AddWithValue("$code", mergedCode);
                    upd.Parameters.AddWithValue("$title", mergedTitle);
                    upd.Parameters.AddWithValue("$now", now);
                    upd.Parameters.AddWithValue("$id", eid);
                    upd.ExecuteNonQuery();
                }
                ReplaceLinks(conn, tx, eid, RoleActor, actors);
                ReplaceLinks(conn, tx, eid, RoleDirector, directors);
                ReplaceCategories(conn, tx, eid, cats);
                SyncFts(conn, tx, eid);

                if (mergedCode.Length > 0) byCode[mergedCode] = eid;
                if (fp.Length > 0) byFp[fp] = eid;
                result.Merged++;
                result.MergedIds.Add(eid);
                continue;
            }

            string path;
            try
            {
                path = string.IsNullOrWhiteSpace(src.FilePath) ? "" : Path.GetFullPath(src.FilePath);
            }
            catch
            {
                path = src.FilePath ?? "";
            }
            bool exists = false;
            if (path.Length > 0)
            {
                try { exists = File.Exists(path); } catch { exists = false; }
            }
            string status = path.Length == 0 ? StatusPending : exists ? StatusOnline : StatusMissing;
            string mtime = exists ? File.GetLastWriteTimeUtc(path).ToString("o") : (src.FileModifiedUtc ?? "");
            ReservePlaceholderNo(conn, tx, src.PlaceholderNo);
            string createdAt = string.IsNullOrWhiteSpace(src.CreatedAt) ? now : src.CreatedAt;
            string updatedAt = string.IsNullOrWhiteSpace(src.UpdatedAt) ? now : src.UpdatedAt;

            long newId;
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO entries (
                        code, title, duration, width, height, fps,
                        video_codec, video_profile, pixel_format,
                        audio_codec, audio_sample_rate, audio_channels,
                        bitrate, file_size, container,
                        file_path, fingerprint, file_status, file_mtime_utc,
                        original_file_name, placeholder_no, title_is_placeholder,
                        created_at, updated_at
                    ) VALUES (
                        $code, $title, $duration, $width, $height, $fps,
                        $vc, $vp, $pf,
                        $ac, $asr, $ach,
                        $br, $fs, $container,
                        $path, $fp, $status, $mtime,
                        $orig, $placeholderNo, $isPlaceholder,
                        $created, $updated
                    );
                    SELECT last_insert_rowid();
                    """;
                ins.Parameters.AddWithValue("$code", code);
                ins.Parameters.AddWithValue("$title", title);
                ins.Parameters.AddWithValue("$duration", src.DurationSeconds);
                ins.Parameters.AddWithValue("$width", src.Width);
                ins.Parameters.AddWithValue("$height", src.Height);
                ins.Parameters.AddWithValue("$fps", src.Fps);
                ins.Parameters.AddWithValue("$vc", src.VideoCodec ?? "");
                ins.Parameters.AddWithValue("$vp", src.VideoProfile ?? "");
                ins.Parameters.AddWithValue("$pf", src.PixelFormat ?? "");
                ins.Parameters.AddWithValue("$ac", src.AudioCodec ?? "");
                ins.Parameters.AddWithValue("$asr", src.AudioSampleRate);
                ins.Parameters.AddWithValue("$ach", src.AudioChannels);
                ins.Parameters.AddWithValue("$br", src.BitRate);
                ins.Parameters.AddWithValue("$fs", src.FileSize);
                ins.Parameters.AddWithValue("$container", src.Container ?? "");
                ins.Parameters.AddWithValue("$path", path);
                ins.Parameters.AddWithValue("$fp", fp);
                ins.Parameters.AddWithValue("$status", status);
                ins.Parameters.AddWithValue("$mtime", mtime);
                ins.Parameters.AddWithValue("$orig", src.OriginalFileName ?? "");
                ins.Parameters.AddWithValue("$placeholderNo", src.PlaceholderNo);
                ins.Parameters.AddWithValue("$isPlaceholder", src.TitleIsPlaceholder ? 1 : 0);
                ins.Parameters.AddWithValue("$created", createdAt);
                ins.Parameters.AddWithValue("$updated", updatedAt);
                newId = (long)ins.ExecuteScalar()!;
            }

            var aList = NormalizeNames(src.Actors ?? new List<string>());
            var dList = NormalizeNames(src.Directors ?? new List<string>());
            var cList = NormalizeNames(src.Categories ?? new List<string>());
            ReplaceLinks(conn, tx, newId, RoleActor, aList);
            ReplaceLinks(conn, tx, newId, RoleDirector, dList);
            ReplaceCategories(conn, tx, newId, cList);
            SyncFts(conn, tx, newId);

            if (code.Length > 0) byCode[code] = newId;
            if (fp.Length > 0) byFp[fp] = newId;
            result.Created++;
            result.CreatedIds.Add(newId);
        }

        CleanupOrphans(conn, tx);
        tx.Commit();
        return result;
    }

    private static int ScalarTx(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static (string Code, string Title, List<string> Actors, List<string> Directors, List<string> Categories)
        ReadMetaTx(SqliteConnection conn, SqliteTransaction tx, long id)
    {
        string code = "", title = "";
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT code, title FROM entries WHERE id=$id";
            q.Parameters.AddWithValue("$id", id);
            using var r = q.ExecuteReader();
            if (r.Read()) { code = r.GetString(0); title = r.GetString(1); }
        }
        var actors = new List<string>();
        var directors = new List<string>();
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = """
                SELECT p.role, p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id
                WHERE ep.entry_id=$id ORDER BY ep.position
                """;
            q.Parameters.AddWithValue("$id", id);
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                if (r.GetString(0) == RoleActor) actors.Add(r.GetString(1));
                else directors.Add(r.GetString(1));
            }
        }
        var cats = new List<string>();
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = """
                SELECT c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id
                WHERE ec.entry_id=$id ORDER BY ec.position
                """;
            q.Parameters.AddWithValue("$id", id);
            using var r = q.ExecuteReader();
            while (r.Read()) cats.Add(r.GetString(0));
        }
        return (code, title, actors, directors, cats);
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
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        return ReadEntriesFromCommand(cmd);
    }

    private static List<LibraryEntry> ReadEntriesFromCommand(SqliteCommand cmd)
    {
        var list = new List<LibraryEntry>();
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
                OriginalFileName = r.GetString(r.GetOrdinal("original_file_name")),
                PlaceholderNo = r.GetInt64(r.GetOrdinal("placeholder_no")),
                TitleIsPlaceholder = r.GetInt32(r.GetOrdinal("title_is_placeholder")) != 0,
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

    internal static List<string> NormalizeNames(IEnumerable<string>? names)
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

    /// <summary>名称列表分隔符（只读复用，避免每次解析重新分配数组）。</summary>
    private static readonly char[] NameSeparators = [',', '，', '、', ';', '；', '\n', '\r'];

    /// <summary>把界面输入的逗号/顿号/分号/换行分隔文本拆成名称列表。</summary>
    internal static List<string> ParseNameList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        var parts = text.Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries);
        return NormalizeNames(parts);
    }

    private static string EscapeLike(string v)
        => v.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string QuoteFts(string term)
        => "\"" + term.Replace("\"", "\"\"") + "\"";

    private static string NowIso() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}

public sealed class BackupApplyResult
{
    public int Created { get; set; }
    public int Merged { get; set; }
    public int ReplacedCleared { get; set; }
    public List<long> CreatedIds { get; } = new();
    public List<long> MergedIds { get; } = new();
    public int MissingCount { get; set; }
    public List<long> MissingCreatedIds { get; set; } = new();
}

/// <summary>媒体库统计：总条目数与丢失条目数。</summary>
public sealed class LibraryStats
{
    public long TotalEntries { get; init; }
    public int MissingCount { get; init; }
}
