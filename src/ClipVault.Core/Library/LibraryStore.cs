using System.Globalization;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Library;

public sealed partial class LibraryStore
{
    public const int SchemaVersion = 5;
    public const string StatusOnline = "online";
    public const string StatusMissing = "missing";
    /// <summary>尚无原片的占位条目；不会被文件状态刷新误标为丢失。</summary>
    public const string StatusPending = "pending";
    public const string RoleActor = "actor";
    public const string RoleDirector = "director";
    public const string SubtitleModeAuto = "auto";
    public const string SubtitleModeYes = "yes";
    public const string SubtitleModeNo = "no";
    public const string EntityCategory = "category";
    public const string EntitySeries = "series";
    public const string EntityPublisher = "publisher";
    public const string ActivityIngest = "ingest";
    public const string ActivityEdit = "edit";
    public const string ActivityWatch = "watch";
    public const string ActivityExport = "export";
    public const string ActivityImport = "import";
    /// <summary>每个条目最多预览图数；首张为封面。</summary>
    public const int MaxEntryImages = 50;
    /// <summary>每个人员最多图片数（头像另计 1 张）。</summary>
    public const int MaxPersonPhotos = 50;
    /// <summary>活动记录保留条数，超出自动删除最旧。</summary>
    public const int MaxActivities = 10000;
    /// <summary>每个人员最多艺名使用记录（含当前艺名）。</summary>
    public const int MaxPersonNames = 50;
    /// <summary>每个人员最多社交账号。</summary>
    public const int MaxPersonSocialAccounts = 50;
    /// <summary>每个条目最多类别；超出拒绝新增。</summary>
    public const int MaxEntryCategories = 50;
    /// <summary>每个条目最多片段映射；超出拒绝新增。</summary>
    public const int MaxEntryRelations = 200;
    /// <summary>每个同内容组最多成员条目。</summary>
    public const int MaxContentGroupMembers = 200;
    public const string MatchKindContains = "contains";
    public const string MatchKindContainedBy = "contained_by";
    public const string MatchKindOverlap = "overlap";

    public string DbPath { get; }

    public AssetStore Assets { get; }

