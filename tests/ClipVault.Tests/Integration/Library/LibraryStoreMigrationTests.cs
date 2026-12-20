using ClipVault.Library;
using ClipVault.Verification;
using Microsoft.Data.Sqlite;

namespace ClipVault.Tests;

/// <summary>旧版（schema v1）媒体库升级：补列、空路径旧条目转待关联、初始化占位编号表，且可重复执行。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryStoreMigrationTests
{
    [TestMethod]
    public void InitializeMigratesV1DatabaseAndConvertsEmptyPathToPending()
    {
        string dir = TestPaths.NewDirectory("mig");
        string db = Path.Combine(dir, "library.db");
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE entries (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, code TEXT NOT NULL DEFAULT '', title TEXT NOT NULL DEFAULT '',
                    duration REAL NOT NULL DEFAULT 0, width INTEGER NOT NULL DEFAULT 0, height INTEGER NOT NULL DEFAULT 0,
                    fps REAL NOT NULL DEFAULT 0, video_codec TEXT NOT NULL DEFAULT '', video_profile TEXT NOT NULL DEFAULT '',
                    pixel_format TEXT NOT NULL DEFAULT '', audio_codec TEXT NOT NULL DEFAULT '', audio_sample_rate INTEGER NOT NULL DEFAULT 0,
                    audio_channels INTEGER NOT NULL DEFAULT 0, bitrate INTEGER NOT NULL DEFAULT 0, file_size INTEGER NOT NULL DEFAULT 0,
                    container TEXT NOT NULL DEFAULT '', file_path TEXT NOT NULL, fingerprint TEXT NOT NULL DEFAULT '',
                    file_status TEXT NOT NULL DEFAULT 'online', file_mtime_utc TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
                INSERT INTO entries (code, title, file_path, file_status, created_at, updated_at) VALUES
                    ('OLD-EMPTY', '无文件旧条目', '', 'online', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'),
                    ('OLD-FILE', '有路径旧条目', 'C:/old/movie.mp4', 'online', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                PRAGMA user_version=1;
                """;
            cmd.ExecuteNonQuery();
        }
        var store = new LibraryStore(db, TestPaths.NewAssets());
        store.Initialize();
        store.Initialize();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categoryColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entryPeopleColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            void Collect(string sql, HashSet<string> target, int ordinal)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    target.Add(reader.GetString(ordinal));
                }
            }
            Collect("PRAGMA table_info(entries)", columns, 1);
            Collect("PRAGMA table_info(categories)", categoryColumns, 1);
            Collect("PRAGMA table_info(entry_people)", entryPeopleColumns, 1);
            Collect("SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='entries'", indexes, 0);
        }
        long nextValue = SelfTestSupport.Scalar(db, "SELECT next_value FROM entry_numbering WHERE name='placeholder'");
        long userVersion = SelfTestSupport.Scalar(db, "PRAGMA user_version");
        Assert.IsTrue(columns.Contains("original_file_name"));
        Assert.IsTrue(columns.Contains("placeholder_no"));
        Assert.IsTrue(columns.Contains("title_is_placeholder"));
        Assert.IsTrue(columns.Contains("content"));
        Assert.IsTrue(categoryColumns.Contains("slug"));
        Assert.IsTrue(entryPeopleColumns.Contains("name_usage_id"));
        // 旧库升级也要补齐去重查询依赖的索引，否则重复批量入库会退化为全表扫描。
        Assert.IsTrue(indexes.Contains("idx_entries_file_path"));
        Assert.IsTrue(indexes.Contains("idx_entries_fingerprint"));
        Assert.AreEqual(1L, nextValue);
        Assert.AreEqual(LibraryStore.SchemaVersion, userVersion);
        var entries = store.GetAll().ToDictionary(e => e.Code);
        Assert.AreEqual(LibraryStore.StatusPending, entries["OLD-EMPTY"].FileStatus);
        Assert.AreEqual(LibraryStore.StatusOnline, entries["OLD-FILE"].FileStatus);
        Assert.AreEqual("", entries["OLD-EMPTY"].OriginalFileName);
        Assert.AreEqual(0, entries["OLD-EMPTY"].PlaceholderNo);
        Assert.IsFalse(entries["OLD-EMPTY"].TitleIsPlaceholder);
        var created = store.CreateManual("", "", [], [], []);
        Assert.AreEqual(PlaceholderTitle.Format(1), created.Title);
        Assert.AreEqual(LibraryStore.StatusPending, created.FileStatus);
    }

    [TestMethod]
    public void InitializeRebuildsFtsWithContentWhenMigratingV3()
    {
        string dir = TestPaths.NewDirectory("mig-v3");
        string db = Path.Combine(dir, "library.db");
        var store = TestPaths.NewStoreIn(dir);
        var entry = store.CreateManual("V3-1", "旧内容描述", [], [], []);
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DROP TABLE IF EXISTS entries_fts;
                CREATE VIRTUAL TABLE entries_fts USING fts5(code, title, title_zh, people, categories, series, publisher, notes, tokenize='unicode61');
                UPDATE entries SET content='迁移内容关键词' WHERE id=1;
                PRAGMA user_version=3;
                """;
            cmd.ExecuteNonQuery();
        }
        store.Initialize();
        Assert.AreEqual(LibraryStore.SchemaVersion,
            Convert.ToInt64(SelfTestSupport.Scalar(db, "PRAGMA user_version")));
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "迁移内容关键词" }).TotalCount);
        Assert.AreEqual("迁移内容关键词", store.GetById(entry.Id)!.Content);
    }
}
