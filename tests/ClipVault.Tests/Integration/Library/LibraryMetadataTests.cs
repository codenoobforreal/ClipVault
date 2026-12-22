using System.IO.Compression;
using ClipVault.Backup;
using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Tests;

/// <summary>媒体库主页/扩展元数据/统一人员/独立分类页/图片资产/备份 v2 与自动入库。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryMetadataTests
{
    [TestMethod]
    public void LegacyFavoriteColumnIsIgnoredButOldLibraryStillOpensAndBacksUp()
    {
        string dir = TestPaths.NewDirectory("legacy-fav");
        string db = Path.Combine(dir, "library.db");
        var store = new LibraryStore(db, TestPaths.NewAssets());
        store.Initialize();
        var entry = store.CreateManual("OLD-FAV", "旧收藏条目", [], [], []);
        using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE entries SET favorite=1 WHERE id=$id";
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.ExecuteNonQuery();
        }
        var got = store.GetById(entry.Id)!;
        Assert.AreEqual(("OLD-FAV", "旧收藏条目"), (got.Code, got.Title));
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "旧收藏条目" }).TotalCount, "旧库仍可搜索");
        // 编辑保存不再读写 favorite 列，也不报错
        var meta = EntryMetadata.FromEntry(got);
        meta.Title = "改名后旧收藏";
        store.UpdateMetadata(entry.Id, meta);
        Assert.AreEqual("改名后旧收藏", store.GetById(entry.Id)!.Title);
        string archive = Path.Combine(dir, "old.mblib");
        var export = BackupService.Export(store, archive, store.Assets);
        Assert.AreEqual(1, export.EntryCount);
        using (var zip = ZipFile.OpenRead(archive))
        {
            using var reader = new StreamReader(zip.GetEntry("library.json")!.Open());
            string json = reader.ReadToEnd();
            Assert.IsFalse(json.Contains("favorite", StringComparison.OrdinalIgnoreCase), "备份导出不再携带收藏字段");
        }
        var restored = new LibraryStore(Path.Combine(dir, "restored.db"), TestPaths.NewAssets());
        restored.Initialize();
        BackupService.Import(restored, archive, restored.Assets, ImportMode.Replace);
        Assert.AreEqual(("OLD-FAV", "改名后旧收藏"), (restored.GetAll().Single().Code, restored.GetAll().Single().Title));
    }

    [TestMethod]
    public void ExtendedMetadataSearchHomeActivityAndEntityPagesWork()
    {
        var store = TestPaths.NewStore("meta");
        var created = store.CreateManual("", "Original English Title", [], [], []);
        var meta = new EntryMetadata
        {
            Code = "META-001",
            Title = "Original English Title",
            TitleZh = "中文译名标题",
            Rating = 8,
            Series = "系列甲",
            Publisher = "出版商乙",
            ReleaseDate = "2026-12-19",
            Magnet = "magnet:?xt=urn:btih:aaa\r\nmagnet:?xt=urn:btih:bbb",
            SubtitleMode = LibraryStore.SubtitleModeYes,
            Watched = true,
            Notes = "备注：全文搜索关键字",
            Actors = ["演员甲", "演员乙"],
            Directors = ["导演甲"],
            Categories = ["剧情", "测试"],
        };
        store.UpdateMetadata(created.Id, meta);
        var got = store.GetById(created.Id)!;
        Assert.AreEqual(("META-001", "中文译名标题", "系列甲", "出版商乙", "2026-12-19"),
            (got.Code, got.TitleZh, got.SeriesName, got.PublisherName, got.ReleaseDate));
        Assert.AreEqual((8, "8/10", true), (got.Rating, got.RatingDisplay, got.Watched));
        Assert.AreEqual("magnet:?xt=urn:btih:aaa\nmagnet:?xt=urn:btih:bbb", got.Magnet);
        Assert.AreEqual((LibraryStore.SubtitleModeYes, true, "有字幕"), (got.SubtitleMode, got.HasSubtitles, got.SubtitleDisplay));
        Assert.AreEqual(("演员甲", "演员乙"), (got.Actors[0], got.Actors[1]));
        Assert.IsTrue(got.SeriesId > 0 && got.PublisherId > 0 && got.ActorIds.Count == 2 && got.DirectorIds.Count == 1 && got.CategoryIds.Count == 2);

        foreach (string keyword in new[] { "中文译名", "系列甲", "出版商乙", "全文搜索关键字", "演员乙", "导演甲", "剧情", "META-001" })
            Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = keyword }).TotalCount, "关键词搜索应命中：" + keyword);

        var series = store.GetNamedEntityDetail(LibraryStore.EntitySeries, got.SeriesId!.Value)!;
        Assert.AreEqual(("系列甲", 1), (series.Name, series.EntryCount));
        Assert.AreEqual(created.Id, series.Entries.Single().Id);
        var publisher = store.GetNamedEntityDetail(LibraryStore.EntityPublisher, got.PublisherId!.Value)!;
        Assert.AreEqual(("出版商乙", 1), (publisher.Name, publisher.EntryCount));
        var category = store.GetNamedEntityDetail(LibraryStore.EntityCategory, got.CategoryIds[0])!;
        Assert.AreEqual((1, 8.0), (category.EntryCount, category.AverageRating!.Value));
        var person = store.GetPersonDetail(got.ActorIds[0])!;
        Assert.AreEqual(("演员甲", 1, 0), (person.Person.Name, person.ActorCount, person.DirectorCount));
        Assert.AreEqual(created.Id, person.ActorEntries.Single().Id);

        store.RecordWatch(created.Id);
        var watched = store.GetById(created.Id)!;
        Assert.IsTrue(watched.Watched && watched.WatchCount == 1 && watched.LastWatchedAt.Length > 0);

        var home = store.GetHomeSummary(recentLimit: 5);
        Assert.AreEqual((1L, 0, 0, 1), (home.TotalEntries, home.OnlineCount, home.MissingCount, home.PendingCount));
        Assert.AreEqual((3, 2, 1, 2, 1, 1, 1, 8.0), (home.PeopleCount, home.ActorCount, home.DirectorCount, home.CategoryCount,
            home.SeriesCount, home.PublisherCount, home.WatchedCount, home.AverageRating!.Value));
        Assert.AreEqual(created.Id, home.RecentEntries.Single().Id);

        var invalidRating = EntryMetadata.FromEntry(got);
        invalidRating.Rating = 11;
        Assert.ThrowsExactly<InvalidOperationException>(() => store.UpdateMetadata(created.Id, invalidRating));
        var invalidDate = EntryMetadata.FromEntry(got);
        invalidDate.ReleaseDate = "2026-02-30";
        Assert.ThrowsExactly<InvalidOperationException>(() => store.UpdateMetadata(created.Id, invalidDate));
        var compactDate = EntryMetadata.FromEntry(got);
        compactDate.ReleaseDate = "20261219";
        store.UpdateMetadata(created.Id, compactDate);
        Assert.AreEqual("2026-12-19", store.GetById(created.Id)!.ReleaseDate);

        got = store.GetById(created.Id)!;
        meta.Series = "系列丙";
        meta.Publisher = "";
        store.UpdateMetadata(created.Id, meta);
        var moved = store.GetById(created.Id)!;
        Assert.AreEqual("系列丙", moved.SeriesName);
        Assert.AreEqual("", moved.PublisherName);
        Assert.AreEqual(1, store.GetHomeSummary().SeriesCount);
        Assert.AreEqual(0, store.GetHomeSummary().PublisherCount);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "系列丙" }).TotalCount);
        Assert.AreEqual(0, store.Search(new EntryQuery { Keyword = "系列甲" }).TotalCount);
    }

    [TestMethod]
    public void UnifiedPeopleUpdateRolesAndEntryImageLimitsWork()
    {
        var store = TestPaths.NewStore("people");
        var entry = store.CreateManual("P-001", "统一人员", [], [], []);
        var meta = new EntryMetadata
        {
            Code = "P-001",
            Title = "统一人员",
            Actors = ["同一人"],
            Directors = ["同一人", "另一人"],
            Categories = ["剧情"],
        };
        store.UpdateMetadata(entry.Id, meta);
        var got = store.GetById(entry.Id)!;
        Assert.AreEqual(2, store.GetAllPeople().Count);
        Assert.AreEqual(got.ActorIds[0], got.DirectorIds[0], "同名演员与导演应合并为同一人员记录");
        var person = store.GetPerson(got.ActorIds[0])!;
        store.UpdatePerson(person.Id, new PersonUpdateInput
        {
            Name = "新艺名",
            RealName = "真名甲",
            FormerNames = ["旧名一", "旧名二", "旧名一", "新艺名"],
            Birthday = "1995-06-18",
            Birthplace = "示例城市",
            Bio = "简介内容",
        });
        var updated = store.GetPerson(person.Id)!;
        Assert.AreEqual(("新艺名", "真名甲", "1995-06-18", "示例城市", "简介内容"),
            (updated.Name, updated.RealName, updated.Birthday, updated.Birthplace, updated.Bio));
        Assert.AreEqual(("旧名一", "旧名二"), (updated.FormerNames[0], updated.FormerNames[1]));
        Assert.AreEqual(2, updated.FormerNames.Count);
        var entryAfter = store.GetById(entry.Id)!;
        Assert.AreEqual("新艺名", entryAfter.Actors[0]);
        Assert.AreEqual("新艺名", entryAfter.Directors[0]);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "新艺名" }).TotalCount);
        var otherPerson = store.GetAllPeople().Single(p => p.Name == "另一人");
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            store.UpdatePerson(otherPerson.Id, new PersonUpdateInput { Name = "新艺名" }));
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            store.UpdatePerson(person.Id, new PersonUpdateInput { Name = "新艺名", Birthday = "1995/06/18" }));

        string dir = TestPaths.NewDirectory("assets");
        string imgA = Path.Combine(dir, "a.png");
        string imgB = Path.Combine(dir, "b.jpg");
        File.WriteAllBytes(imgA, [1, 2, 3, 4]);
        File.WriteAllBytes(imgB, [5, 6, 7, 8, 9]);
        string asset = store.AddEntryImage(entry.Id, imgA);
        Assert.IsTrue(asset.EndsWith(".png", StringComparison.Ordinal));
        Assert.IsTrue(File.Exists(store.Assets.PathOf(asset)));
        Assert.AreEqual(asset, store.AddEntryImage(entry.Id, imgA));
        Assert.AreEqual(1, store.GetById(entry.Id)!.Images.Count);
        store.AddEntryImage(entry.Id, imgB);
        Assert.AreEqual(2, store.GetById(entry.Id)!.Images.Count);
        store.RemoveEntryImage(entry.Id, asset);
        Assert.AreEqual(1, store.GetById(entry.Id)!.Images.Count);
        Assert.IsFalse(File.Exists(store.Assets.PathOf(asset)));

        string badExt = Path.Combine(dir, "a.txt");
        File.WriteAllBytes(badExt, [1, 2, 3]);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => store.AddEntryImage(entry.Id, badExt)).Message, "不支持");

        string avatar = store.SetPersonAvatar(person.Id, imgA);
        Assert.AreEqual(avatar, store.GetPerson(person.Id)!.AvatarAsset);
        Assert.IsTrue(File.Exists(store.Assets.PathOf(avatar)));
        string photoFile = Path.Combine(dir, "person-photo.jpg");
        File.WriteAllBytes(photoFile, [15, 16, 17, 18]);
        string photo = store.AddPersonPhoto(person.Id, photoFile);
        Assert.AreEqual(photo, store.GetPerson(person.Id)!.Photos.Single());
        store.RemovePersonImage(person.Id, photo, avatar: false);
        Assert.AreEqual(0, store.GetPerson(person.Id)!.Photos.Count);
        Assert.IsFalse(File.Exists(store.Assets.PathOf(photo)));
        store.RemovePersonImage(person.Id, avatar, avatar: true);
        Assert.AreEqual("", store.GetPerson(person.Id)!.AvatarAsset);
        Assert.IsFalse(File.Exists(store.Assets.PathOf(avatar)));

        // 预览图上限 50 张：塞满后第 51 张被拒绝。
        var fill = store.CreateManual("P-LIMIT", "图片上限", [], [], []);
        for (int i = 0; i < LibraryStore.MaxEntryImages; i++)
        {
            string file = Path.Combine(dir, $"limit-{i}.png");
            File.WriteAllBytes(file, [1, (byte)(i % 256), (byte)(i / 256), (byte)(i + 17)]);
            store.AddEntryImage(fill.Id, file);
        }
        Assert.AreEqual(LibraryStore.MaxEntryImages, store.GetById(fill.Id)!.Images.Count);
        string extra = Path.Combine(dir, "limit-extra.png");
        File.WriteAllBytes(extra, [9, 9, 9, 9, 9]);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(() => store.AddEntryImage(fill.Id, extra)).Message, "最多");
    }

    [TestMethod]
    public void BackupV2ExportsAndRestoresImagesPeopleAndExtendedMetadata()
    {
        string dir = TestPaths.NewDirectory("backup-v2");
        var source = TestPaths.NewStoreIn(dir, "source.db");
        var entry = source.CreateManual("", "源标题", [], [], []);
        var meta = new EntryMetadata
        {
            Code = "BK-001",
            Title = "源标题",
            TitleZh = "备份中文名",
            Rating = 9,
            Series = "备份系列",
            Publisher = "备份出版商",
            ReleaseDate = "2026-01-02",
            Magnet = "magnet:?xt=urn:btih:ccc",
            SubtitleMode = LibraryStore.SubtitleModeNo,
            Watched = true,
            Notes = "备份备注",
            Actors = ["备份演员"],
            Directors = ["备份导演"],
            Categories = ["备份类别"],
        };
        source.UpdateMetadata(entry.Id, meta);
        var stored = source.GetById(entry.Id)!;
        source.UpdateNamedEntity(LibraryStore.EntitySeries, stored.SeriesId!.Value, "备份系列", "系列说明");
        source.UpdateNamedEntity(LibraryStore.EntityPublisher, stored.PublisherId!.Value, "备份出版商", "出版商说明");
        source.UpdateNamedEntity(LibraryStore.EntityCategory, stored.CategoryIds[0], "备份类别", "类别说明");
        source.UpdatePerson(stored.ActorIds[0], new PersonUpdateInput
        {
            Name = "备份演员",
            RealName = "演员真名",
            FormerNames = ["演员旧名"],
            Birthday = "1990-01-01",
            Birthplace = "出生地",
            Bio = "演员简介",
        });

        string assetDir = TestPaths.NewDirectory("backup-images");
        string entryImg = Path.Combine(assetDir, "entry.png");
        string avatar = Path.Combine(assetDir, "avatar.jpg");
        string photo = Path.Combine(assetDir, "photo.webp");
        File.WriteAllBytes(entryImg, [11, 12, 13]);
        File.WriteAllBytes(avatar, [21, 22, 23]);
        File.WriteAllBytes(photo, [31, 32, 33]);
        string entryAsset = source.AddEntryImage(entry.Id, entryImg);
        string avatarAsset = source.SetPersonAvatar(stored.ActorIds[0], avatar);
        string photoAsset = source.AddPersonPhoto(stored.ActorIds[0], photo);

        string archive = Path.Combine(dir, "full.mblib");
        var export = BackupService.Export(source, archive, source.Assets);
        Assert.AreEqual(3, export.AssetCount);
        using (var zip = ZipFile.OpenRead(archive))
        {
            Assert.IsTrue(zip.Entries.Any(e => e.FullName == "assets/" + entryAsset));
            Assert.IsTrue(zip.Entries.Any(e => e.FullName == "assets/" + avatarAsset));
            Assert.IsTrue(zip.Entries.Any(e => e.FullName == "assets/" + photoAsset));
        }
        var read = BackupService.ReadArchive(archive);
        Assert.AreEqual(BackupManifest.SupportedSchemaVersion, read.Manifest.SchemaVersion);
        Assert.AreEqual(3, read.Manifest.AssetCount);
        var backupEntry = read.Library.Entries.Single();
        Assert.AreEqual(("备份中文名", 9, "备份系列", "备份出版商", "备份备注"), (backupEntry.TitleZh, backupEntry.Rating, backupEntry.Series, backupEntry.Publisher, backupEntry.Notes));
        var backupPerson = read.Library.People.Single(p => p.Name == "备份演员");
        Assert.AreEqual(("演员真名", "演员旧名", avatarAsset, photoAsset),
            (backupPerson.RealName, backupPerson.FormerNames.Single(), backupPerson.AvatarAsset, backupPerson.PhotoAssets.Single()));
        Assert.AreEqual(("系列说明", "出版商说明", "类别说明"),
            (read.Library.Series.Single().Description, read.Library.Publishers.Single().Description, read.Library.CategoryDetails.Single().Description));

        // 模拟换机：删除本地资产文件后导入应恢复。
        File.Delete(source.Assets.PathOf(entryAsset));
        File.Delete(source.Assets.PathOf(avatarAsset));
        File.Delete(source.Assets.PathOf(photoAsset));

        var target = TestPaths.NewStoreIn(dir, "target.db");
        var summary = BackupService.Import(target, archive, target.Assets, ImportMode.Replace);
        Assert.AreEqual((1, 3), (summary.Created, summary.ImportedAssets));
        var restored = target.GetAll().Single();
        Assert.AreEqual(("BK-001", "源标题", "备份中文名", 9, "备份系列", "备份出版商", "2026-01-02", "magnet:?xt=urn:btih:ccc"),
            (restored.Code, restored.Title, restored.TitleZh, restored.Rating, restored.SeriesName, restored.PublisherName, restored.ReleaseDate, restored.Magnet));
        Assert.AreEqual((LibraryStore.SubtitleModeNo, true, "备份备注"), (restored.SubtitleMode, restored.Watched, restored.Notes));
        Assert.AreEqual(entryAsset, restored.Images.Single());
        Assert.IsTrue(File.Exists(target.Assets.PathOf(entryAsset)));
        Assert.IsTrue(File.Exists(target.Assets.PathOf(avatarAsset)));
        Assert.IsTrue(File.Exists(target.Assets.PathOf(photoAsset)));
        var targetPerson = target.GetPerson(restored.ActorIds[0])!;
        Assert.AreEqual(("演员真名", "演员旧名", avatarAsset, photoAsset),
            (targetPerson.RealName, targetPerson.FormerNames.Single(), targetPerson.AvatarAsset, targetPerson.Photos.Single()));
        Assert.AreEqual(("系列说明", "出版商说明", "类别说明"),
            (target.GetNamedEntityDetail(LibraryStore.EntitySeries, restored.SeriesId!.Value)!.Description,
             target.GetNamedEntityDetail(LibraryStore.EntityPublisher, restored.PublisherId!.Value)!.Description,
             target.GetNamedEntityDetail(LibraryStore.EntityCategory, restored.CategoryIds[0])!.Description));
    }

    [TestMethod]
    public void InitializeMigratesV2DatabaseUnifyingPeopleAndRebuildingFts()
    {
        string dir = TestPaths.NewDirectory("mig-v2");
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
                    original_file_name TEXT NOT NULL DEFAULT '', placeholder_no INTEGER NOT NULL DEFAULT 0,
                    title_is_placeholder INTEGER NOT NULL DEFAULT 0, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
                CREATE TABLE entry_numbering (name TEXT PRIMARY KEY, next_value INTEGER NOT NULL);
                CREATE TABLE people (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL,
                    role TEXT NOT NULL CHECK(role IN ('actor','director')), UNIQUE(name, role));
                CREATE TABLE categories (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE);
                CREATE TABLE entry_people (entry_id INTEGER NOT NULL, person_id INTEGER NOT NULL, position INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(entry_id, person_id));
                CREATE TABLE entry_categories (entry_id INTEGER NOT NULL, category_id INTEGER NOT NULL, position INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(entry_id, category_id));
                CREATE VIRTUAL TABLE entries_fts USING fts5(code, title, people, categories, tokenize='unicode61');
                INSERT INTO entries (id, code, title, file_path, file_status, created_at, updated_at)
                    VALUES (1, 'OLD-1', '旧版条目', '', 'online', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
                INSERT INTO people (id, name, role) VALUES (1, '双角色', 'actor'), (2, '双角色', 'director'), (3, '导演乙', 'director');
                INSERT INTO entry_people (entry_id, person_id, position) VALUES (1, 1, 0), (1, 2, 0), (1, 3, 1);
                INSERT INTO entries_fts(rowid, code, title, people, categories) VALUES (1, 'OLD-1', '旧版条目', '双角色 导演乙', '');
                INSERT INTO entry_numbering(name, next_value) VALUES ('placeholder', 1);
                PRAGMA user_version=2;
                """;
            cmd.ExecuteNonQuery();
        }
        var store = new LibraryStore(db, TestPaths.NewAssets());
        store.Initialize();
        long version = Convert.ToInt64(Scalar(db, "PRAGMA user_version"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual(LibraryStore.SchemaVersion, version);
        var entry = store.GetById(1)!;
        Assert.AreEqual(("OLD-1", "旧版条目", 2), (entry.Code, entry.Title, entry.Directors.Count));
        Assert.AreEqual(("双角色", "双角色"), (entry.Actors.Single(), entry.Directors[0]));
        Assert.AreEqual(entry.ActorIds[0], entry.DirectorIds[0]);
        Assert.AreEqual(2, store.GetAllPeople().Count);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "双角色" }).TotalCount);
        Assert.AreEqual(1, store.Search(new EntryQuery { Actor = "双角色", Director = "双角色" }).TotalCount);
        entry = store.GetById(1)!;
        Assert.AreEqual((LibraryStore.SubtitleModeAuto, "", "", 0, 0), (entry.SubtitleMode, entry.TitleZh, entry.Notes, entry.Rating ?? 0, entry.Images.Count));

        var meta = EntryMetadata.FromEntry(entry);
        meta.TitleZh = "迁移后中文名";
        meta.Series = "迁移系列";
        meta.Rating = 7;
        store.UpdateMetadata(1, meta);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "迁移后中文名" }).TotalCount);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "迁移系列" }).TotalCount);
    }

    [TestMethod]
    public async Task ExportAutoIngestPolicyAndMetadataInheritanceWork()
    {
        var opts = new ExportOptions();
        Assert.IsTrue(opts.AutoIngest);
        Assert.IsTrue(opts.ShouldAutoIngest(new MergeResult { Mode = "concat-copy", SegmentCount = 2 }));
        Assert.IsFalse(opts.ShouldAutoIngest(new MergeResult { Mode = "single-cut", SegmentCount = 1 }));
        Assert.IsFalse(new ExportOptions { AutoIngest = false }.ShouldAutoIngest(new MergeResult { Mode = "concat-copy", SegmentCount = 2 }));
        Assert.IsFalse(opts.ShouldAutoIngest(null));

        var store = TestPaths.NewStore("auto-ingest");
        var source = store.CreateManual("SRC-IN", "来源标题", [], [], []);
        var meta = new EntryMetadata
        {
            Code = "SRC-IN",
            Title = "来源标题",
            TitleZh = "来源译名",
            Rating = 9,
            Series = "来源系列",
            Publisher = "来源出版商",
            ReleaseDate = "2026-02-03",
            Magnet = "magnet:?xt=urn:btih:src",
            SubtitleMode = LibraryStore.SubtitleModeYes,
            Watched = true,
            Notes = "来源备注",
            Actors = ["来源演员"],
            Directors = ["来源导演"],
            Categories = ["来源类别"],
        };
        store.UpdateMetadata(source.Id, meta);

        string dir = TestPaths.NewDirectory("auto-ingest-files");
        string fakeProbe = Path.Combine(dir, "ffprobe.exe");
        File.WriteAllText(fakeProbe, "fake");
        string output = Path.Combine(dir, "merged.mp4");
        File.WriteAllBytes(output, new byte[4096]);
        const string probeJson = """{"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"4.0","size":"4096"},"streams":[{"codec_type":"video","codec_name":"h264","width":1280,"height":720,"avg_frame_rate":"30/1","pix_fmt":"yuv420p"}]}""";
        var fakeProcess = TestFakes.Run(TestFakes.Ok(probeJson));
        var service = new ExportIngestService(store, new LibraryIntake(store, fakeProbe, fakeProcess));
        var outcome = await service.IngestMergedOutputAsync(output, source.Id);
        Assert.IsTrue(outcome.AutoIngested && outcome.Created, outcome.Message);
        var created = store.GetById(outcome.EntryId)!;
        Assert.AreEqual("来源标题（合并）", created.Title);
        Assert.AreEqual("", created.Code);
        Assert.AreEqual(("来源系列", "来源出版商", "来源备注"), (created.SeriesName, created.PublisherName, created.Notes));
        Assert.AreEqual(("来源演员", "来源导演", "来源类别"), (created.Actors.Single(), created.Directors.Single(), created.Categories.Single()));
        Assert.AreEqual(source.Id, created.SourceEntryId);
        Assert.AreEqual((null, false, "", "", "0"), (created.Rating, created.Watched, created.TitleZh, created.Magnet, created.WatchCount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.AreEqual(0, created.Images.Count);
        Assert.IsTrue(created.IsOnline && created.DurationSeconds == 4.0);

        var second = await service.IngestMergedOutputAsync(output, source.Id);
        Assert.IsTrue(second.AutoIngested);
        Assert.IsFalse(second.Created);
        Assert.AreEqual(outcome.EntryId, second.EntryId);
        Assert.AreEqual(2, store.CountEntries());
        var duplicate = store.GetById(outcome.EntryId)!;
        Assert.AreEqual("来源标题（合并）", duplicate.Title);
    }

    [TestMethod]
    public void ManualCreationWritesEveryMetadataFieldAndRelationsInOneStep()
    {
        var store = TestPaths.NewStore("manual-full");
        var related = store.CreateManual("REL-1", "相关条目", [], [], []);
        var entry = store.CreateManual(new EntryMetadata
        {
            Code = "FULL-1",
            Title = "全字段标题",
            TitleZh = "中文标题",
            Rating = 9,
            Series = "系列甲",
            Publisher = "出版商甲",
            ReleaseDate = "2026-12-19",
            Magnet = "magnet:?xt=urn:btih:abc",
            SubtitleMode = "yes",
            Watched = true,
            Notes = "录入备注",
            Content = "内容描述文本",
            AudioLanguage = "ja",
            SubtitleLanguages = "zh,en",
            ContentGroupCodes = ["REL-1"],
            SegmentMatchText = "REL-1|overlap|10|30|45|65|同一片段",
            Actors = ["演员甲", "演员乙"],
            Directors = ["导演甲"],
            Categories = ["剧情"],
        });
        var got = store.GetById(entry.Id)!;
        Assert.AreEqual(("FULL-1", "全字段标题", "中文标题", 9, true),
            (got.Code, got.Title, got.TitleZh, got.Rating, got.Watched));
        Assert.AreEqual(("系列甲", "出版商甲", "2026-12-19", "yes", "magnet:?xt=urn:btih:abc"),
            (got.SeriesName, got.PublisherName, got.ReleaseDate, got.SubtitleMode, got.Magnet));
        Assert.AreEqual(("录入备注", "内容描述文本", "ja", "zh,en"),
            (got.Notes, got.Content, got.AudioLanguage, got.SubtitleLanguages));
        Assert.IsTrue(got.IsPending && !got.HasOriginalFile, "手工新建的条目没有原片，状态待关联");
        Assert.AreEqual(("演员甲|演员乙", "导演甲", "剧情"),
            (string.Join('|', got.Actors), string.Join('|', got.Directors), string.Join('|', got.Categories)));
        Assert.AreEqual("REL-1", got.ContentGroupCodes.Single());
        Assert.AreEqual(related.Id, got.ContentGroupMemberIds.Single());
        var match = got.SegmentMatches.Single();
        Assert.AreEqual((related.Id, "overlap", 10.0, 65.0),
            (match.RelatedEntryId, match.MatchKind, match.FromStart, match.ToEnd));
        Assert.AreEqual("同一片段", match.Note);
        Assert.AreEqual(2, store.GetStats().TotalEntries, "一次创建只落一条条目");
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(
            () => store.CreateManual(new EntryMetadata { Code = "FULL-1", Title = "重复编号" })).Message, "编号已存在");
    }

    private static object? Scalar(string db, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={db}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
