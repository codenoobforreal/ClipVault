using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Tests;

/// <summary>无原片占位条目：手工建条目、占位编号、乱码标题、关联原片与备份还原。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class PlaceholderEntryTests
{
    private static readonly string[] ExpectedActor = ["演员甲"];
    private static readonly string[] ExpectedDirector = ["导演甲"];
    private static readonly string[] ExpectedCategory = ["剧情"];

    [TestMethod]
    public void ManualEntryWithoutTitleGetsSequentialPlaceholderThatIsNotReused()
    {
        var store = TestPaths.NewStore("placeholder");
        var first = store.CreateManual("", "", [], [], []);
        Assert.AreEqual(PlaceholderTitle.Format(1), first.Title);
        Assert.IsTrue(first.TitleIsPlaceholder);
        Assert.AreEqual(LibraryStore.StatusPending, first.FileStatus);
        Assert.IsFalse(first.HasOriginalFile);
        var known = store.CreateManual("KNOWN-1", "已知电影", ["演员甲"], ["导演甲"], ["剧情"]);
        Assert.AreEqual("已知电影", known.Title);
        Assert.IsFalse(known.TitleIsPlaceholder);
        CollectionAssert.AreEqual(ExpectedActor, known.Actors);
        CollectionAssert.AreEqual(ExpectedDirector, known.Directors);
        CollectionAssert.AreEqual(ExpectedCategory, known.Categories);
        store.UpdateMetadata(first.Id, "", first.Title, [], [], []);
        Assert.IsTrue(store.GetById(first.Id)!.TitleIsPlaceholder, "保存原占位标题时保持待补全标记");
        Assert.IsTrue(store.Delete(first.Id));
        var second = store.CreateManual("", "", [], [], []);
        Assert.AreEqual(PlaceholderTitle.Format(2), second.Title, "删除条目后编号不得回收");
        Assert.AreEqual(2, store.GetAll().Count);
    }

    [TestMethod]
    public void PlaceholderTitleFormatLivesInOnePlaceAndSavingRealTitleClearsFlag()
    {
        var store = TestPaths.NewStore("placeholder");
        var entry = store.CreateManual("", "", [], [], []);
        Assert.IsTrue(entry.TitleIsPlaceholder);
        store.UpdateMetadata(entry.Id, "", "真实标题", [], [], []);
        Assert.IsFalse(store.GetById(entry.Id)!.TitleIsPlaceholder, "录入真实标题后不再标记为待补全");
    }

    [TestMethod]
    public void PlaceholderNumberExpandsBeyondThreeDigits()
    {
        var store = TestPaths.NewStore("placeholder");
        using var conn = new SqliteConnection($"Data Source={store.DbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE entry_numbering SET next_value=1000 WHERE name='placeholder'";
        cmd.ExecuteNonQuery();
        var entry = store.CreateManual("", "", [], [], []);
        Assert.AreEqual("未知视频1000", entry.Title);
        Assert.AreEqual("未知视频1001", store.CreateManual("", "", [], [], []).Title);
    }

    [TestMethod]
    public void GarbledFileNameIngestUsesPlaceholderAndKeepsOriginalName()
    {
        var store = TestPaths.NewStore("placeholder");
        string garbled = "\u00e5\u00bd\u00b1\u00e5\u00bd\u00a2.mp4";
        string path = Path.Combine(Path.GetDirectoryName(store.DbPath)!, garbled);
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
        var result = store.Ingest(path, null, Fingerprint.ComputeQuick(path));
        var entry = result.Entry;
        Assert.IsTrue(result.Created);
        Assert.AreEqual(PlaceholderTitle.Format(1), entry.Title);
        Assert.IsTrue(entry.TitleIsPlaceholder);
        Assert.AreEqual(garbled, entry.OriginalFileName);
        Assert.AreEqual(LibraryStore.StatusOnline, entry.FileStatus);
        store.UpdateMetadata(entry.Id, "", "真实标题", [], [], []);
        var renamed = store.GetById(entry.Id)!;
        Assert.AreEqual("真实标题", renamed.Title);
        Assert.IsFalse(renamed.TitleIsPlaceholder, "录入标题后不再标记为待补全");
        Assert.AreEqual(garbled, renamed.OriginalFileName);
    }

    [TestMethod]
    public void LinkFileToPendingEntryFillsTechnicalsAndRejectsDuplicate()
    {
        var store = TestPaths.NewStore("placeholder");
        var pending = store.CreateManual("", "", [], [], []);
        string path = Path.Combine(Path.GetDirectoryName(store.DbPath)!, "linked.mp4");
        File.WriteAllBytes(path, new byte[4096]);
        var info = new MediaInfo
        {
            Path = path,
            Duration = 2.5,
            Size = 4096,
            Video = new VideoStreamInfo { Width = 1280, Height = 720, Fps = 30, Codec = "h264" }
        };
        string fp = Fingerprint.ComputeQuick(path);
        store.LinkFile(pending.Id, path, info, fp);
        var linked = store.GetById(pending.Id)!;
        Assert.AreEqual(LibraryStore.StatusOnline, linked.FileStatus);
        Assert.AreEqual(path, linked.FilePath);
        Assert.AreEqual(1280, linked.Width);
        Assert.AreEqual("linked.mp4", linked.OriginalFileName);
        Assert.AreEqual(PlaceholderTitle.Format(1), linked.Title, "关联原片不覆盖已有占位标题");
        var other = store.CreateManual("", "", [], [], []);
        // 同一原片不得关联到两个条目
        Assert.ThrowsExactly<InvalidOperationException>(() => store.LinkFile(other.Id, path, info, fp));
    }

    [TestMethod]
    public void BackupRoundTripPreservesPendingAndPlaceholderState()
    {
        var source = TestPaths.NewStore("placeholder");
        var pending = source.CreateManual("", "无原片电影", ["演员甲"], ["导演甲"], ["剧情"]);
        string archive = Path.Combine(Path.GetDirectoryName(source.DbPath)!, "pending.mblib");
        BackupService.Export(source, archive, source.Assets);
        var target = TestPaths.NewStore("placeholder");
        var import = BackupService.Import(target, archive, target.Assets, ImportMode.Replace);
        Assert.AreEqual(1, import.Created);
        var restored = target.GetAll().Single();
        Assert.AreEqual(pending.Title, restored.Title);
        Assert.AreEqual(LibraryStore.StatusPending, restored.FileStatus);
        Assert.IsFalse(restored.TitleIsPlaceholder);
        CollectionAssert.AreEqual(ExpectedDirector, restored.Directors);
        Assert.AreEqual(PlaceholderTitle.Format(1), target.CreateManual("", "", [], [], []).Title);
    }

    [TestMethod]
    public void EntryFlagFiltersAndCountsIncludePendingAndPlaceholder()
    {
        var store = TestPaths.NewStore("placeholder");
        var untitled = store.CreateManual("", "", [], [], []);
        var titled = store.CreateManual("", "有标题条目", [], [], []);
        string path = Path.Combine(Path.GetDirectoryName(store.DbPath)!, "online.mp4");
        File.WriteAllBytes(path, new byte[1024]);
        store.Ingest(path, null, Fingerprint.ComputeQuick(path));
        var placeholder = store.Search(new EntryQuery { EntryFlag = "placeholder" });
        Assert.AreEqual(1, placeholder.TotalCount);
        Assert.AreEqual(untitled.Id, placeholder.Entries.Single().Id);
        var pending = store.Search(new EntryQuery { EntryFlag = "pending" });
        Assert.AreEqual(2, pending.TotalCount);
        Assert.AreEqual(2, pending.PendingCount);
        Assert.AreEqual(0, pending.OnlineCount);
        Assert.AreEqual(0, pending.MissingCount);
        Assert.IsTrue(pending.Entries.Any(e => e.Id == titled.Id));
        var all = store.Search(new EntryQuery());
        Assert.AreEqual(3, all.TotalCount);
        Assert.AreEqual(2, all.PendingCount);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "未知视频" }).TotalCount);
    }

    [TestMethod]
    public void RefreshFileStatusesDoesNotTurnPendingIntoMissing()
    {
        var store = TestPaths.NewStore("placeholder");
        var pending = store.CreateManual("", "无原片", [], [], []);
        Assert.AreEqual(0, store.RefreshFileStatuses());
        var after = store.GetById(pending.Id)!;
        Assert.AreEqual(LibraryStore.StatusPending, after.FileStatus);
        Assert.IsTrue(after.IsPending);
        Assert.AreEqual("待关联", after.StatusText);
    }

    [TestMethod]
    public void BackupRoundTripPreservesPlaceholderTitleFlag()
    {
        var source = TestPaths.NewStore("placeholder");
        source.CreateManual("", "", [], [], []);
        string archive = Path.Combine(Path.GetDirectoryName(source.DbPath)!, "placeholder.mblib");
        BackupService.Export(source, archive, source.Assets);
        var target = TestPaths.NewStore("placeholder");
        var result = BackupService.Import(target, archive, target.Assets, ImportMode.Replace);
        Assert.AreEqual(1, result.Created);
        var restored = target.GetAll().Single();
        Assert.AreEqual(PlaceholderTitle.Format(1), restored.Title);
        Assert.IsTrue(restored.TitleIsPlaceholder);
        Assert.AreEqual(LibraryStore.StatusPending, restored.FileStatus);
        Assert.AreEqual(PlaceholderTitle.Format(2), target.CreateManual("", "", [], [], []).Title);
    }
}
