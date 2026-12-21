using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>常跑媒体库核心：入库回填、元数据/FTS、编号唯一、状态追踪、搜索组合与目录重定位（不依赖 ffprobe）。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryStoreCoreTests
{
    [TestMethod]
    public void IngestUpdateMetadataSyncsFtsAndRejectsDuplicateCode()
    {
        var store = TestPaths.NewStore("core");
        string path = Path.Combine(Path.GetDirectoryName(store.DbPath)!, "core.mp4");
        File.WriteAllBytes(path, SelfTestSupport.MakeBytes(4096, 3));
        var info = SelfTestSupport.FakeMediaInfo(90, 1920, 1080, "h264", "High", "yuv420p", "aac", 48000, 2, 5_000_000);
        info.Size = 4096;
        var ingest = store.Ingest(path, info, Fingerprint.ComputeQuick(path));
        Assert.IsTrue(ingest.Created);
        Assert.AreEqual(1920, ingest.Entry.Width);
        Assert.AreEqual(90, ingest.Entry.DurationSeconds);
        Assert.AreEqual("MP4", ingest.Entry.Container);
        Assert.AreEqual(LibraryStore.StatusOnline, ingest.Entry.FileStatus);
        store.UpdateMetadata(ingest.EntryId, "CORE-001", "Core Alpha",
            LibraryStore.ParseNameList("演员甲、演员乙"), LibraryStore.ParseNameList("导演甲"), LibraryStore.ParseNameList("剧情、测试"));
        var updated = store.GetById(ingest.EntryId)!;
        Assert.AreEqual("CORE-001", updated.Code);
        Assert.AreEqual(2, updated.Actors.Count);
        foreach (var q in new EntryQuery[]
        {
            new() { Keyword = "Core Alpha" },
            new() { Actor = "演员乙" },
            new() { Director = "导演甲" },
            new() { Category = "测试" }
        })
        {
            Assert.AreEqual(1, store.Search(q).TotalCount);
        }
        var other = store.CreateManual("", "另一条", [], [], []);
        Assert.ThrowsExactly<InvalidOperationException>(() => store.UpdateMetadata(other.Id, "CORE-001", "重复编号", [], [], []));
        Assert.AreEqual("", store.GetById(other.Id)!.Code);
        store.UpdateMetadata(ingest.EntryId, "CORE-001", "Core Beta", LibraryStore.ParseNameList("演员甲"), [], []);
        foreach (var (q, expected) in new (EntryQuery, int)[]
        {
            (new() { Keyword = "Alpha" }, 0),
            (new() { Keyword = "Beta" }, 1),
            (new() { Actor = "演员甲" }, 1)
        })
        {
            Assert.AreEqual(expected, store.Search(q).TotalCount);
        }
    }

    [TestMethod]
    public void SearchCombinesFiltersAndPaginatesWithCounts()
    {
        var store = TestPaths.NewStore("core");
        AddSyntheticEntry(store, "a.mp4", 5000, 1, 60, 1280, 720, "h264", "aac", "A-001", "Alpha 720");
        AddSyntheticEntry(store, "b.mp4", 6000, 2, 90, 1920, 1080, "hevc", "", "B-002", "Bravo 1080");
        AddSyntheticEntry(store, "c.mp4", 7000, 3, 30, 854, 480, "av1", "opus", "C-003", "Charlie SD");
        File.Delete(Path.Combine(Path.GetDirectoryName(store.DbPath)!, "c.mp4"));
        Assert.AreEqual(1, store.RefreshFileStatuses());
        var combo = store.Search(new EntryQuery
        {
            Keyword = "Bravo",
            Resolution = "1080p",
            VideoCodec = "hevc",
            AudioCodec = "none",
            MinDuration = 80,
            MaxDuration = 100,
            FileStatus = "online"
        });
        Assert.AreEqual(1, combo.TotalCount);
        Assert.AreEqual("B-002", combo.Entries[0].Code);
        var page1 = store.Search(new EntryQuery(), limit: 2, offset: 0);
        var page2 = store.Search(new EntryQuery(), limit: 2, offset: 2);
        Assert.AreEqual(2, page1.Entries.Count);
        Assert.IsTrue(page1.HasMore);
        Assert.AreEqual(1, page2.Entries.Count);
        Assert.IsFalse(page2.HasMore);
        Assert.AreEqual(3, page1.TotalCount);
        Assert.AreEqual(2, page1.OnlineCount);
        Assert.AreEqual(1, page1.MissingCount);
    }

    [TestMethod]
    public void ResolutionFilterSelectsExactlyTheEntriesTheCatalogAssignsToThatTier()
    {
        var store = TestPaths.NewStore("core-resolution");
        (int Width, int Height, string Code)[] samples =
        [
            (3840, 2160, "R-4K"),
            (1920, 1080, "R-1080"),
            (2560, 1440, "R-1440"),
            (1280, 720, "R-720"),
            (854, 480, "R-SD"),
        ];
        int seed = 1;
        foreach ((int width, int height, string code) in samples)
        {
            AddSyntheticEntry(store, code + ".mp4", 5000, seed++, 60, width, height, "h264", "aac", code, code);
        }
        foreach (FilterCatalogItem tier in FilterCatalog.Resolutions)
        {
            if (tier.Key.Length == 0 || tier.MatchesResolution is not { } matches) continue;
            var result = store.Search(new EntryQuery { Resolution = tier.Key });
            var expected = samples
                .Where(s => matches(s.Width, s.Height))
                .Select(s => s.Code)
                .OrderBy(c => c, StringComparer.Ordinal)
                .ToArray();
            var actual = result.Entries.Select(e => e.Code).OrderBy(c => c, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(expected, actual, "分辨率档 " + tier.Key + " 的筛选结果应与目录判定一致");
        }
    }

    [TestMethod]
    public void RelocationMatchesByFingerprintAndRejectsSameSizeDecoy()
    {
        var store = TestPaths.NewStore("core");
        string root = Path.GetDirectoryName(store.DbPath)!;
        string mediaDir = Path.Combine(root, "media");
        Directory.CreateDirectory(mediaDir);
        var r1 = AddSyntheticEntry(store, "r1.mp4", 8000, 11, 20, 640, 360, "h264", "aac", "R-001", "R1", mediaDir);
        var r2 = AddSyntheticEntry(store, "r2.mp4", 9000, 12, 20, 640, 360, "h264", "aac", "R-002", "R2", mediaDir);
        string renamed1 = Path.Combine(mediaDir, "r1-renamed.mp4");
        File.Move(r1.Path, renamed1);
        File.Delete(r2.Path);
        File.WriteAllBytes(Path.Combine(mediaDir, "r1-decoy.mp4"), SelfTestSupport.MakeBytes(8000, 99));
        Assert.AreEqual(2, store.RefreshFileStatuses());
        string wrongDir = Path.Combine(root, "wrong");
        Directory.CreateDirectory(wrongDir);
        File.WriteAllBytes(Path.Combine(wrongDir, "r2-decoy.mp4"), SelfTestSupport.MakeBytes(9000, 88));
        var wrong = store.RelocateMissing([wrongDir]);
        Assert.AreEqual(0, wrong.Relocated.Count);
        Assert.AreEqual(2, wrong.MissingRemaining);
        Assert.IsFalse(store.GetById(r2.EntryId)!.IsOnline);
        var relocated = store.RelocateMissing();
        Assert.AreEqual(1, relocated.Relocated.Count);
        Assert.AreEqual(r1.EntryId, relocated.Relocated[0].EntryId);
        Assert.AreEqual(renamed1, store.GetById(r1.EntryId)!.FilePath);
        Assert.IsTrue(store.GetById(r1.EntryId)!.IsOnline);
        Assert.IsFalse(store.GetById(r2.EntryId)!.IsOnline);
        Assert.AreEqual(1, relocated.MissingRemaining);
    }

    [TestMethod]
    public void IngestBatchDeduplicatesByPathThenFingerprintWithinOneTransaction()
    {
        var store = TestPaths.NewStore("core");
        string dir = Path.GetDirectoryName(store.DbPath)!;
        string a = Path.Combine(dir, "dup-a.mp4");
        string b = Path.Combine(dir, "dup-b.mp4");
        string c = Path.Combine(dir, "dup-c.mp4");
        File.WriteAllBytes(a, SelfTestSupport.MakeBytes(3000, 5));
        File.WriteAllBytes(b, SelfTestSupport.MakeBytes(3000, 5)); // 与 a 内容相同 → 同指纹
        File.WriteAllBytes(c, SelfTestSupport.MakeBytes(3100, 6));
        var info = SelfTestSupport.FakeMediaInfo(30, 1280, 720, "h264", "High", "yuv420p", "aac", 48000, 2, 2_000_000);
        string fpA = Fingerprint.ComputeQuick(a);
        string fpC = Fingerprint.ComputeQuick(c);
        // 同一批内同路径重复：第一条新建，第二条复用
        var sameBatch = store.IngestBatch([new() { Path = a, Info = info, Fingerprint = fpA }, new() { Path = a, Info = info, Fingerprint = fpA }]);
        Assert.AreEqual(2, sameBatch.Count);
        Assert.IsTrue(sameBatch[0].Created);
        Assert.IsFalse(sameBatch[1].Created);
        Assert.AreEqual(sameBatch[0].EntryId, sameBatch[1].EntryId);
        Assert.AreEqual(1, store.CountEntries());
        // 同指纹不同路径：复用已有条目并把路径更新到新文件
        var byFingerprint = store.IngestBatch([new() { Path = b, Info = info, Fingerprint = fpA }]);
        Assert.IsFalse(byFingerprint[0].Created);
        Assert.AreEqual(sameBatch[0].EntryId, byFingerprint[0].EntryId);
        Assert.AreEqual(1, store.CountEntries());
        Assert.AreEqual(Path.GetFullPath(b), store.GetById(sameBatch[0].EntryId)!.FilePath);
        // 新路径 + 新指纹：新建条目
        var distinct = store.IngestBatch([new() { Path = c, Info = info, Fingerprint = fpC }]);
        Assert.IsTrue(distinct[0].Created);
        Assert.AreNotEqual(sameBatch[0].EntryId, distinct[0].EntryId);
        Assert.AreEqual(2, store.CountEntries());
    }

    private static (long EntryId, string Path) AddSyntheticEntry(
        LibraryStore store, string name, int size, int seed, double duration,
        int width, int height, string videoCodec, string audioCodec, string code, string title, string? directory = null)
    {
        directory ??= Path.GetDirectoryName(store.DbPath)!;
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, SelfTestSupport.MakeBytes(size, seed));
        var info = SelfTestSupport.FakeMediaInfo(duration, width, height, videoCodec, "Main", "yuv420p",
            audioCodec, audioCodec.Length > 0 ? 48000 : 0, audioCodec.Length > 0 ? 2 : 0, 4_000_000);
        info.Size = size;
        var ingest = store.Ingest(path, info, Fingerprint.ComputeQuick(path));
        store.UpdateMetadata(ingest.EntryId, code, title, [], [], []);
        return (ingest.EntryId, path);
    }
}
