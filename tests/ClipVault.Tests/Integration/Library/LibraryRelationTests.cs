using System.Globalization;
using ClipVault.Backup;
using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>schema v4：内容描述、同内容组、片段映射、类别别名、艺名使用与社交账号。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryRelationTests
{
    private static readonly string[] ExpectedGroupB = ["REL-B"];
    private static readonly string[] ExpectedGroupA = ["REL-A"];
    private static readonly string[] ExpectedCategory = ["剪辑"];
    private static readonly string[] ExpectedBackupGroup = ["BK-B"];

    [TestMethod]
    public void GroupMemberWithoutCodeSurvivesRoundTripAndIsNotSilentlyDropped()
    {
        var store = TestPaths.NewStore("relations-no-code");
        var withCode = store.CreateManual("REL-A", "版本A", [], [], []);
        var withoutCode = store.CreateManual("", "无编号版本B", [], [], []);

        var meta = EntryMetadata.FromEntry(withCode);
        meta.ContentGroupCodes = [$"#{withoutCode.Id.ToString(CultureInfo.InvariantCulture)}"];
        store.UpdateMetadata(withCode.Id, meta);

        var gotA = store.GetById(withCode.Id)!;
        Assert.IsTrue(gotA.ContentGroupId > 0, "无编号成员也应进入同内容组");
        Assert.AreEqual(1, gotA.ContentGroupCodes.Count);
        string reference = gotA.ContentGroupCodes[0];
        Assert.IsTrue(EntryRelationRef.IsIdRef(reference), "无编号成员的引用应退回条目 id：" + reference);

        var gotB = store.GetById(withoutCode.Id)!;
        Assert.AreEqual("REL-A", gotB.ContentGroupCodes.Single(), "另一端读回的是对端的引用");

        var again = EntryMetadata.FromEntry(gotA);
        store.UpdateMetadata(withCode.Id, again);
        var afterRoundTrip = store.GetById(withCode.Id)!;
        Assert.AreEqual(1, afterRoundTrip.ContentGroupCodes.Count, "往返保存后成员仍在，不能被静默移出");
        Assert.IsTrue(store.GetById(withoutCode.Id)!.ContentGroupId > 0, "无编号成员仍留在同内容组");
    }

    [TestMethod]
    public void SegmentMatchToEntryWithoutCodeCanBeSavedAndSurvivesRoundTrip()
    {
        var store = TestPaths.NewStore("relations-match-no-code");
        var source = store.CreateManual("REL-A", "片段来源", [], [], []);
        var target = store.CreateManual("", "无编号目标", [], [], []);

        var meta = EntryMetadata.FromEntry(source);
        meta.SegmentMatchText = EntryRelationRef.Format(target.Code, target.Id) + "|contains|10|20|0|10|A包含B";
        store.UpdateMetadata(source.Id, meta);

        var got = store.GetById(source.Id)!;
        Assert.AreEqual(1, got.SegmentMatches.Count);
        Assert.AreEqual(target.Id, got.SegmentMatches[0].RelatedEntryId);

        var again = EntryMetadata.FromEntry(got);
        store.UpdateMetadata(source.Id, again);
        var afterRoundTrip = store.GetById(source.Id)!;
        Assert.AreEqual(1, afterRoundTrip.SegmentMatches.Count, "指向无编号条目的映射往返后仍在");
        Assert.AreEqual(target.Id, afterRoundTrip.SegmentMatches[0].RelatedEntryId);
    }

    [TestMethod]
    public void ContentDescriptionGroupAndSegmentMatchesPersistAndSearch()
    {
        var store = TestPaths.NewStore("relations");
        var a = store.CreateManual("REL-A", "版本A", [], [], []);
        var b = store.CreateManual("REL-B", "版本B", [], [], []);
        var c = store.CreateManual("REL-C", "片段来源", [], [], []);

        var meta = EntryMetadata.FromEntry(a);
        meta.Content = "独有的内容描述关键词";
        meta.ContentGroupCodes = ["REL-B"];
        meta.SegmentMatchText = "REL-B|contains|10|20|0|10|A包含B\nREL-C|overlap|-|-|5|15|交叠片段";
        store.UpdateMetadata(a.Id, meta);

        var gotA = store.GetById(a.Id)!;
        Assert.AreEqual("独有的内容描述关键词", gotA.Content);
        Assert.IsTrue(gotA.ContentGroupId > 0);
        CollectionAssert.AreEqual(ExpectedGroupB, gotA.ContentGroupCodes);
        Assert.AreEqual(2, gotA.SegmentMatches.Count);
        Assert.AreEqual(LibraryStore.MatchKindContains, gotA.SegmentMatches[0].MatchKind);
        Assert.AreEqual("REL-B", gotA.SegmentMatches[0].RelatedCode);
        Assert.AreEqual((10d, 20d, 0d, 10d), (
            gotA.SegmentMatches[0].FromStart!.Value, gotA.SegmentMatches[0].FromEnd!.Value,
            gotA.SegmentMatches[0].ToStart!.Value, gotA.SegmentMatches[0].ToEnd!.Value));
        Assert.AreEqual(LibraryStore.MatchKindOverlap, gotA.SegmentMatches[1].MatchKind);
        Assert.IsNull(gotA.SegmentMatches[1].FromStart);
        Assert.AreEqual("交叠片段", gotA.SegmentMatches[1].Note);
        CollectionAssert.AreEqual(ExpectedGroupA, store.GetById(b.Id)!.ContentGroupCodes);
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "独有的内容描述关键词" }).TotalCount);
    }

    [TestMethod]
    public void CategoryAliasesResolveToCanonicalAndUnusedCategoriesRemain()
    {
        var store = TestPaths.NewStore("aliases");
        var entry = store.CreateManual("CAT-A", "类别条目", [], [], ["剪辑"]);
        var canonical = store.GetById(entry.Id)!.CategoryIds.Single();
        store.SetCategoryAliases(canonical, ["video editing", "vedit"]);

        var meta = EntryMetadata.FromEntry(store.GetById(entry.Id)!);
        meta.Categories = ["vedit"];
        store.UpdateMetadata(entry.Id, meta);
        var updated = store.GetById(entry.Id)!;
        Assert.AreEqual(canonical, updated.CategoryIds.Single());
        CollectionAssert.AreEqual(ExpectedCategory, updated.Categories);
        CollectionAssert.Contains(store.GetAllCategoryNamesWithAliases(), "vedit");

        var temp = store.CreateManual("CAT-B", "临时类别", [], [], ["临时类别"]);
        var tempId = store.GetById(temp.Id)!.CategoryIds.Single();
        Assert.AreEqual(canonical, store.FindNamedEntityId(LibraryStore.EntityCategory, "VEDit"));
        var tempMeta = EntryMetadata.FromEntry(store.GetById(temp.Id)!);
        tempMeta.Categories = [];
        store.UpdateMetadata(temp.Id, tempMeta);
        Assert.IsTrue(store.GetAllNamedEntities(LibraryStore.EntityCategory).Any(c => c.Id == tempId));
    }

    [TestMethod]
    public void StageNameReuseAndSocialAccountsPersistWithDisplayNameRule()
    {
        var store = TestPaths.NewStore("person-names");
        var entry = store.CreateManual("PER-1", "人员条目", ["初始艺名"], [], []);
        long personId = store.GetById(entry.Id)!.ActorIds.Single();
        store.UpdatePerson(personId, new PersonUpdateInput
        {
            Name = "",
            RealName = "",
            NameUsageText = "艺名A|2020-01-01|2022-12-31\n艺名B|2023-01-01|2023-12-31\n艺名A|2024-01-01|",
            SocialAccountText = "bilibili|123456|小号|https://space.bilibili.com/123456|||1\ncustom|abc|自建|https://example.com/abc||",
        });

        var person = store.GetPerson(personId)!;
        Assert.AreEqual("艺名A", person.Name, "本名未知时取仍在用的最新艺名");
        Assert.AreEqual(3, person.NameUsages.Count);
        Assert.AreEqual("艺名A", person.NameUsages[2].Name);
        Assert.AreEqual("", person.NameUsages[2].ValidTo);
        Assert.AreEqual(2, person.SocialAccounts.Count);
        Assert.AreEqual("bilibili", person.SocialAccounts[0].PlatformKey);
        Assert.IsTrue(person.SocialAccounts[0].IsPrimary);
        Assert.AreEqual("custom", person.SocialAccounts[1].PlatformKey);
        Assert.IsTrue(store.GetAllSocialPlatforms().Any(p => p.Key == "custom"));
        Assert.AreEqual(1, store.Search(new EntryQuery { Keyword = "艺名A" }).TotalCount);
    }

    [TestMethod]
    public void BackupV3RoundTripsContentRelationsNamesAndAliases() => TestPaths.WithDir("backup-v3", dir =>
    {
        var source = TestPaths.NewStoreIn(dir, "source.db");
        var a = source.CreateManual("BK-A", "甲版本", [], [], ["剪辑"]);
        var b = source.CreateManual("BK-B", "乙版本", [], [], []);
        var metaA = EntryMetadata.FromEntry(a);
        metaA.Content = "备份内容描述关键词";
        metaA.ContentGroupCodes = ["BK-B"];
        metaA.SegmentMatchText = "BK-B|contains|1|5|2|6|备份片段";
        source.UpdateMetadata(a.Id, metaA);
        var canonical = source.GetById(a.Id)!.CategoryIds.Single();
        source.SetCategoryAliases(canonical, ["video editing"]);
        long personId = source.GetById(a.Id)!.ActorIds.Count == 0
            ? CreateActor(source, a.Id)
            : source.GetById(a.Id)!.ActorIds[0];
        source.UpdatePerson(personId, new PersonUpdateInput
        {
            Name = "",
            RealName = "",
            NameUsageText = "备份艺名|2024-01-01|",
            SocialAccountText = "bilibili|999|备份账号|https://space.bilibili.com/999|||1",
        });

        string archive = Path.Combine(dir, "v3.mblib");
        var export = BackupService.Export(source, archive, source.Assets);
        Assert.AreEqual(BackupManifest.SupportedSchemaVersion, BackupService.ReadArchive(archive).Manifest.SchemaVersion);
        Assert.AreEqual(2, export.EntryCount);

        var target = TestPaths.NewStoreIn(dir, "target.db");
        BackupService.Import(target, archive, target.Assets, ImportMode.Replace);
        var restored = target.GetAll().Single(e => e.Code == "BK-A");
        Assert.AreEqual("备份内容描述关键词", restored.Content);
        CollectionAssert.AreEqual(ExpectedBackupGroup, restored.ContentGroupCodes);
        Assert.AreEqual(1, restored.SegmentMatches.Count);
        Assert.AreEqual("备份片段", restored.SegmentMatches[0].Note);
        CollectionAssert.Contains(target.GetAllCategoryNamesWithAliases(), "video editing");
        var restoredPerson = target.GetAllPeople().Single();
        Assert.AreEqual("备份艺名", restoredPerson.Name);
        Assert.AreEqual(1, restoredPerson.NameUsages.Count);
        Assert.AreEqual("备份账号", restoredPerson.SocialAccounts.Single().DisplayName);
    });

    private static long CreateActor(LibraryStore store, long entryId)
    {
        var meta = EntryMetadata.FromEntry(store.GetById(entryId)!);
        meta.Actors = ["备份演员"];
        store.UpdateMetadata(entryId, meta);
        return store.GetById(entryId)!.ActorIds.Single();
    }
}