    public LibraryStore(string dbPath, AssetStore assets)
    {
        DbPath = Path.GetFullPath(dbPath);
        Assets = assets ?? throw new ArgumentNullException(nameof(assets));
    }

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
        long userVersion = Convert.ToInt64(Scalar(conn, tx, "PRAGMA user_version") ?? 0L, CultureInfo.InvariantCulture);
        Exec(conn, tx, CreateTablesSql);
        EnsureEntryColumns(conn, tx);
        SeedSocialPlatforms(conn, tx);
        if (userVersion > 0 && userVersion < SchemaVersion)
        {
            MigrateLegacySchema(conn, tx);
            Exec(conn, tx, "DROP TABLE IF EXISTS entries_fts;");
            MigrateRelationSchema(conn, tx, userVersion);
        }
        Exec(conn, tx, CreateIndexesSql);
        Exec(conn, tx, CreateFtsSql);
        if (userVersion > 0 && userVersion < SchemaVersion)
            RebuildFts(conn, tx);
        Exec(conn, tx,
            "INSERT OR IGNORE INTO entry_numbering(name, next_value) VALUES('placeholder', 1); " +
            $"UPDATE entries SET file_status='{StatusPending}' WHERE file_path='' AND file_status<>'{StatusPending}'; " +
            $"PRAGMA user_version={SchemaVersion};");
        tx.Commit();
    }

    private const string CreateTablesSql = """
        CREATE TABLE IF NOT EXISTS entries (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            code TEXT NOT NULL DEFAULT '',
            title TEXT NOT NULL DEFAULT '',
            title_zh TEXT NOT NULL DEFAULT '',
            rating INTEGER,
            series_id INTEGER,
            publisher_id INTEGER,
            release_date TEXT NOT NULL DEFAULT '',
            magnet TEXT NOT NULL DEFAULT '',
            subtitle_mode TEXT NOT NULL DEFAULT 'auto',
            subtitle_auto INTEGER NOT NULL DEFAULT 0,
            watched INTEGER NOT NULL DEFAULT 0,
            last_watched_at TEXT NOT NULL DEFAULT '',
            watch_count INTEGER NOT NULL DEFAULT 0,
            favorite INTEGER NOT NULL DEFAULT 0,
            notes TEXT NOT NULL DEFAULT '',
            content TEXT NOT NULL DEFAULT '',
            watch_progress REAL NOT NULL DEFAULT 0,
            last_edited_at TEXT NOT NULL DEFAULT '',
            audio_language TEXT NOT NULL DEFAULT '',
            subtitle_languages TEXT NOT NULL DEFAULT '',
            source_entry_id INTEGER,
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
        CREATE TABLE IF NOT EXISTS entry_numbering (name TEXT PRIMARY KEY, next_value INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS people (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL UNIQUE,
            real_name TEXT NOT NULL DEFAULT '',
            birthday TEXT NOT NULL DEFAULT '',
            birthplace TEXT NOT NULL DEFAULT '',
            bio TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS person_former_names (
            person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(person_id, name));
        CREATE TABLE IF NOT EXISTS person_images (
            person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
            asset TEXT NOT NULL,
            kind TEXT NOT NULL CHECK(kind IN ('avatar','photo')),
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(person_id, asset, kind));
        CREATE INDEX IF NOT EXISTS idx_person_images_person ON person_images(person_id);
        CREATE TABLE IF NOT EXISTS categories (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL UNIQUE,
            description TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS series (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL UNIQUE,
            description TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS publishers (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            name TEXT NOT NULL UNIQUE,
            description TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS entry_people (
            entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
            person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
            role TEXT NOT NULL CHECK(role IN ('actor','director')),
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(entry_id, person_id, role));
        CREATE TABLE IF NOT EXISTS entry_categories (
            entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
            category_id INTEGER NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(entry_id, category_id));
        CREATE TABLE IF NOT EXISTS entry_images (
            entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
            asset TEXT NOT NULL,
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(entry_id, asset));
        CREATE TABLE IF NOT EXISTS entry_file_paths (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            first_seen_at TEXT NOT NULL DEFAULT '',
            last_seen_at TEXT NOT NULL DEFAULT '',
            is_current INTEGER NOT NULL DEFAULT 0,
            UNIQUE(entry_id, path));
        CREATE TABLE IF NOT EXISTS activities (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            kind TEXT NOT NULL,
            entry_id INTEGER REFERENCES entries(id) ON DELETE SET NULL,
            summary TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS idx_activities_created ON activities(id DESC);
        """ + CreateRelationTablesSql;

    private const string CreateIndexesSql = """
        CREATE INDEX IF NOT EXISTS idx_entries_code ON entries(code);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_entries_code ON entries(code) WHERE code <> '';
        CREATE INDEX IF NOT EXISTS idx_entries_fingerprint ON entries(fingerprint);
        CREATE INDEX IF NOT EXISTS idx_entries_file_path ON entries(file_path);
        CREATE INDEX IF NOT EXISTS idx_entries_duration ON entries(duration);
        CREATE INDEX IF NOT EXISTS idx_entries_size ON entries(width, height);
        CREATE INDEX IF NOT EXISTS idx_entries_file_status ON entries(file_status);
        CREATE INDEX IF NOT EXISTS idx_entries_series ON entries(series_id);
        CREATE INDEX IF NOT EXISTS idx_entries_publisher ON entries(publisher_id);
        CREATE INDEX IF NOT EXISTS idx_entries_rating ON entries(rating);
        CREATE INDEX IF NOT EXISTS idx_people_name ON people(name);
        CREATE INDEX IF NOT EXISTS idx_categories_name ON categories(name);
        CREATE INDEX IF NOT EXISTS idx_series_name ON series(name);
        CREATE INDEX IF NOT EXISTS idx_publishers_name ON publishers(name);
        CREATE INDEX IF NOT EXISTS idx_entry_people_person ON entry_people(person_id);
        CREATE INDEX IF NOT EXISTS idx_entry_categories_category ON entry_categories(category_id);
        CREATE INDEX IF NOT EXISTS idx_entry_images_entry ON entry_images(entry_id);
        CREATE INDEX IF NOT EXISTS idx_entry_file_paths_entry ON entry_file_paths(entry_id);
        """ + RelationIndexesSql;

    private const string CreateFtsSql = """
        CREATE VIRTUAL TABLE IF NOT EXISTS entries_fts USING fts5(
            code, title, title_zh, people, categories, series, publisher, notes, content, tokenize='unicode61');
        """;

    private static readonly (string Column, string Definition)[] EntrySchemaColumns =
    [
        ("title_zh", "TEXT NOT NULL DEFAULT ''"),
        ("rating", "INTEGER"),
        ("series_id", "INTEGER"),
        ("publisher_id", "INTEGER"),
        ("release_date", "TEXT NOT NULL DEFAULT ''"),
        ("magnet", "TEXT NOT NULL DEFAULT ''"),
        ("subtitle_mode", "TEXT NOT NULL DEFAULT 'auto'"),
        ("subtitle_auto", "INTEGER NOT NULL DEFAULT 0"),
        ("watched", "INTEGER NOT NULL DEFAULT 0"),
        ("last_watched_at", "TEXT NOT NULL DEFAULT ''"),
        ("watch_count", "INTEGER NOT NULL DEFAULT 0"),
        ("favorite", "INTEGER NOT NULL DEFAULT 0"),
        ("notes", "TEXT NOT NULL DEFAULT ''"),
        ("content", "TEXT NOT NULL DEFAULT ''"),
        ("watch_progress", "REAL NOT NULL DEFAULT 0"),
        ("last_edited_at", "TEXT NOT NULL DEFAULT ''"),
        ("audio_language", "TEXT NOT NULL DEFAULT ''"),
        ("subtitle_languages", "TEXT NOT NULL DEFAULT ''"),
        ("source_entry_id", "INTEGER"),
        ("original_file_name", "TEXT NOT NULL DEFAULT ''"),
        ("placeholder_no", "INTEGER NOT NULL DEFAULT 0"),
        ("title_is_placeholder", "INTEGER NOT NULL DEFAULT 0"),
    ];

    private static void EnsureEntryColumns(SqliteConnection conn, SqliteTransaction tx)
    {
        foreach (var (col, def) in EntrySchemaColumns)
            EnsureColumn(conn, tx, "entries", col, def);
        EnsureColumn(conn, tx, "categories", "description", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, tx, "categories", "slug", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, tx, "categories", "merged_into_id", "INTEGER");
        EnsureColumn(conn, tx, "categories", "created_at", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, tx, "categories", "updated_at", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(conn, tx, "entry_people", "name_usage_id", "INTEGER");
    }

    private static void EnsureColumn(SqliteConnection conn, SqliteTransaction? tx, string table, string column, string definition)
    {
        using var check = Cmd(conn, tx, $"PRAGMA table_info({table})");
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return;
        ExecTx(conn, tx, $"ALTER TABLE {table} ADD COLUMN {column} {definition}");
    }

    private static bool HasColumn(SqliteConnection conn, SqliteTransaction tx, string table, string column)
    {
        using var check = Cmd(conn, tx, $"PRAGMA table_info({table})");
        using var reader = check.ExecuteReader();
        while (reader.Read())
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>旧库（schema v1/v2）升级：人员表合并演员/导演角色为统一人员并重建角色关联，重建扩展 FTS。</summary>
    private static void MigrateLegacySchema(SqliteConnection conn, SqliteTransaction tx)
    {
        if (HasColumn(conn, tx, "people", "role"))
        {
            ExecTx(conn, tx, """
                DROP TABLE IF EXISTS people_new;
                DROP TABLE IF EXISTS entry_people_new;
                CREATE TABLE people_new (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL UNIQUE,
                    real_name TEXT NOT NULL DEFAULT '',
                    birthday TEXT NOT NULL DEFAULT '',
                    birthplace TEXT NOT NULL DEFAULT '',
                    bio TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL DEFAULT '',
                    updated_at TEXT NOT NULL DEFAULT '');
                CREATE TABLE entry_people_new (
                    entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
                    person_id INTEGER NOT NULL REFERENCES people_new(id) ON DELETE CASCADE,
                    role TEXT NOT NULL CHECK(role IN ('actor','director')),
                    position INTEGER NOT NULL DEFAULT 0,
                    name_usage_id INTEGER,
                    PRIMARY KEY(entry_id, person_id, role));
                INSERT OR IGNORE INTO people_new(name) SELECT DISTINCT name FROM people;
                INSERT OR REPLACE INTO entry_people_new(entry_id, person_id, role, position)
                    SELECT ep.entry_id, pn.id, p.role, ep.position
                    FROM entry_people ep
                    JOIN people p ON p.id = ep.person_id
                    JOIN people_new pn ON pn.name = p.name;
                DROP TABLE entry_people;
                DROP TABLE people;
                ALTER TABLE people_new RENAME TO people;
                ALTER TABLE entry_people_new RENAME TO entry_people;
                """);
        }
        ExecTx(conn, tx, "DROP TABLE IF EXISTS entries_fts;");
    }

    private static void RebuildFts(SqliteConnection conn, SqliteTransaction tx)
    {
        ExecTx(conn, tx, CreateFtsSql);
        var ids = new List<long>();
        using (var q = Cmd(conn, tx, "SELECT id FROM entries"))
        using (var r = q.ExecuteReader())
        {
            while (r.Read())
                ids.Add(r.GetInt64(0));
        }
        foreach (long id in ids)
            SyncFts(conn, tx, id);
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

    /// <summary>新建条目时的扩展字段默认值（评分/系列/出版商/磁力/看过等为空，字幕策略为自动）。</summary>
    private static (string Name, object Value)[] DefaultMetadataParams() =>
    [
        ("$titleZh", ""),
        ("$rating", DBNull.Value),
        ("$seriesId", DBNull.Value),
        ("$publisherId", DBNull.Value),
        ("$releaseDate", ""),
        ("$magnet", ""),
        ("$subtitleMode", SubtitleModeAuto),
        ("$watched", 0),
        ("$lastWatchedAt", ""),
        ("$watchCount", 0),
        ("$notes", ""),
        ("$content", ""),
        ("$watchProgress", 0.0),
        ("$lastEditedAt", ""),
        ("$sourceEntryId", DBNull.Value),
    ];

    /// <summary>兼容旧调用的手工新建：只填编号/标题/人员/类别，其余扩展字段走 EntryMetadata 默认值。</summary>
    internal LibraryEntry CreateManual(string? code, string? title,
        IEnumerable<string>? actors, IEnumerable<string>? directors, IEnumerable<string>? categories)
        => CreateManual(new EntryMetadata
        {
            Code = code ?? "",
            Title = title ?? "",
            Actors = NormalizeNames(actors),
            Directors = NormalizeNames(directors),
            Categories = NormalizeNames(categories),
        });

    /// <summary>按完整元数据手工新建条目（无原片、状态待关联）：单事务写入全部字段与人员/类别/关系，标题留空写占位标题。</summary>
    internal LibraryEntry CreateManual(EntryMetadata meta)
    {
        if (!MetadataModule.TryNormalize(meta, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors))
            throw new InvalidOperationException(errors.Count > 0 ? errors[0].Message : "元数据校验失败");
        string code = normalized.Code;
        string title = normalized.Title;
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        ThrowIfCodeExists(conn, tx, code);
        long placeholderNo = title.Length == 0 ? NextPlaceholderNo(conn, tx) : 0;
        if (placeholderNo > 0) title = PlaceholderTitle.Format(placeholderNo);
        long? seriesId = EnsureNamedEntity(conn, tx, "series", normalized.Series);
        long? publisherId = EnsureNamedEntity(conn, tx, "publishers", normalized.Publisher);
        using var ins = Cmd(conn, tx, InsertEntrySql, [
            // FileParams 会带出空的音轨/字幕语言占位，这里换成用户填写的值，避免同名参数重复
            .. FileParams(null, "", "", StatusPending, "").Where(p => p.Name is not ("$audioLang" or "$subLangs")),
            ("$code", code),
            ("$title", title),
            ("$titleZh", normalized.TitleZh),
            ("$rating", normalized.Rating is int rating ? rating : DBNull.Value),
            ("$seriesId", seriesId is long sid ? sid : DBNull.Value),
            ("$publisherId", publisherId is long pid ? pid : DBNull.Value),
            ("$releaseDate", normalized.ReleaseDate),
            ("$magnet", normalized.Magnet),
            ("$subtitleMode", normalized.SubtitleMode),
            ("$watched", normalized.Watched ? 1 : 0),
            ("$lastWatchedAt", ""),
            ("$watchCount", 0),
            ("$notes", normalized.Notes),
            ("$content", normalized.Content),
            ("$sourceEntryId", DBNull.Value),
            ("$watchProgress", 0.0),
            ("$lastEditedAt", ""),
            ("$audioLang", normalized.AudioLanguage),
            ("$subLangs", normalized.SubtitleLanguages),
            ("$placeholderNo", placeholderNo),
            ("$isPlaceholder", placeholderNo > 0 ? 1 : 0),
            ("$created", now),
            ("$updated", now),
        ]);
        long id = (long)ins.ExecuteScalar()!;
        SyncAll(conn, tx, id, normalized.Actors, normalized.Directors, normalized.Categories);
        ApplyRelationMetadata(conn, tx, id, normalized);
        CleanupOrphans(conn, tx);
        AddActivity(conn, tx, ActivityIngest, id, $"入库：{DisplayTitle(title, code)}");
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
            RecordEntryFilePath(conn, tx, eid, path, now);
            return (eid, false);
        }
        // 文件名乱码/无意义时不猜标题：写占位标题，原文件名仍单独保留。
        long placeholderNo = TitleQuality.LooksGarbled(path) ? NextPlaceholderNo(conn, tx) : 0;
        string title = placeholderNo > 0 ? PlaceholderTitle.Format(placeholderNo) : "";
        using var ins = Cmd(conn, tx, InsertEntrySql, [
            .. FileParams(info, path, fingerprint, StatusOnline, mtime),
            .. DefaultMetadataParams(),
            ("$code", ""),
            ("$title", title),
            ("$placeholderNo", placeholderNo),
            ("$isPlaceholder", placeholderNo > 0 ? 1 : 0),
            ("$created", now),
            ("$updated", now),
        ]);
        long id = (long)ins.ExecuteScalar()!;
        RecordEntryFilePath(conn, tx, id, path, now);
        SyncFts(conn, tx, id);
        AddActivity(conn, tx, ActivityIngest, id, $"入库：{DisplayTitle(title, Path.GetFileName(path))}");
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
            ("$subAuto", info?.HasAnySubtitles == true ? 1 : 0),
            ("$audioLang", info?.Audio?.Language ?? ""),
            ("$subLangs", string.Join(",", info?.SubtitleLanguages ?? [])),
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

    /// <summary>兼容旧调用的元数据保存：只改编号/标题/演员/导演/类别，其余扩展字段保持原值。</summary>
    public void UpdateMetadata(long id, string? code, string? title,
        IEnumerable<string>? actors, IEnumerable<string>? directors, IEnumerable<string>? categories)
    {
        var existing = GetById(id) ?? throw new InvalidOperationException("条目不存在或已被删除");
        var meta = EntryMetadata.FromEntry(existing);
        meta.Code = code ?? "";
        meta.Title = title ?? "";
        meta.Actors = NormalizeNames(actors);
        meta.Directors = NormalizeNames(directors);
        meta.Categories = NormalizeNames(categories);
        UpdateMetadata(id, meta);
    }

    /// <summary>保存完整元数据（扩展字段 + 人员/类别/系列/出版商关联），同步 FTS 并记录编辑活动。</summary>
    public void UpdateMetadata(long id, EntryMetadata meta)
    {
        if (!MetadataModule.TryNormalize(meta, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors))
            throw new InvalidOperationException(errors.Count > 0 ? errors[0].Message : "元数据校验失败");
        string code = normalized.Code;
        string title = normalized.Title;
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM entries WHERE id=$id", ("$id", id)) == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
        ThrowIfCodeExists(conn, tx, code, id);
        long? seriesId = EnsureNamedEntity(conn, tx, "series", normalized.Series);
        long? publisherId = EnsureNamedEntity(conn, tx, "publishers", normalized.Publisher);
        long placeholderNo = ScalarLong(conn, tx, "SELECT placeholder_no FROM entries WHERE id=$id", ("$id", id)) ?? 0;
        bool titleIsPlaceholder = placeholderNo > 0 && title == PlaceholderTitle.Format(placeholderNo);
        try
        {
            ExecTx(conn, tx,
                "UPDATE entries SET code=$code, title=$title, title_zh=$titleZh, rating=$rating, " +
                "series_id=$seriesId, publisher_id=$publisherId, release_date=$releaseDate, magnet=$magnet, " +
                "subtitle_mode=$subtitleMode, watched=$watched, notes=$notes, content=$content, " +
                "audio_language=$audioLang, subtitle_languages=$subLangs, " +
                "title_is_placeholder=$titleIsPlaceholder, " +
                "updated_at=$now WHERE id=$id",
                ("$code", code), ("$title", title), ("$titleZh", normalized.TitleZh),
                ("$rating", normalized.Rating is int r ? r : DBNull.Value),
                ("$seriesId", seriesId is long sid ? sid : DBNull.Value),
                ("$publisherId", publisherId is long pid ? pid : DBNull.Value),
                ("$releaseDate", normalized.ReleaseDate), ("$magnet", normalized.Magnet), ("$subtitleMode", normalized.SubtitleMode),
                ("$watched", normalized.Watched ? 1 : 0), ("$notes", normalized.Notes), ("$content", normalized.Content),
                ("$audioLang", normalized.AudioLanguage), ("$subLangs", normalized.SubtitleLanguages),
                ("$titleIsPlaceholder", titleIsPlaceholder ? 1 : 0),
                ("$now", now), ("$id", id));
            SyncAll(conn, tx, id, normalized.Actors, normalized.Directors, normalized.Categories);
            ApplyRelationMetadata(conn, tx, id, normalized);
            CleanupOrphans(conn, tx);
            AddActivity(conn, tx, ActivityEdit, id, $"编辑元数据：{DisplayTitle(title, code)}");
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

    private static string DisplayTitle(string? title, string? fallback)
        => !string.IsNullOrWhiteSpace(title) ? title!.Trim() : (fallback ?? "").Trim();

    private static long? EnsureNamedEntity(SqliteConnection conn, SqliteTransaction tx, string table, string name)
    {
        if (name.Length == 0) return null;
        ExecTx(conn, tx, $"INSERT OR IGNORE INTO {table}(name) VALUES($name)", ("$name", name));
        return ScalarLong(conn, tx, $"SELECT id FROM {table} WHERE name=$name LIMIT 1", ("$name", name));
    }

    private static void AddActivity(SqliteConnection conn, SqliteTransaction tx, string kind, long? entryId, string summary)
    {
        ExecTx(conn, tx,
            "INSERT INTO activities(kind, entry_id, summary, created_at) VALUES($kind, $entryId, $summary, $now); " +
            "DELETE FROM activities WHERE id NOT IN (SELECT id FROM activities ORDER BY id DESC LIMIT $max);",
            ("$kind", kind), ("$entryId", entryId is long id ? id : DBNull.Value), ("$summary", summary),
            ("$now", NowIso()), ("$max", MaxActivities));
    }

    /// <summary>记录一条媒体库活动（主页最近活动展示；总量超出后删除最旧）。</summary>
    public void RecordActivity(string kind, long? entryId, string summary)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        AddActivity(conn, tx, string.IsNullOrWhiteSpace(kind) ? ActivityEdit : kind.Trim(), entryId, summary ?? "");
        tx.Commit();
    }

    /// <summary>记录一次观看：累加次数、更新最近观看时间并标记已看。</summary>
    public void RecordWatch(long id)
    {
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        string title = "";
        using (var q = Cmd(conn, tx, "SELECT title, code FROM entries WHERE id=$id LIMIT 1", ("$id", id)))
        using (var r = q.ExecuteReader())
        {
            if (r.Read())
                title = DisplayTitle(r.GetString(0), r.GetString(1));
            else
                throw new InvalidOperationException("条目不存在或已被删除");
        }
        ExecTx(conn, tx,
            "UPDATE entries SET watched=1, last_watched_at=$now, watch_count=watch_count+1 WHERE id=$id",
            ("$now", now), ("$id", id));
        AddActivity(conn, tx, ActivityWatch, id, $"观看：{title}");
        tx.Commit();
    }

    /// <summary>记录上次观看位置（秒）：负值/NaN 归零，超过时长按时长截断；不改变观看次数与已看标记。</summary>
    public void RecordWatchProgress(long id, double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) seconds = 0;
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        int affected = ExecTx(conn, tx,
            "UPDATE entries SET watch_progress=MIN($sec, CASE WHEN duration > 0 THEN duration ELSE $sec END) WHERE id=$id",
            ("$sec", seconds), ("$id", id));
        if (affected == 0) throw new InvalidOperationException("条目不存在或已被删除");
        tx.Commit();
    }

    /// <summary>记录最近一次从该条目导出剪辑结果的时间（仅更新时间戳，不改排序用的 updated_at）。</summary>
    public void TouchLastEdited(long id)
    {
        using var conn = Open();
        int affected = ExecTx(conn, null, "UPDATE entries SET last_edited_at=$now WHERE id=$id", ("$now", NowIso()), ("$id", id));
        if (affected == 0) throw new InvalidOperationException("条目不存在或已被删除");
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
        RecordEntryFilePath(conn, tx, id, path, now);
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
            "WHERE ep.entry_id = e.id AND ep.role = '{0}' AND p.name LIKE {p} ESCAPE '\\')";
        const string CategoryTpl =
            "EXISTS (SELECT 1 FROM entry_categories ec JOIN categories c ON c.id = ec.category_id " +
            "WHERE ec.entry_id = e.id AND c.name LIKE {p} ESCAPE '\\')";
        const string SeriesTpl =
            "EXISTS (SELECT 1 FROM series s WHERE s.id = e.series_id AND s.name LIKE {p} ESCAPE '\\')";
        const string PublisherTpl =
            "EXISTS (SELECT 1 FROM publishers s WHERE s.id = e.publisher_id AND s.name LIKE {p} ESCAPE '\\')";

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
                $"e.title_zh LIKE {likeName} ESCAPE '\\'",
                $"e.notes LIKE {likeName} ESCAPE '\\'",
                $"e.content LIKE {likeName} ESCAPE '\\'",
                PersonNameTpl.Replace("{p}", likeName),
                CategoryTpl.Replace("{p}", likeName),
                SeriesTpl.Replace("{p}", likeName),
                PublisherTpl.Replace("{p}", likeName),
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
        if (AddLike(query.Series) is { Length: > 0 } seriesName)
            where.Add(SeriesTpl.Replace("{p}", seriesName));
        if (AddLike(query.Publisher) is { Length: > 0 } publisherName)
            where.Add(PublisherTpl.Replace("{p}", publisherName));
        if (query.PersonId is long personId)
        {
            ps.Add(("$personId", personId));
            string roleClause = (query.PersonRole ?? "").Trim().ToLowerInvariant() is var role && role.Length > 0
                ? " AND ep.role = $personRole"
                : "";
            if (roleClause.Length > 0) ps.Add(("$personRole", role));
            where.Add("EXISTS (SELECT 1 FROM entry_people ep WHERE ep.entry_id = e.id AND ep.person_id = $personId" + roleClause + ")");
        }
        if (query.CategoryId is long categoryId) AddParam("$categoryId", categoryId,
            "EXISTS (SELECT 1 FROM entry_categories ec WHERE ec.entry_id = e.id AND ec.category_id = $categoryId)");
        if (query.SeriesId is long seriesId) AddParam("$seriesId", seriesId, "e.series_id = $seriesId");
        if (query.PublisherId is long publisherId) AddParam("$publisherId", publisherId, "e.publisher_id = $publisherId");
        if (query.Watched is bool watched) AddParam("$watched", watched ? 1 : 0, "e.watched = $watched");
        if (query.Rating is int exactRating) AddParam("$rating", exactRating, "e.rating = $rating");
        if (query.HasRating == true) where.Add("e.rating IS NOT NULL");
        if (query.HasSubtitles is bool hasSubtitles)
            where.Add(hasSubtitles
                ? $"(e.subtitle_mode = '{SubtitleModeYes}' OR (e.subtitle_mode <> '{SubtitleModeNo}' AND e.subtitle_auto <> 0))"
                : $"(e.subtitle_mode = '{SubtitleModeNo}' OR (e.subtitle_mode <> '{SubtitleModeYes}' AND e.subtitle_auto = 0))");
        if (query.SourceEntryId is long sourceEntryId) AddParam("$sourceEntryId", sourceEntryId, "e.source_entry_id = $sourceEntryId");
        if (query.ContentGroupId is long contentGroupId) AddParam("$contentGroupId", contentGroupId,
            "EXISTS (SELECT 1 FROM content_group_members gm WHERE gm.entry_id = e.id AND gm.group_id = $contentGroupId)");
        if (query.MinDuration is double minDur) AddParam("$minDur", minDur, "e.duration >= $minDur");
        if (query.MaxDuration is double maxDur) AddParam("$maxDur", maxDur, "e.duration <= $maxDur");

        if (FilterCatalog.Find(FilterCatalog.Resolutions, query.Resolution) is { } resolution
            && resolution.WhereClause.Length > 0)
            where.Add(resolution.WhereClause);
        string videoCodec = (query.VideoCodec ?? "").Trim().ToLowerInvariant();
        if (videoCodec.Length > 0) AddParam("$vcodec", videoCodec, "LOWER(e.video_codec) = $vcodec");
        string audioCodec = (query.AudioCodec ?? "").Trim().ToLowerInvariant();
        if (audioCodec == "none") where.Add("e.audio_codec = ''");
        else if (audioCodec.Length > 0) AddParam("$acodec", audioCodec, "LOWER(e.audio_codec) = $acodec");
        string fileStatus = (query.FileStatus ?? "").Trim().ToLowerInvariant();
        if (fileStatus.Length > 0) AddParam("$status", fileStatus, "e.file_status = $status");
        if (FilterCatalog.EntryFlagClause(query.EntryFlag) is { Length: > 0 } flagClause)
            where.Add(flagClause);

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
        string now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        int affected = ExecTx(conn, tx,
            "UPDATE entries SET file_path=$path, file_status='online', file_mtime_utc=$mtime, updated_at=$now WHERE id=$id",
            ("$path", newPath),
            ("$mtime", File.GetLastWriteTimeUtc(newPath).ToString("o")),
            ("$now", now),
            ("$id", id));
        if (affected == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
        RecordEntryFilePath(conn, tx, id, newPath, now);
        tx.Commit();
    }

    /// <summary>记录条目的文件位置：旧记录降为历史，同路径只刷新最近见到时间；空路径忽略（占位条目）。</summary>
    private static void RecordEntryFilePath(SqliteConnection conn, SqliteTransaction tx, long entryId, string path, string now)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        ExecTx(conn, tx, "UPDATE entry_file_paths SET is_current=0 WHERE entry_id=$id AND is_current<>0", ("$id", entryId));
        ExecTx(conn, tx, """
            INSERT INTO entry_file_paths(entry_id, path, first_seen_at, last_seen_at, is_current)
            VALUES($id, $path, $now, $now, 1)
            ON CONFLICT(entry_id, path) DO UPDATE SET last_seen_at=$now, is_current=1
            """, ("$id", entryId), ("$path", path), ("$now", now));
    }

    public BackupApplyResult ApplyImport(IReadOnlyList<LibraryEntry> incoming, bool replace,
        IReadOnlyList<PersonImportRecord>? people = null,
        IReadOnlyList<NamedEntityImportRecord>? series = null,
        IReadOnlyList<NamedEntityImportRecord>? publishers = null,
        IReadOnlyList<NamedEntityImportRecord>? categoryDetails = null)
        => ApplyImport(incoming, replace, people, series, publishers, categoryDetails, null, null, null);

    public BackupApplyResult ApplyImport(IReadOnlyList<LibraryEntry> incoming, bool replace,
        IReadOnlyList<PersonImportRecord>? people,
        IReadOnlyList<NamedEntityImportRecord>? series,
        IReadOnlyList<NamedEntityImportRecord>? publishers,
        IReadOnlyList<NamedEntityImportRecord>? categoryDetails,
        IReadOnlyList<ContentGroupImportRecord>? contentGroups,
        IReadOnlyList<SegmentMatchImportRecord>? segmentMatches,
        IReadOnlyList<SocialPlatformRecord>? socialPlatforms)
    {
        var apply = ImportEntries(incoming, replace, people, series, publishers, categoryDetails, contentGroups, segmentMatches, socialPlatforms);
        RefreshFileStatuses();
        apply.MissingCount = CountMissing();
        apply.MissingCreatedIds = GetMissingEntries(apply.CreatedIds).Select(e => e.Id).ToList();
        return apply;
    }

    internal BackupApplyResult ImportEntries(IReadOnlyList<LibraryEntry> incoming, bool replace,
        IReadOnlyList<PersonImportRecord>? people = null,
        IReadOnlyList<NamedEntityImportRecord>? seriesDetails = null,
        IReadOnlyList<NamedEntityImportRecord>? publisherDetails = null,
        IReadOnlyList<NamedEntityImportRecord>? categoryDetails = null)
        => ImportEntries(incoming, replace, people, seriesDetails, publisherDetails, categoryDetails, null, null, null);

    internal BackupApplyResult ImportEntries(IReadOnlyList<LibraryEntry> incoming, bool replace,
        IReadOnlyList<PersonImportRecord>? people,
        IReadOnlyList<NamedEntityImportRecord>? seriesDetails,
        IReadOnlyList<NamedEntityImportRecord>? publisherDetails,
        IReadOnlyList<NamedEntityImportRecord>? categoryDetails,
        IReadOnlyList<ContentGroupImportRecord>? contentGroups,
        IReadOnlyList<SegmentMatchImportRecord>? segmentMatches,
        IReadOnlyList<SocialPlatformRecord>? socialPlatforms)
    {
        var result = new BackupApplyResult();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (replace)
        {
            result.ReplacedCleared = Convert.ToInt32(Scalar(conn, tx, "SELECT COUNT(*) FROM entries"), CultureInfo.InvariantCulture);
            ExecTx(conn, tx,
                "DELETE FROM entries_fts; DELETE FROM entry_images; DELETE FROM entry_file_paths; DELETE FROM entry_categories; DELETE FROM entry_people; " +
                "DELETE FROM content_group_members; DELETE FROM content_groups; DELETE FROM entry_segment_matches; " +
                "DELETE FROM entries; DELETE FROM person_images; DELETE FROM person_former_names; DELETE FROM person_name_usages; " +
                "DELETE FROM person_social_accounts; DELETE FROM people; DELETE FROM category_aliases; " +
                "DELETE FROM categories; DELETE FROM series; DELETE FROM publishers; DELETE FROM activities;");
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
        var keyToId = new Dictionary<string, long>(StringComparer.Ordinal);
        void MapKey(LibraryEntry src, long id)
        {
            string key = string.IsNullOrWhiteSpace(src.ImportKey) ? src.Code : src.ImportKey;
            if (key.Length > 0) keyToId[key] = id;
        }
        foreach (var src in incoming)
        {
            var (code, title, fp) = ((src.Code ?? "").Trim(), (src.Title ?? "").Trim(), src.Fingerprint ?? "");
            long? match = null;
            if (code.Length > 0 && byCode.TryGetValue(code, out var idByCode)) match = idByCode;
            else if (fp.Length > 0 && byFp.TryGetValue(fp, out var idByFp)) match = idByFp;
            EntryMetadata incomingMeta = MetadataModule.NormalizeForImport(src, out IReadOnlyList<MetadataImportWarning> importWarnings);
            foreach (MetadataImportWarning warning in importWarnings) result.Warnings.Add(warning);
            long? incomingSeries = EnsureNamedEntity(conn, tx, "series", incomingMeta.Series);
            long? incomingPublisher = EnsureNamedEntity(conn, tx, "publishers", incomingMeta.Publisher);
            int? incomingRating = incomingMeta.Rating;
            string incomingRelease = incomingMeta.ReleaseDate;
            string incomingSubtitleMode = incomingMeta.SubtitleMode;
            string incomingMagnet = incomingMeta.Magnet;
            string incomingNotes = incomingMeta.Notes;
            if (match is long eid)
            {
                var meta = ReadMetaTx(conn, tx, eid);
                string mergedCode = meta.Code.Length == 0 && code.Length > 0 && (!byCode.TryGetValue(code, out var other) || other == eid)
                    ? code
                    : meta.Code;
                string mergedTitle = meta.Title.Length > 0 ? meta.Title : title;
                ExecTx(conn, tx,
                    "UPDATE entries SET code=$code, title=$title, " +
                    "title_zh=CASE WHEN title_zh <> '' THEN title_zh ELSE $titleZh END, " +
                    "rating=COALESCE(rating, $rating), " +
                    "series_id=COALESCE(series_id, $seriesId), publisher_id=COALESCE(publisher_id, $publisherId), " +
                    "release_date=CASE WHEN release_date <> '' THEN release_date ELSE $releaseDate END, " +
                    "magnet=CASE WHEN magnet <> '' THEN magnet ELSE $magnet END, " +
                    "subtitle_mode=CASE WHEN subtitle_mode <> 'auto' THEN subtitle_mode ELSE $subtitleMode END, " +
                    "subtitle_auto=CASE WHEN subtitle_auto <> 0 THEN subtitle_auto ELSE $subAuto END, " +
                    "watched=CASE WHEN watched <> 0 OR $watched <> 0 THEN 1 ELSE 0 END, " +
                    "last_watched_at=CASE WHEN last_watched_at <> '' THEN last_watched_at ELSE $lastWatchedAt END, " +
                    "watch_count=MAX(watch_count, $watchCount), " +
                    "notes=CASE WHEN notes <> '' THEN notes ELSE $notes END, " +
                    "content=CASE WHEN content <> '' THEN content ELSE $content END, " +
                    "watch_progress=CASE WHEN watch_progress > 0 THEN watch_progress ELSE $watchProgress END, " +
                    "last_edited_at=CASE WHEN last_edited_at <> '' THEN last_edited_at ELSE $lastEditedAt END, " +
                    "audio_language=CASE WHEN audio_language <> '' THEN audio_language ELSE $audioLang END, " +
                    "subtitle_languages=CASE WHEN subtitle_languages <> '' THEN subtitle_languages ELSE $subLangs END, " +
                    "updated_at=$now WHERE id=$id",
                    ("$code", mergedCode), ("$title", mergedTitle), ("$titleZh", incomingMeta.TitleZh),
                    ("$rating", incomingRating is int r ? r : DBNull.Value),
                    ("$seriesId", incomingSeries is long sid ? sid : DBNull.Value),
                    ("$publisherId", incomingPublisher is long pid ? pid : DBNull.Value),
                    ("$releaseDate", incomingRelease), ("$magnet", incomingMagnet), ("$subtitleMode", incomingSubtitleMode),
                    ("$subAuto", src.SubtitleAutoDetected ? 1 : 0), ("$watched", incomingMeta.Watched ? 1 : 0),
                    ("$lastWatchedAt", src.LastWatchedAt ?? ""), ("$watchCount", src.WatchCount),
                    ("$notes", incomingNotes), ("$content", incomingMeta.Content),
                    ("$watchProgress", src.WatchProgressSeconds), ("$lastEditedAt", src.LastEditedAt ?? ""),
                    ("$audioLang", incomingMeta.AudioLanguage),
                    ("$subLangs", incomingMeta.SubtitleLanguages),
                    ("$now", now), ("$id", eid));
                SyncAll(conn, tx, eid,
                    meta.Actors.Concat(incomingMeta.Actors),
                    meta.Directors.Concat(incomingMeta.Directors),
                    meta.Categories.Concat(incomingMeta.Categories));
                AttachEntryImages(conn, tx, eid, src.Images);
                if (mergedCode.Length > 0) byCode[mergedCode] = eid;
                if (fp.Length > 0) byFp[fp] = eid;
                result.Merged++;
                result.MergedIds.Add(eid);
                MapKey(src, eid);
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
                ("$titleZh", incomingMeta.TitleZh),
                ("$rating", incomingRating is int r2 ? r2 : DBNull.Value),
                ("$seriesId", incomingSeries is long sid2 ? sid2 : DBNull.Value),
                ("$publisherId", incomingPublisher is long pid2 ? pid2 : DBNull.Value),
                ("$releaseDate", incomingRelease),
                ("$magnet", incomingMagnet),
                ("$subtitleMode", incomingSubtitleMode),
                ("$subAuto", src.SubtitleAutoDetected ? 1 : 0),
                ("$watched", incomingMeta.Watched ? 1 : 0),
                ("$lastWatchedAt", src.LastWatchedAt ?? ""),
                ("$watchCount", src.WatchCount),
                ("$notes", incomingNotes),
                ("$content", incomingMeta.Content),
                ("$watchProgress", src.WatchProgressSeconds),
                ("$lastEditedAt", src.LastEditedAt ?? ""),
                ("$audioLang", incomingMeta.AudioLanguage),
                ("$subLangs", incomingMeta.SubtitleLanguages),
                ("$sourceEntryId", DBNull.Value),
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
            RecordEntryFilePath(conn, tx, newId, path, createdAt);
            foreach (string oldPath in src.PathHistory.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ExecTx(conn, tx,
                    "INSERT OR IGNORE INTO entry_file_paths(entry_id, path, first_seen_at, last_seen_at, is_current) " +
                    "VALUES($id, $path, $now, $now, 0)",
                    ("$id", newId), ("$path", oldPath), ("$now", createdAt));
            }
            SyncAll(conn, tx, newId, incomingMeta.Actors, incomingMeta.Directors, incomingMeta.Categories);
            AttachEntryImages(conn, tx, newId, src.Images);
            if (code.Length > 0) byCode[code] = newId;
            if (fp.Length > 0) byFp[fp] = newId;
            result.Created++;
            result.CreatedIds.Add(newId);
            MapKey(src, newId);
        }
        ImportPeopleDetails(conn, tx, people, replace);
        ApplyNamedDescriptions(conn, tx, "series", seriesDetails);
        ApplyNamedDescriptions(conn, tx, "publishers", publisherDetails);
        ApplyNamedDescriptions(conn, tx, "categories", categoryDetails);
        ImportSocialPlatforms(conn, tx, socialPlatforms);
        ImportContentGroups(conn, tx, contentGroups, keyToId);
        ImportSegmentMatches(conn, tx, segmentMatches, keyToId);
        CleanupOrphans(conn, tx);
        AddActivity(conn, tx, ActivityImport, null,
            $"导入备份：新增 {result.Created} 条，合并 {result.Merged} 条" + (replace ? $"，清空 {result.ReplacedCleared} 条" : ""));
        tx.Commit();
        return result;
    }

    private static void ApplyNamedDescriptions(SqliteConnection conn, SqliteTransaction tx, string table, IReadOnlyList<NamedEntityImportRecord>? details)
    {
        bool isCategory = string.Equals(table, "categories", StringComparison.Ordinal);
        foreach (var d in details ?? [])
        {
            string name = (d.Name ?? "").Trim();
            if (name.Length == 0) continue;
            if (isCategory)
            {
                long id = ResolveCategoryId(conn, tx, name);
                string slug = (d.Slug ?? "").Trim();
                if (slug.Length == 0) slug = UniqueCategorySlug(conn, tx, name, id);
                ExecTx(conn, tx,
                    "UPDATE categories SET description=CASE WHEN description='' THEN $description ELSE description END, " +
                    "slug=$slug, updated_at=$now WHERE id=$id",
                    ("$description", (d.Description ?? "").Trim()), ("$slug", slug), ("$now", NowIso()), ("$id", id));
                SetCategoryAliasesCore(conn, tx, id, name, d.Aliases ?? []);
                string merged = (d.MergedIntoName ?? "").Trim();
                if (merged.Length > 0 && !string.Equals(merged, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (ScalarLong(conn, tx, "SELECT id FROM categories WHERE name=$name COLLATE NOCASE LIMIT 1", ("$name", merged)) is long mergeId)
                        ExecTx(conn, tx, "UPDATE categories SET merged_into_id=$mergeId WHERE id=$id", ("$mergeId", mergeId), ("$id", id));
                }
                continue;
            }
            ExecTx(conn, tx,
                $"INSERT OR IGNORE INTO {table}(name, description) VALUES($name, $description); " +
                $"UPDATE {table} SET description=$description WHERE name=$name AND description=''",
                ("$name", name), ("$description", (d.Description ?? "").Trim()));
        }
    }

    private static void ImportPeopleDetails(SqliteConnection conn, SqliteTransaction tx, IReadOnlyList<PersonImportRecord>? people, bool replace)
    {
        foreach (var record in people ?? [])
        {
            var person = record.Person;
            string name = (person?.Name ?? "").Trim();
            if (name.Length == 0) continue;
            long? id = ScalarLong(conn, tx, "SELECT id FROM people WHERE name=$name LIMIT 1", ("$name", name));
            string now = NowIso();
            if (id is null)
            {
                using var ins = Cmd(conn, tx,
                    "INSERT INTO people(name, real_name, birthday, birthplace, bio, created_at, updated_at) " +
                    "VALUES($name, $realName, $birthday, $birthplace, $bio, $now, $now); SELECT last_insert_rowid();",
                    ("$name", name), ("$realName", (person!.RealName ?? "").Trim()),
                    ("$birthday", (person.Birthday ?? "").Trim()), ("$birthplace", (person.Birthplace ?? "").Trim()),
                    ("$bio", (person.Bio ?? "").Trim()), ("$now", now));
                id = (long)ins.ExecuteScalar()!;
            }
            else if (!replace)
            {
                ExecTx(conn, tx,
                    "UPDATE people SET real_name=CASE WHEN real_name='' THEN $realName ELSE real_name END, " +
                    "birthday=CASE WHEN birthday='' THEN $birthday ELSE birthday END, " +
                    "birthplace=CASE WHEN birthplace='' THEN $birthplace ELSE birthplace END, " +
                    "bio=CASE WHEN bio='' THEN $bio ELSE bio END, updated_at=$now WHERE id=$id",
                    ("$realName", (person!.RealName ?? "").Trim()), ("$birthday", (person.Birthday ?? "").Trim()),
                    ("$birthplace", (person.Birthplace ?? "").Trim()), ("$bio", (person.Bio ?? "").Trim()),
                    ("$now", now), ("$id", id.Value));
            }
            else
            {
                ExecTx(conn, tx,
                    "UPDATE people SET real_name=$realName, birthday=$birthday, birthplace=$birthplace, bio=$bio, updated_at=$now WHERE id=$id",
                    ("$realName", (person!.RealName ?? "").Trim()), ("$birthday", (person.Birthday ?? "").Trim()),
                    ("$birthplace", (person.Birthplace ?? "").Trim()), ("$bio", (person.Bio ?? "").Trim()),
                    ("$now", now), ("$id", id.Value));
            }
            AddFormerNames(conn, tx, id.Value, person!.FormerNames, replace);
            ReplacePersonNameUsages(conn, tx, id.Value, person.NameUsages ?? []);
            ReplacePersonSocialAccounts(conn, tx, id.Value, person.SocialAccounts ?? []);
            AddPersonImageAsset(conn, tx, id.Value, person.AvatarAsset, "avatar");
            foreach (string asset in person.Photos ?? [])
                AttachPersonPhoto(conn, tx, id.Value, asset);
        }
    }

    private static void AddFormerNames(SqliteConnection conn, SqliteTransaction tx, long personId, IEnumerable<string>? names, bool replace)
    {
        var normalized = NormalizeNames(names);
        if (replace) ExecTx(conn, tx, "DELETE FROM person_former_names WHERE person_id=$id", ("$id", personId));
        for (int i = 0; i < normalized.Count; i++)
        {
            ExecTx(conn, tx,
                "INSERT OR IGNORE INTO person_former_names(person_id, name, position) VALUES($id, $name, $pos)",
                ("$id", personId), ("$name", normalized[i]), ("$pos", i));
        }
    }

    private static void AddPersonImageAsset(SqliteConnection conn, SqliteTransaction tx, long personId, string? asset, string kind)
    {
        if (!AssetStore.IsValidAssetName(asset)) return;
        ExecTx(conn, tx,
            "INSERT OR IGNORE INTO person_images(person_id, asset, kind, position) " +
            "SELECT $id, $asset, $kind, COALESCE((SELECT MAX(position) + 1 FROM person_images WHERE person_id=$id AND kind=$kind), 0) " +
            "WHERE (SELECT COUNT(*) FROM person_images WHERE person_id=$id AND kind=$kind) < $max",
            ("$id", personId), ("$asset", asset!), ("$kind", kind),
            ("$max", kind == "avatar" ? 1 : MaxPersonPhotos));
    }

    private static bool AttachPersonPhoto(SqliteConnection conn, SqliteTransaction tx, long personId, string? asset)
    {
        if (!AssetStore.IsValidAssetName(asset)) return false;
        int pos = Convert.ToInt32(Scalar(conn, tx,
            "SELECT COALESCE(MAX(position) + 1, 0) FROM person_images WHERE person_id=$id AND kind='photo'",
            ("$id", personId)), CultureInfo.InvariantCulture);
        int count = Convert.ToInt32(Scalar(conn, tx,
            "SELECT COUNT(*) FROM person_images WHERE person_id=$id AND kind='photo'", ("$id", personId)), CultureInfo.InvariantCulture);
        if (count >= MaxPersonPhotos) return false;
        int affected = ExecTx(conn, tx,
            "INSERT OR IGNORE INTO person_images(person_id, asset, kind, position) VALUES($id, $asset, 'photo', $pos)",
            ("$id", personId), ("$asset", asset!), ("$pos", pos));
        return affected > 0;
    }

    private static void AttachEntryImages(SqliteConnection conn, SqliteTransaction tx, long entryId, IEnumerable<string>? assets)
    {
        if (assets == null) return;
        int count = Convert.ToInt32(Scalar(conn, tx, "SELECT COUNT(*) FROM entry_images WHERE entry_id=$id", ("$id", entryId)), CultureInfo.InvariantCulture);
        int pos = Convert.ToInt32(Scalar(conn, tx, "SELECT COALESCE(MAX(position) + 1, 0) FROM entry_images WHERE entry_id=$id", ("$id", entryId)), CultureInfo.InvariantCulture);
        foreach (string asset in assets)
        {
            if (count >= MaxEntryImages) break;
            if (!AssetStore.IsValidAssetName(asset)) continue;
            int affected = ExecTx(conn, tx,
                "INSERT OR IGNORE INTO entry_images(entry_id, asset, position) VALUES($id, $asset, $pos)",
                ("$id", entryId), ("$asset", asset), ("$pos", pos));
            if (affected > 0)
            {
                count++;
                pos++;
            }
        }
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
        const string PersonSql = "SELECT p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id WHERE ep.entry_id=$id AND ep.role=$role ORDER BY ep.position";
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
        ExecTx(conn, tx, "DELETE FROM entry_people WHERE entry_id=$id AND role=$role", ("$id", entryId), ("$role", role));
        for (int i = 0; i < names.Count; i++)
            ExecTx(conn, tx, """
                INSERT OR IGNORE INTO people(name) VALUES($name);
                INSERT OR REPLACE INTO entry_people(entry_id, person_id, role, position) SELECT $id, id, $role, $pos FROM people WHERE name=$name;
                """, ("$name", names[i]), ("$role", role), ("$id", entryId), ("$pos", i));
    }

    private static void ReplaceCategories(SqliteConnection conn, SqliteTransaction tx, long entryId, List<string> names)
    {
        if (names.Count > MaxEntryCategories)
            throw new InvalidOperationException($"每个条目最多 {MaxEntryCategories} 个类别，当前 {names.Count} 个");
        ExecTx(conn, tx, "DELETE FROM entry_categories WHERE entry_id=$id", ("$id", entryId));
        for (int i = 0; i < names.Count; i++)
        {
            long categoryId = ResolveCategoryId(conn, tx, names[i]);
            ExecTx(conn, tx,
                "INSERT OR REPLACE INTO entry_categories(entry_id, category_id, position) VALUES($id, $cat, $pos)",
                ("$id", entryId), ("$cat", categoryId), ("$pos", i));
        }
    }

    private static void CleanupOrphans(SqliteConnection conn, SqliteTransaction tx)
        => ExecTx(conn, tx,
            "DELETE FROM people WHERE id NOT IN (SELECT person_id FROM entry_people) " +
            "AND id NOT IN (SELECT person_id FROM person_name_usages) " +
            "AND id NOT IN (SELECT person_id FROM person_social_accounts); " +
            "DELETE FROM series WHERE id NOT IN (SELECT series_id FROM entries WHERE series_id IS NOT NULL); " +
            "DELETE FROM publishers WHERE id NOT IN (SELECT publisher_id FROM entries WHERE publisher_id IS NOT NULL);");

    private static void SyncFts(SqliteConnection conn, SqliteTransaction tx, long entryId)
    {
        string code = "", title = "", titleZh = "", notes = "", content = "", series = "", publisher = "";
        using (var q = Cmd(conn, tx,
            "SELECT e.code, e.title, e.title_zh, e.notes, e.content, " +
            "COALESCE((SELECT s.name FROM series s WHERE s.id = e.series_id), ''), " +
            "COALESCE((SELECT p.name FROM publishers p WHERE p.id = e.publisher_id), '') " +
            "FROM entries e WHERE e.id=$id", ("$id", entryId)))
        using (var r = q.ExecuteReader())
        {
            if (r.Read())
            {
                code = r.GetString(0);
                title = r.GetString(1);
                titleZh = r.GetString(2);
                notes = r.GetString(3);
                content = r.GetString(4);
                series = r.GetString(5);
                publisher = r.GetString(6);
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
            "INSERT INTO entries_fts(rowid, code, title, title_zh, people, categories, series, publisher, notes, content) " +
            "VALUES($id, $code, $title, $titleZh, $people, $cats, $series, $publisher, $notes, $content);",
            ("$id", entryId), ("$code", code), ("$title", title), ("$titleZh", titleZh), ("$people", peopleText),
            ("$cats", catsText), ("$series", series), ("$publisher", publisher), ("$notes", notes), ("$content", content));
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
            int? NullableInt(string name)
            {
                int o = O(name);
                return r.IsDBNull(o) ? null : r.GetInt32(o);
            }
            long? NullableLong(string name)
            {
                int o = O(name);
                return r.IsDBNull(o) ? null : r.GetInt64(o);
            }
            list.Add(new LibraryEntry
            {
                Id = r.GetInt64(O("id")),
                Code = r.GetString(O("code")),
                Title = r.GetString(O("title")),
                TitleZh = r.GetString(O("title_zh")),
                Rating = NullableInt("rating"),
                SeriesId = NullableLong("series_id"),
                PublisherId = NullableLong("publisher_id"),
                ReleaseDate = r.GetString(O("release_date")),
                Magnet = r.GetString(O("magnet")),
                SubtitleMode = r.GetString(O("subtitle_mode")),
                SubtitleAutoDetected = r.GetInt32(O("subtitle_auto")) != 0,
                Watched = r.GetInt32(O("watched")) != 0,
                LastWatchedAt = r.GetString(O("last_watched_at")),
                WatchCount = r.GetInt32(O("watch_count")),
                Notes = r.GetString(O("notes")),
                Content = r.GetString(O("content")),
                WatchProgressSeconds = r.GetDouble(O("watch_progress")),
                LastEditedAt = r.GetString(O("last_edited_at")),
                AudioLanguage = r.GetString(O("audio_language")),
                SubtitleLanguages = r.GetString(O("subtitle_languages")),
                SourceEntryId = NullableLong("source_entry_id"),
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
        using (var cmd = Cmd(conn, null,
            "SELECT ep.entry_id, ep.role, p.id, p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id ORDER BY ep.entry_id, ep.position"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!map.TryGetValue(r.GetInt64(0), out var e)) continue;
                string role = r.GetString(1);
                long personId = r.GetInt64(2);
                string name = r.GetString(3);
                if (role == RoleActor)
                {
                    e.Actors.Add(name);
                    e.ActorIds.Add(personId);
                }
                else if (role == RoleDirector)
                {
                    e.Directors.Add(name);
                    e.DirectorIds.Add(personId);
                }
            }
        }
        using (var cmd = Cmd(conn, null,
            "SELECT ec.entry_id, c.id, c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id ORDER BY ec.entry_id, ec.position"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!map.TryGetValue(r.GetInt64(0), out var e)) continue;
                e.CategoryIds.Add(r.GetInt64(1));
                e.Categories.Add(r.GetString(2));
            }
        }
        var seriesNames = new Dictionary<long, string>();
        using (var cmd = Cmd(conn, null, "SELECT id, name FROM series"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                seriesNames[r.GetInt64(0)] = r.GetString(1);
        }
        var publisherNames = new Dictionary<long, string>();
        using (var cmd = Cmd(conn, null, "SELECT id, name FROM publishers"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                publisherNames[r.GetInt64(0)] = r.GetString(1);
        }
        foreach (var e in entries)
        {
            if (e.SeriesId is long sid && seriesNames.TryGetValue(sid, out var sname)) e.SeriesName = sname;
            if (e.PublisherId is long pid && publisherNames.TryGetValue(pid, out var pname)) e.PublisherName = pname;
        }
        using (var cmd = Cmd(conn, null, "SELECT entry_id, asset FROM entry_images ORDER BY entry_id, position, asset"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (map.TryGetValue(r.GetInt64(0), out var e))
                    e.Images.Add(r.GetString(1));
            }
        }
        using (var cmd = Cmd(conn, null,
            "SELECT entry_id, path FROM entry_file_paths WHERE is_current=0 ORDER BY entry_id, last_seen_at DESC, id DESC"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (map.TryGetValue(r.GetInt64(0), out var e))
                    e.PathHistory.Add(r.GetString(1));
            }
        }
        using (var cmd = Cmd(conn, null,
            "SELECT gm.entry_id, gm.group_id, other.id, other.code, other.title FROM content_group_members gm " +
            "JOIN content_group_members om ON om.group_id = gm.group_id AND om.entry_id <> gm.entry_id " +
            "JOIN entries other ON other.id = om.entry_id ORDER BY gm.entry_id, om.position"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!map.TryGetValue(r.GetInt64(0), out var e)) continue;
                e.ContentGroupId = r.GetInt64(1);
                e.ContentGroupCodes.Add(EntryRelationRef.Format(r.GetString(3), r.GetInt64(2)));
                e.ContentGroupMemberIds.Add(r.GetInt64(2));
                e.ContentGroupMemberTitles.Add(r.GetString(4));
            }
        }
        using (var cmd = Cmd(conn, null,
            "SELECT sm.entry_id, sm.id, sm.related_entry_id, e.code, e.title, sm.from_start, sm.from_end, " +
            "sm.to_start, sm.to_end, sm.match_kind, sm.confidence, sm.note " +
            "FROM entry_segment_matches sm JOIN entries e ON e.id = sm.related_entry_id " +
            "ORDER BY sm.entry_id, sm.id"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!map.TryGetValue(r.GetInt64(0), out var e)) continue;
                double? N(int i) => r.IsDBNull(i) ? null : r.GetDouble(i);
                e.SegmentMatches.Add(new EntrySegmentMatch
                {
                    Id = r.GetInt64(1),
                    EntryId = e.Id,
                    RelatedEntryId = r.GetInt64(2),
                    RelatedCode = r.GetString(3),
                    RelatedTitle = r.GetString(4),
                    FromStart = N(5),
                    FromEnd = N(6),
                    ToStart = N(7),
                    ToEnd = N(8),
                    MatchKind = r.GetString(9),
                    Confidence = r.GetDouble(10),
                    Note = r.GetString(11),
                });
            }
        }
    }

    internal static List<string> NormalizeNames(IEnumerable<string>? names) => NameListRules.Normalize(names);

    internal static List<string> ParseNameList(string? text) => NameListRules.Parse(text);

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
    private static void Exec(SqliteConnection conn, SqliteTransaction tx, string sql) => ExecTx(conn, tx, sql);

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
            code, title, title_zh, rating, series_id, publisher_id, release_date, magnet,
            subtitle_mode, subtitle_auto, watched, last_watched_at, watch_count, notes, content, source_entry_id,
            watch_progress, last_edited_at, audio_language, subtitle_languages,
            duration, width, height, fps,
            video_codec, video_profile, pixel_format, audio_codec, audio_sample_rate, audio_channels,
            bitrate, file_size, container, file_path, fingerprint, file_status,
            file_mtime_utc, original_file_name, placeholder_no, title_is_placeholder, created_at, updated_at)
        VALUES (
            $code, $title, $titleZh, $rating, $seriesId, $publisherId, $releaseDate, $magnet,
            $subtitleMode, $subAuto, $watched, $lastWatchedAt, $watchCount, $notes, $content, $sourceEntryId,
            $watchProgress, $lastEditedAt, $audioLang, $subLangs,
            $duration, $width, $height, $fps,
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
            file_mtime_utc=$mtime, original_file_name=$orig, subtitle_auto=$subAuto,
            audio_language=CASE WHEN $audioLang <> '' THEN $audioLang ELSE audio_language END,
            subtitle_languages=CASE WHEN $subLangs <> '' THEN $subLangs ELSE subtitle_languages END,
            updated_at=$now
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
    /// <summary>导入期间被丢弃的字段级警告（外部备份包里的非法值不阻断导入，但要报告）。</summary>
    public List<MetadataImportWarning> Warnings { get; } = new();
}

public sealed class LibraryStats
{
    public long TotalEntries { get; init; }
    public int MissingCount { get; init; }
}
