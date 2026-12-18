using ClipVault.Library;
using Microsoft.Data.Sqlite;

namespace ClipVault.Tests;

/// <summary>旧版（schema v1）媒体库升级：补列、空路径旧条目转待关联、初始化占位编号表，且可重复执行。</summary>
[TestClass]
public sealed class LibraryStoreMigrationTests
{
    [TestMethod]
    public void InitializeMigratesV1DatabaseAndConvertsEmptyPathToPending()
    {
        string dir = Path.Combine(TestEnvironment.Root, "mig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string db = Path.Combine(dir, "library.db");

        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE entries (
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
                INSERT INTO entries (code, title, file_path, file_status, created_at, updated_at)
                VALUES ('OLD-EMPTY', '无文件旧条目', '', 'online', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                INSERT INTO entries (code, title, file_path, file_status, created_at, updated_at)
                VALUES ('OLD-FILE', '有路径旧条目', 'C:/old/movie.mp4', 'online', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                PRAGMA user_version=1;
                """;
            cmd.ExecuteNonQuery();
        }

        var store = new LibraryStore(db);
        store.Initialize();
        store.Initialize();

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long nextValue = 0;
        long userVersion = 0;
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(entries)";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) columns.Add(reader.GetString(1));
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='index' AND tbl_name='entries'";
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) indexes.Add(reader.GetString(0));
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT next_value FROM entry_numbering WHERE name='placeholder'";
                nextValue = Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version";
                userVersion = Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        Assert.IsTrue(columns.Contains("original_file_name"));
        Assert.IsTrue(columns.Contains("placeholder_no"));
        Assert.IsTrue(columns.Contains("title_is_placeholder"));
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
}
