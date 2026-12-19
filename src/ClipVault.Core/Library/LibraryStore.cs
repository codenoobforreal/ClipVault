using System.Globalization;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Library;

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

    public LibraryStore(string dbPath) => DbPath = Path.GetFullPath(dbPath);

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
        }.ToString());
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
                updated_at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS idx_entries_code ON entries(code);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_code ON entries(code) WHERE code <> '';
            CREATE INDEX IF NOT EXISTS idx_entries_fingerprint ON entries(fingerprint);
            CREATE INDEX IF NOT EXISTS idx_entries_file_path ON entries(file_path);
            CREATE INDEX IF NOT EXISTS idx_entries_duration ON entries(duration);
            CREATE INDEX IF NOT EXISTS idx_entries_size ON entries(width, height);
            CREATE INDEX IF NOT EXISTS idx_entries_file_status ON entries(file_status);
            CREATE TABLE IF NOT EXISTS entry_numbering (name TEXT PRIMARY KEY, next_value INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS people (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                role TEXT NOT NULL CHECK(role IN ('actor','director')),
                UNIQUE(name, role));
            CREATE INDEX IF NOT EXISTS idx_people_name ON people(name);
            CREATE TABLE IF NOT EXISTS categories (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE);
            CREATE INDEX IF NOT EXISTS idx_categories_name ON categories(name);
            CREATE TABLE IF NOT EXISTS entry_people (
                entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
                person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(entry_id, person_id));
            CREATE INDEX IF NOT EXISTS idx_entry_people_person ON entry_people(person_id);
            CREATE TABLE IF NOT EXISTS entry_categories (
                entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
                category_id INTEGER NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
                position INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(entry_id, category_id));
            CREATE INDEX IF NOT EXISTS idx_entry_categories_category ON entry_categories(category_id);
            CREATE VIRTUAL TABLE IF NOT EXISTS entries_fts USING fts5(code, title, people, categories, tokenize='unicode61');
            """);
        // 旧库升级：只补列与编号表，不改动已有条目的元数据/指纹。
        foreach (var (col, def) in new[]
        {
            ("original_file_name", "TEXT NOT NULL DEFAULT ''"),
            ("placeholder_no", "INTEGER NOT NULL DEFAULT 0"),
            ("title_is_placeholder", "INTEGER NOT NULL DEFAULT 0"),
        })
            EnsureColumn(conn, "entries", col, def);
        Exec(conn,
            "INSERT OR IGNORE INTO entry_numbering(name, next_value) VALUES('placeholder', 1); " +
            $"UPDATE entries SET file_status='{StatusPending}' WHERE file_path='' AND file_status<>'{StatusPending}'; " +
            $"PRAGMA user_version={SchemaVersion};");
        tx.Commit();
    }

    private static void EnsureColumn(SqliteConnection conn, string table, string column, string definition)
    {
        using var check = Cmd(conn, null, $"PRAGMA table_info({table})");
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
        Exec(conn, $"ALTER TABLE {table} ADD COLUMN {column} {definition}");
    }

    /// <summary>占位编号只在事务内递增，删除条目或清空重建都不回收。</summary>
    private static long NextPlaceholderNo(SqliteConnection conn, SqliteTransaction tx)
    {
        long next = Convert.ToInt64(Scalar(conn, tx, "SELECT next_value FROM entry_numbering WHERE name='placeholder'"), CultureInfo.InvariantCulture);
        ExecTx(conn, tx, "UPDATE entry_numbering SET next_value=next_value+1 WHERE name='placeholder'");
        return next;
    }

    private static void ReservePlaceholderNo(SqliteConnection conn, SqliteTransaction tx, long used)
    {
        if (used > 0
            && Convert.ToInt64(Scalar(conn, tx, "SELECT next_value FROM entry_numbering WHERE name='placeholder'"), CultureInfo.InvariantCulture) <= used)
        {
            ExecTx(conn, tx, "UPDATE entry_numbering SET next_value=$value WHERE name='placeholder'", ("$value", used + 1));
        }
    }

    private static void ThrowIfCodeExists(SqliteConnection conn, SqliteTransaction tx, string code, long? exceptId = null)
    {
        if (code.Length == 0) return;
        var dup = exceptId is long id
            ? Scalar(conn, tx, "SELECT id FROM entries WHERE code=$code AND id<>$id LIMIT 1", ("$code", code), ("$id", id))
            : Scalar(conn, tx, "SELECT id FROM entries WHERE code=$code LIMIT 1", ("$code", code));
        if (dup != null) throw new InvalidOperationException($"编号已存在：{code}");
    }

    internal LibraryEntry CreateManual(string? code, string? title,
        IEnumerable<string>? actors, IEnumerable<string>? directors, IEnumerable<string>? categories)
    {
        (code, title) = ((code ?? "").Trim(), (title ?? "").Trim());
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        ThrowIfCodeExists(conn, tx, code);
        long placeholderNo = title.Length == 0 ? NextPlaceholderNo(conn, tx) : 0;
        if (placeholderNo > 0) title = PlaceholderTitle.Format(placeholderNo);
        using var ins = Cmd(conn, tx, InsertEntrySql, [
            .. FileParams(null, "", "", StatusPending, ""),
            ("$code", code),
            ("$title", title),
            ("$placeholderNo", placeholderNo),
            ("$isPlaceholder", placeholderNo > 0 ? 1 : 0),
            ("$created", now),
            ("$updated", now),
        ]);
        long id = (long)ins.ExecuteScalar()!;
        SyncAll(conn, tx, id, actors, directors, categories);
        CleanupOrphans(conn, tx);
        tx.Commit();
        return GetById(id) ?? new LibraryEntry { Id = id, Title = title, FileStatus = StatusPending };
    }

    internal List<IngestResult> IngestPrepared(IReadOnlyList<IngestBatchItem> items)
    {
        var results = new List<IngestResult>(items?.Count ?? 0);
        if (items == null || items.Count == 0) return results;
        var pairs = new List<(long Id, bool Created)>(items.Count);
        using var conn = Open();
        using (var tx = conn.BeginTransaction())
        {
            foreach (var item in items)
                pairs.Add(UpsertEntry(conn, tx, item));
            tx.Commit();
        }
        // 一次性读回条目与关联，避免逐条查询
        var byId = ReadEntriesByIds(conn, pairs.Select(p => p.Id));
        LoadRelations(conn, byId.Values.ToList());
        foreach (var (id, created) in pairs)
        {
            byId.TryGetValue(id, out var entry);
            results.Add(new IngestResult { EntryId = id, Created = created, Entry = entry ?? new LibraryEntry { Id = id } });
        }
        return results;
    }

    internal IngestResult Ingest(string path, MediaInfo? info, string fingerprint)
        => IngestPrepared([new IngestBatchItem { Path = path, Info = info, Fingerprint = fingerprint ?? "" }])[0];

    internal List<IngestResult> IngestBatch(IReadOnlyList<IngestBatchItem> items) => IngestPrepared(items);

    private static (long Id, bool Created) UpsertEntry(SqliteConnection conn, SqliteTransaction tx, IngestBatchItem item)
    {
        var (path, fingerprint, info) = (Path.GetFullPath(item.Path), item.Fingerprint ?? "", item.Info);
        string mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path).ToString("o") : "";
        string now = NowIso();
        // 分两次走索引查询（路径优先、再指纹），替代 OR 全表扫描：重复入库随库规模平方级退化。
        long? existingId = ScalarLong(conn, tx, "SELECT id FROM entries WHERE file_path = $path ORDER BY id ASC LIMIT 1", ("$path", path))
            ?? (fingerprint.Length > 0
                ? ScalarLong(conn, tx, "SELECT id FROM entries WHERE fingerprint = $fp ORDER BY id ASC LIMIT 1", ("$fp", fingerprint))
                : null);
        if (existingId is long eid)
        {
            ExecTx(conn, tx, UpdateTechnicalSql, [
                .. FileParams(info, path, fingerprint, StatusOnline, mtime),
                ("$now", now),
                ("$id", eid),
            ]);
            return (eid, false);
        }
        // 文件名乱码/无意义时不猜标题：写占位标题，原文件名仍单独保留。
        long placeholderNo = TitleQuality.LooksGarbled(path) ? NextPlaceholderNo(conn, tx) : 0;
        string title = placeholderNo > 0 ? PlaceholderTitle.Format(placeholderNo) : "";
        using var ins = Cmd(conn, tx, InsertEntrySql, [
            .. FileParams(info, path, fingerprint, StatusOnline, mtime),
            ("$code", ""),
            ("$title", title),
            ("$placeholderNo", placeholderNo),
            ("$isPlaceholder", placeholderNo > 0 ? 1 : 0),
            ("$created", now),
            ("$updated", now),
        ]);
        long id = (long)ins.ExecuteScalar()!;
        SyncFts(conn, tx, id);
        return (id, true);
    }

    private static (string Name, object Value)[] TechnicalFields(MediaInfo? info, string path)
    {
        return [
            ("$duration", info?.Duration ?? 0),
            ("$width", info?.Video?.Width ?? 0),
            ("$height", info?.Video?.Height ?? 0),
            ("$fps", info?.Video?.Fps ?? 0),
            ("$vc", info?.Video?.Codec ?? ""),
            ("$vp", info?.Video?.Profile ?? ""),
            ("$pf", info?.Video?.PixelFormat ?? ""),
            ("$ac", info?.Audio?.Codec ?? ""),
            ("$asr", info?.Audio?.SampleRate ?? 0),
            ("$ach", info?.Audio?.Channels ?? 0),
            ("$br", info?.BitRate ?? 0),
            ("$fs", info?.Size ?? 0),
            ("$container", info?.ContainerText ?? ""),
            ("$orig", Path.GetFileName(path)),
        ];
    }

    private static (string Name, object Value)[] FileParams(MediaInfo? info, string path, string fp, string status, string mtime)
        => [
            .. TechnicalFields(info, path),
            ("$path", path),
            ("$fp", fp),
            ("$status", status),
            ("$mtime", mtime),
        ];

    internal List<LibraryEntry> GetAll()
    {
        using var conn = Open();
        return ReadWithRelations(conn, "SELECT * FROM entries ORDER BY updated_at DESC, id DESC");
    }

    internal LibraryEntry? GetById(long id)
    {
        using var conn = Open();
        var list = ReadWithRelations(conn, "SELECT * FROM entries WHERE id=$id", ("$id", id));
        return list.Count == 0 ? null : list[0];
    }

    private long ScalarCount(string sql)
    {
        using var conn = Open();
        return Convert.ToInt64(Scalar(conn, null, sql), CultureInfo.InvariantCulture);
    }

    internal long CountEntries() => ScalarCount("SELECT COUNT(*) FROM entries");

    public LibraryStats GetStats() => new() { TotalEntries = CountEntries(), MissingCount = CountMissing() };

    public void UpdateMetadata(long id, string? code, string? title,
        IEnumerable<string>? actors, IEnumerable<string>? directors, IEnumerable<string>? categories)
    {
        (code, title) = ((code ?? "").Trim(), (title ?? "").Trim());
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM entries WHERE id=$id", ("$id", id)) == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
        ThrowIfCodeExists(conn, tx, code, id);
        try
        {
            ExecTx(conn, tx,
                "UPDATE entries SET code=$code, title=$title, " +
                "title_is_placeholder=CASE WHEN placeholder_no > 0 AND $title = '未知视频' || printf('%03d', placeholder_no) THEN 1 ELSE 0 END, " +
                "updated_at=$now WHERE id=$id",
                ("$code", code), ("$title", title), ("$now", now), ("$id", id));
            SyncAll(conn, tx, id, actors, directors, categories);
            CleanupOrphans(conn, tx);
            tx.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            try
            {
                tx.Rollback();
            }
            catch
            {
                /* ignore */
            }
            throw new InvalidOperationException(code.Length > 0 ? $"编号已存在：{code}" : "保存失败：数据约束冲突", ex);
        }
    }

    internal void UpdateTechnical(long id, string path, MediaInfo? info, string fingerprint)
    {
        path = Path.GetFullPath(path);
        bool exists = File.Exists(path);
        var (mtime, status) = exists ? (File.GetLastWriteTimeUtc(path).ToString("o"), StatusOnline) : ("", StatusMissing);
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        ExecTx(conn, tx, UpdateTechnicalSql, [
            .. FileParams(info, path, fingerprint, status, mtime),
            ("$now", now),
            ("$id", id),
        ]);
        tx.Commit();
    }

    internal void LinkFile(long id, string path, MediaInfo? info, string fingerprint)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("原片不存在", path);
        fingerprint ??= "";
        using var conn = Open();
        if (ScalarLong(
                conn,
                null,
                "SELECT id FROM entries WHERE id<>$id AND (file_path=$path OR ($fp<>'' AND fingerprint=$fp)) LIMIT 1",
                ("$id", id),
                ("$path", path),
                ("$fp", fingerprint)) is long other)
        {
            throw new InvalidOperationException($"该原片已关联到其他条目（id={other}），未重复关联");
        }
        if (ScalarLong(conn, null, "SELECT COUNT(*) FROM entries WHERE id=$id", ("$id", id)) == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
        UpdateTechnical(id, path, info, fingerprint);
    }

    public int RefreshFileStatuses()
    {
        using var conn = Open();
        var rows = new List<(long Id, string Path, string Status)>();
        using (var cmd = Cmd(conn, null, $"SELECT id, file_path, file_status FROM entries WHERE file_status<>'{StatusPending}'"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                rows.Add((r.GetInt64(0), r.GetString(1), r.GetString(2)));
        }
        int changed = 0;
        using var tx = conn.BeginTransaction();
        foreach (var (id, path, oldStatus) in rows)
        {
            var status = SafeFileExists(path) ? StatusOnline : StatusMissing;
            if (string.Equals(status, oldStatus, StringComparison.OrdinalIgnoreCase)) continue;
            ExecTx(conn, tx, "UPDATE entries SET file_status=$s WHERE id=$id", ("$s", status), ("$id", id));
            changed++;
        }
        tx.Commit();
        return changed;
    }

    public bool Delete(long id)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        ExecTx(conn, tx, "DELETE FROM entries_fts WHERE rowid=$id", ("$id", id));
        int affected = ExecTx(conn, tx, "DELETE FROM entries WHERE id=$id", ("$id", id));
        CleanupOrphans(conn, tx);
        tx.Commit();
        return affected > 0;
    }

    public SearchResult Search(EntryQuery query, int limit = 200, int offset = 0)
    {
        if (limit <= 0) limit = 200;
        if (limit > 10000) limit = 10000;
        if (offset < 0) offset = 0;
        var where = new List<string>();
        var ps = new List<(string Name, object Value)>();
        int pidx = 0;
        const string PersonNameTpl =
            "EXISTS (SELECT 1 FROM entry_people ep JOIN people p ON p.id = ep.person_id " +
            "WHERE ep.entry_id = e.id AND p.name LIKE {p} ESCAPE '\\')";
        const string RolePersonTpl =
            "EXISTS (SELECT 1 FROM entry_people ep JOIN people p ON p.id = ep.person_id " +
            "WHERE ep.entry_id = e.id AND p.role = '{0}' AND p.name LIKE {p} ESCAPE '\\')";
        const string CategoryTpl =
            "EXISTS (SELECT 1 FROM entry_categories ec JOIN categories c ON c.id = ec.category_id " +
            "WHERE ec.entry_id = e.id AND c.name LIKE {p} ESCAPE '\\')";

        string AddLike(string? value)
        {
            var v = (value ?? "").Trim();
            if (v.Length == 0) return "";
            string name = $"$p{pidx++}";
            ps.Add((name, "%" + EscapeLike(v) + "%"));
            return name;
        }
        void AddParam(string name, object value, string clause)
        {
            ps.Add((name, value));
            where.Add(clause);
        }

        string keyword = (query.Keyword ?? "").Trim();
        foreach (var term in keyword.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string likeName = $"$kw{pidx}_like";
            ps.Add((likeName, "%" + EscapeLike(term) + "%"));
            var ors = new List<string>
            {
                $"e.code LIKE {likeName} ESCAPE '\\'",
                $"e.title LIKE {likeName} ESCAPE '\\'",
                PersonNameTpl.Replace("{p}", likeName),
                CategoryTpl.Replace("{p}", likeName),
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

        if (AddLike(query.Code) is { Length: > 0 } codeName)
            where.Add($"e.code LIKE {codeName} ESCAPE '\\'");
        if (AddLike(query.Actor) is { Length: > 0 } actorName)
            where.Add(RolePersonTpl.Replace("{0}", RoleActor).Replace("{p}", actorName));
        if (AddLike(query.Director) is { Length: > 0 } dirName)
            where.Add(RolePersonTpl.Replace("{0}", RoleDirector).Replace("{p}", dirName));
        if (AddLike(query.Category) is { Length: > 0 } catName)
            where.Add(CategoryTpl.Replace("{p}", catName));
        if (query.MinDuration is double minDur) AddParam("$minDur", minDur, "e.duration >= $minDur");
        if (query.MaxDuration is double maxDur) AddParam("$maxDur", maxDur, "e.duration <= $maxDur");

        string? resClause = (query.Resolution ?? "").Trim().ToLowerInvariant() switch
        {
            "4k" => "e.width >= 3840 AND e.height >= 2160",
            "1080p" => "e.width >= 1920 AND e.height >= 1080",
            "720p" => "e.width >= 1280 AND e.height >= 720",
            "sd" => "e.height > 0 AND e.height < 720",
            _ => null,
        };
        if (resClause != null) where.Add(resClause);
        string videoCodec = (query.VideoCodec ?? "").Trim().ToLowerInvariant();
        if (videoCodec.Length > 0) AddParam("$vcodec", videoCodec, "LOWER(e.video_codec) = $vcodec");
        string audioCodec = (query.AudioCodec ?? "").Trim().ToLowerInvariant();
        if (audioCodec == "none") where.Add("e.audio_codec = ''");
        else if (audioCodec.Length > 0) AddParam("$acodec", audioCodec, "LOWER(e.audio_codec) = $acodec");
        string fileStatus = (query.FileStatus ?? "").Trim().ToLowerInvariant();
        if (fileStatus.Length > 0) AddParam("$status", fileStatus, "e.file_status = $status");
        string flag = (query.EntryFlag ?? "").Trim().ToLowerInvariant();
        if (flag == "pending") where.Add($"e.file_status = '{StatusPending}'");
        else if (flag == "placeholder") where.Add("e.title_is_placeholder = 1");

        string whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";
        using var conn = Open();
        int total, online, missing, pending;
        using (var stats = Cmd(conn, null,
            "SELECT COUNT(*), " +
            "COALESCE(SUM(CASE WHEN e.file_status='online' THEN 1 ELSE 0 END), 0), " +
            "COALESCE(SUM(CASE WHEN e.file_status='missing' THEN 1 ELSE 0 END), 0), " +
            $"COALESCE(SUM(CASE WHEN e.file_status='pending' THEN 1 ELSE 0 END), 0) FROM entries e {whereSql}",
            ps.ToArray()))
        using (var r = stats.ExecuteReader())
        {
            (total, online, missing, pending) = r.Read()
                ? (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3))
                : (0, 0, 0, 0);
        }

        var entries = new List<LibraryEntry>();
        if (total > 0 && offset < total)
        {
            using var page = Cmd(conn, null,
                $"SELECT e.* FROM entries e {whereSql} ORDER BY e.updated_at DESC, e.id DESC LIMIT $limit OFFSET $offset",
                [.. ps, ("$limit", limit), ("$offset", offset)]);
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

    internal List<LibraryEntry> GetMissingEntries(IReadOnlyCollection<long>? onlyIds = null)
    {
        if (onlyIds != null && onlyIds.Count == 0) return new List<LibraryEntry>();
        using var conn = Open();
        if (onlyIds == null) return ReadWithRelations(conn, "SELECT * FROM entries WHERE file_status='missing' ORDER BY id");
        var (names, args) = NamedIds(onlyIds);
        return ReadWithRelations(conn, $"SELECT * FROM entries WHERE file_status='missing' AND id IN ({names}) ORDER BY id", args);
    }

    internal int CountMissing() => (int)ScalarCount("SELECT COUNT(*) FROM entries WHERE file_status='missing'");

    internal List<string> GetHistoricalDirectories()
    {
        using var conn = Open();
        using var cmd = Cmd(conn, null, "SELECT file_path FROM entries");
        using var r = cmd.ExecuteReader();
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read())
        {
            if (SafeDirName(r.GetString(0)) is { } dir && seen.Add(dir))
                dirs.Add(dir);
        }
        return dirs;
    }

    private static string? SafeDirName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return Path.GetDirectoryName(path) is { Length: > 0 } dir && !string.IsNullOrWhiteSpace(dir) ? dir : null;
        }
        catch
        {
            return null;
        }
    }

    internal void RelocateEntry(long id, string newPath)
    {
        newPath = Path.GetFullPath(newPath);
        if (!File.Exists(newPath)) throw new FileNotFoundException("原片不存在", newPath);
        using var conn = Open();
        int affected = ExecTx(conn, null,
            "UPDATE entries SET file_path=$path, file_status='online', file_mtime_utc=$mtime, updated_at=$now WHERE id=$id",
            ("$path", newPath),
            ("$mtime", File.GetLastWriteTimeUtc(newPath).ToString("o")),
            ("$now", NowIso()),
            ("$id", id));
        if (affected == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
    }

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
            result.ReplacedCleared = Convert.ToInt32(Scalar(conn, tx, "SELECT COUNT(*) FROM entries"), CultureInfo.InvariantCulture);
            ExecTx(conn, tx,
                "DELETE FROM entries_fts; DELETE FROM entry_categories; DELETE FROM entry_people; " +
                "DELETE FROM entries; DELETE FROM people; DELETE FROM categories;");
        }
        var byCode = new Dictionary<string, long>(StringComparer.Ordinal);
        var byFp = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!replace)
        {
            using var q = Cmd(conn, tx, "SELECT id, code, fingerprint FROM entries");
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt64(0);
                if (r.GetString(1) is { Length: > 0 } c) byCode[c] = id;
                if (r.GetString(2) is { Length: > 0 } f) byFp[f] = id;
            }
        }
        var now = NowIso();
        foreach (var src in incoming)
        {
            var (code, title, fp) = ((src.Code ?? "").Trim(), (src.Title ?? "").Trim(), src.Fingerprint ?? "");
            long? match = null;
            if (code.Length > 0 && byCode.TryGetValue(code, out var idByCode)) match = idByCode;
            else if (fp.Length > 0 && byFp.TryGetValue(fp, out var idByFp)) match = idByFp;
            if (match is long eid)
            {
                var meta = ReadMetaTx(conn, tx, eid);
                string mergedCode = meta.Code.Length == 0 && code.Length > 0 && (!byCode.TryGetValue(code, out var other) || other == eid)
                    ? code
                    : meta.Code;
                string mergedTitle = meta.Title.Length > 0 ? meta.Title : title;
                ExecTx(conn, tx, "UPDATE entries SET code=$code, title=$title, updated_at=$now WHERE id=$id",
                    ("$code", mergedCode), ("$title", mergedTitle), ("$now", now), ("$id", eid));
                SyncAll(conn, tx, eid,
                    meta.Actors.Concat(src.Actors ?? []),
                    meta.Directors.Concat(src.Directors ?? []),
                    meta.Categories.Concat(src.Categories ?? []));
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
            bool exists = path.Length > 0 && SafeFileExists(path);
            string status = path.Length == 0 ? StatusPending : exists ? StatusOnline : StatusMissing;
            string mtime = exists ? File.GetLastWriteTimeUtc(path).ToString("o") : (src.FileModifiedUtc ?? "");
            ReservePlaceholderNo(conn, tx, src.PlaceholderNo);
            string createdAt = string.IsNullOrWhiteSpace(src.CreatedAt) ? now : src.CreatedAt;
            string updatedAt = string.IsNullOrWhiteSpace(src.UpdatedAt) ? now : src.UpdatedAt;
            using var ins = Cmd(conn, tx, InsertEntrySql, [
                ("$code", code),
                ("$title", title),
                ("$duration", src.DurationSeconds),
                ("$width", src.Width),
                ("$height", src.Height),
                ("$fps", src.Fps),
                ("$vc", src.VideoCodec ?? ""),
                ("$vp", src.VideoProfile ?? ""),
                ("$pf", src.PixelFormat ?? ""),
                ("$ac", src.AudioCodec ?? ""),
                ("$asr", src.AudioSampleRate),
                ("$ach", src.AudioChannels),
                ("$br", src.BitRate),
                ("$fs", src.FileSize),
                ("$container", src.Container ?? ""),
                ("$path", path),
                ("$fp", fp),
                ("$status", status),
                ("$mtime", mtime),
                ("$orig", src.OriginalFileName ?? ""),
                ("$placeholderNo", src.PlaceholderNo),
                ("$isPlaceholder", src.TitleIsPlaceholder ? 1 : 0),
                ("$created", createdAt),
                ("$updated", updatedAt),
            ]);
            long newId = (long)ins.ExecuteScalar()!;
            SyncAll(conn, tx, newId, src.Actors, src.Directors, src.Categories);
            if (code.Length > 0) byCode[code] = newId;
            if (fp.Length > 0) byFp[fp] = newId;
            result.Created++;
            result.CreatedIds.Add(newId);
        }
        CleanupOrphans(conn, tx);
        tx.Commit();
        return result;
    }

    private static (string Code, string Title, List<string> Actors, List<string> Directors, List<string> Categories)
        ReadMetaTx(SqliteConnection conn, SqliteTransaction tx, long id)
    {
        string code = "";
        string title = "";
        using (var q = Cmd(conn, tx, "SELECT code, title FROM entries WHERE id=$id", ("$id", id)))
        using (var r = q.ExecuteReader())
        {
            if (r.Read())
            {
                code = r.GetString(0);
                title = r.GetString(1);
            }
        }
        const string PersonSql = "SELECT p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id WHERE ep.entry_id=$id AND p.role=$role ORDER BY ep.position";
        return (code, title,
            QueryStrings(conn, tx, PersonSql, ("$id", id), ("$role", RoleActor)),
            QueryStrings(conn, tx, PersonSql, ("$id", id), ("$role", RoleDirector)),
            QueryStrings(conn, tx,
                "SELECT c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id WHERE ec.entry_id=$id ORDER BY ec.position",
                ("$id", id)));
    }

    private static void SyncAll(SqliteConnection conn, SqliteTransaction tx, long id,
        IEnumerable<string>? actors, IEnumerable<string>? directors, IEnumerable<string>? categories)
    {
        ReplaceLinks(conn, tx, id, RoleActor, NormalizeNames(actors));
        ReplaceLinks(conn, tx, id, RoleDirector, NormalizeNames(directors));
        ReplaceCategories(conn, tx, id, NormalizeNames(categories));
        SyncFts(conn, tx, id);
    }

    private static void ReplaceLinks(SqliteConnection conn, SqliteTransaction tx, long entryId, string role, List<string> names)
    {
        ExecTx(conn, tx, "DELETE FROM entry_people WHERE entry_id=$id AND person_id IN (SELECT id FROM people WHERE role=$role)", ("$id", entryId), ("$role", role));
        for (int i = 0; i < names.Count; i++)
            ExecTx(conn, tx, """
                INSERT OR IGNORE INTO people(name, role) VALUES($name, $role);
                INSERT OR REPLACE INTO entry_people(entry_id, person_id, position) SELECT $id, id, $pos FROM people WHERE name=$name AND role=$role;
                """, ("$name", names[i]), ("$role", role), ("$id", entryId), ("$pos", i));
    }

    private static void ReplaceCategories(SqliteConnection conn, SqliteTransaction tx, long entryId, List<string> names)
    {
        ExecTx(conn, tx, "DELETE FROM entry_categories WHERE entry_id=$id", ("$id", entryId));
        for (int i = 0; i < names.Count; i++)
            ExecTx(conn, tx, """
                INSERT OR IGNORE INTO categories(name) VALUES($name);
                INSERT OR REPLACE INTO entry_categories(entry_id, category_id, position) SELECT $id, id, $pos FROM categories WHERE name=$name;
                """, ("$name", names[i]), ("$id", entryId), ("$pos", i));
    }

    private static void CleanupOrphans(SqliteConnection conn, SqliteTransaction tx)
        => ExecTx(conn, tx,
            "DELETE FROM people WHERE id NOT IN (SELECT person_id FROM entry_people); " +
            "DELETE FROM categories WHERE id NOT IN (SELECT category_id FROM entry_categories);");

    private static void SyncFts(SqliteConnection conn, SqliteTransaction tx, long entryId)
    {
        string code = "";
        string title = "";
        using (var q = Cmd(conn, tx, "SELECT code, title FROM entries WHERE id=$id", ("$id", entryId)))
        using (var r = q.ExecuteReader())
        {
            if (r.Read())
            {
                code = r.GetString(0);
                title = r.GetString(1);
            }
        }
        string peopleText = string.Join(" ",
            QueryStrings(conn, tx,
                "SELECT p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id WHERE ep.entry_id=$id ORDER BY ep.position",
                ("$id", entryId)));
        string catsText = string.Join(" ",
            QueryStrings(conn, tx,
                "SELECT c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id WHERE ec.entry_id=$id ORDER BY ec.position",
                ("$id", entryId)));
        ExecTx(conn, tx,
            "DELETE FROM entries_fts WHERE rowid=$id; " +
            "INSERT INTO entries_fts(rowid, code, title, people, categories) VALUES($id, $code, $title, $people, $cats);",
            ("$id", entryId), ("$code", code), ("$title", title), ("$people", peopleText), ("$cats", catsText));
    }

    private static List<LibraryEntry> ReadWithRelations(SqliteConnection conn, string sql, params (string Name, object Value)[] args)
    {
        using var cmd = Cmd(conn, null, sql, args);
        var list = ReadEntriesFromCommand(cmd);
        LoadRelations(conn, list);
        return list;
    }

    private static Dictionary<long, LibraryEntry> ReadEntriesByIds(SqliteConnection conn, IEnumerable<long> ids)
    {
        var byId = new Dictionary<long, LibraryEntry>();
        foreach (var chunk in ids.Distinct().Chunk(400))
        {
            var (names, args) = NamedIds(chunk);
            using var read = Cmd(conn, null, $"SELECT * FROM entries WHERE id IN ({names})", args);
            foreach (var e in ReadEntriesFromCommand(read))
                byId[e.Id] = e;
        }
        return byId;
    }

    private static (string Names, (string Name, object Value)[] Args) NamedIds(IEnumerable<long> ids)
    {
        var args = ids.Select((id, i) => ($"$id{i}", (object)id)).ToArray();
        return (string.Join(",", args.Select(a => a.Item1)), args);
    }

    private static List<string> QueryStrings(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
    {
        using var q = Cmd(conn, tx, sql, args);
        var list = new List<string>();
        using var r = q.ExecuteReader();
        while (r.Read())
            list.Add(r.GetString(0));
        return list;
    }

    private static List<LibraryEntry> ReadEntriesFromCommand(SqliteCommand cmd)
    {
        var list = new List<LibraryEntry>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            int O(string name) => r.GetOrdinal(name);
            list.Add(new LibraryEntry
            {
                Id = r.GetInt64(O("id")),
                Code = r.GetString(O("code")),
                Title = r.GetString(O("title")),
                DurationSeconds = r.GetDouble(O("duration")),
                Width = r.GetInt32(O("width")),
                Height = r.GetInt32(O("height")),
                Fps = r.GetDouble(O("fps")),
                VideoCodec = r.GetString(O("video_codec")),
                VideoProfile = r.GetString(O("video_profile")),
                PixelFormat = r.GetString(O("pixel_format")),
                AudioCodec = r.GetString(O("audio_codec")),
                AudioSampleRate = r.GetInt32(O("audio_sample_rate")),
                AudioChannels = r.GetInt32(O("audio_channels")),
                BitRate = r.GetInt64(O("bitrate")),
                FileSize = r.GetInt64(O("file_size")),
                Container = r.GetString(O("container")),
                FilePath = r.GetString(O("file_path")),
                Fingerprint = r.GetString(O("fingerprint")),
                FileStatus = r.GetString(O("file_status")),
                FileModifiedUtc = r.GetString(O("file_mtime_utc")),
                OriginalFileName = r.GetString(O("original_file_name")),
                PlaceholderNo = r.GetInt64(O("placeholder_no")),
                TitleIsPlaceholder = r.GetInt32(O("title_is_placeholder")) != 0,
                CreatedAt = r.GetString(O("created_at")),
                UpdatedAt = r.GetString(O("updated_at")),
            });
        }
        return list;
    }

    private static void LoadRelations(SqliteConnection conn, List<LibraryEntry> entries)
    {
        if (entries.Count == 0) return;
        var map = entries.ToDictionary(e => e.Id);
        using (var cmd = Cmd(conn, null, "SELECT ep.entry_id, p.role, p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id ORDER BY ep.entry_id, ep.position"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (map.TryGetValue(r.GetInt64(0), out var e)
                    && (r.GetString(1) == RoleActor ? e.Actors : r.GetString(1) == RoleDirector ? e.Directors : null) is { } list)
                {
                    list.Add(r.GetString(2));
                }
            }
        }
        using (var cmd = Cmd(conn, null, "SELECT ec.entry_id, c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id ORDER BY ec.entry_id, ec.position"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (map.TryGetValue(r.GetInt64(0), out var e))
                    e.Categories.Add(r.GetString(1));
            }
        }
    }

    internal static List<string> NormalizeNames(IEnumerable<string>? names)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names ?? [])
        {
            if ((raw ?? "").Trim() is { Length: > 0 } name && seen.Add(name))
                result.Add(name);
        }
        return result;
    }

    /// <summary>名称列表分隔符（只读复用，避免每次解析重新分配数组）。</summary>
    private static readonly char[] NameSeparators = [',', '，', '、', ';', '；', '\n', '\r'];

    internal static List<string> ParseNameList(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? new List<string>()
            : NormalizeNames(text.Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries));

    private static string EscapeLike(string v) => v.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
    private static string QuoteFts(string term) => "\"" + term.Replace("\"", "\"\"") + "\"";
    private static string NowIso() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    private static void Exec(SqliteConnection conn, string sql) => ExecTx(conn, null, sql);

    private static SqliteCommand Cmd(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx ?? cmd.Transaction;
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private static T WithCmd<T>(SqliteConnection conn, SqliteTransaction? tx, string sql, (string Name, object Value)[] args, Func<SqliteCommand, T> run)
    {
        using var cmd = Cmd(conn, tx, sql, args);
        return run(cmd);
    }

    private static int ExecTx(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
        => WithCmd(conn, tx, sql, args, c => c.ExecuteNonQuery());

    private static object? Scalar(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
        => WithCmd(conn, tx, sql, args, c => c.ExecuteScalar());

    private static long? ScalarLong(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
        => Scalar(conn, tx, sql, args) is long v ? v : null;

    private const string InsertEntrySql = """
        INSERT INTO entries (
            code, title, duration, width, height, fps,
            video_codec, video_profile, pixel_format, audio_codec, audio_sample_rate, audio_channels,
            bitrate, file_size, container, file_path, fingerprint, file_status,
            file_mtime_utc, original_file_name, placeholder_no, title_is_placeholder, created_at, updated_at)
        VALUES (
            $code, $title, $duration, $width, $height, $fps,
            $vc, $vp, $pf, $ac, $asr, $ach,
            $br, $fs, $container, $path, $fp, $status,
            $mtime, $orig, $placeholderNo, $isPlaceholder, $created, $updated);
        SELECT last_insert_rowid();
        """;

    private const string UpdateTechnicalSql = """
        UPDATE entries SET
            duration=$duration, width=$width, height=$height, fps=$fps,
            video_codec=$vc, video_profile=$vp, pixel_format=$pf, audio_codec=$ac,
            audio_sample_rate=$asr, audio_channels=$ach, bitrate=$br, file_size=$fs,
            container=$container, file_path=$path, fingerprint=$fp, file_status=$status,
            file_mtime_utc=$mtime, original_file_name=$orig, updated_at=$now
        WHERE id=$id
        """;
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

public sealed class LibraryStats
{
    public long TotalEntries { get; init; }
    public int MissingCount { get; init; }
}
