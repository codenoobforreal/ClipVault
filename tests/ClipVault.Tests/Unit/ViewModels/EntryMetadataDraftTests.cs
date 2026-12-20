using System.Reflection;
using ClipVault.Library;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>条目元数据草稿：字段表、装载/读回、等价输入判脏、校验错误字段键与空草稿默认值。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EntryMetadataDraftTests
{
    private static LibraryEntry SampleEntry() => new()
    {
        Id = 7,
        Code = "DRAFT-001",
        Title = "原标题",
        TitleZh = "中文标题",
        Rating = 8,
        SeriesName = "系列甲",
        PublisherName = "出版商乙",
        ReleaseDate = "2026-12-19",
        Magnet = "magnet:?xt=urn:btih:aaa\r\nmagnet:?xt=urn:btih:bbb",
        SubtitleMode = LibraryStore.SubtitleModeYes,
        Watched = true,
        Favorite = true,
        Notes = "备注",
        Content = "视频内容描述",
        ContentGroupCodes = ["DRAFT-002"],
        SegmentMatches = [new EntrySegmentMatch { RelatedCode = "DRAFT-002", MatchKind = LibraryStore.MatchKindOverlap, Note = "片段" }],
        Actors = ["演员甲", "演员乙"],
        Directors = ["导演甲"],
        Categories = ["剧情", "测试"],
    };

    [TestMethod]
    public void FieldTableKeysMatchEntryMetadataPropertiesAndControlNames()
    {
        Assert.AreEqual(18, EntryMetadataDraft.Fields.Count);
        var properties = typeof(EntryMetadata).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var field in EntryMetadataDraft.Fields)
        {
            Assert.IsTrue(properties.Contains(field.Key), "字段键应为 EntryMetadata 属性名：" + field.Key);
            Assert.IsFalse(string.IsNullOrWhiteSpace(field.Label));
        }
        Assert.AreEqual(MetadataFieldKind.Flag, EntryMetadataDraft.Fields.Single(f => f.Key == "Watched").Kind);
        Assert.AreEqual(MetadataFieldKind.Flag, EntryMetadataDraft.Fields.Single(f => f.Key == "Favorite").Kind);
        Assert.AreEqual(MetadataFieldKind.Choice, EntryMetadataDraft.Fields.Single(f => f.Key == "SubtitleMode").Kind);
        Assert.AreEqual(MetadataFieldKind.Number, EntryMetadataDraft.Fields.Single(f => f.Key == "Rating").Kind);
        Assert.AreEqual(16, EntryMetadataDraft.Fields.Count(f => f.Kind != MetadataFieldKind.Flag));
    }

    [TestMethod]
    public void LoadAndBuildRoundTripNormalizesDraftValues()
    {
        var draft = new EntryMetadataDraft();
        draft.Load(SampleEntry());
        Assert.IsFalse(draft.IsDirty);
        Assert.AreEqual("DRAFT-001", draft.GetText("Code"));
        Assert.AreEqual("8", draft.GetText("Rating"));
        Assert.AreEqual("yes", draft.GetText("SubtitleMode"));
        Assert.AreEqual("magnet:?xt=urn:btih:aaa\nmagnet:?xt=urn:btih:bbb", draft.GetText("Magnet"));
        Assert.AreEqual("演员甲、演员乙", draft.GetText("Actors"));
        Assert.AreEqual("导演甲", draft.GetText("Directors"));
        Assert.AreEqual("剧情、测试", draft.GetText("Categories"));
        Assert.AreEqual("视频内容描述", draft.GetText("Content"));
        Assert.AreEqual("DRAFT-002", draft.GetText("ContentGroupCodes"));
        Assert.IsTrue(draft.GetFlag("Watched"));
        Assert.IsTrue(draft.GetFlag("Favorite"));

        Assert.IsTrue(draft.TryBuildMetadata(out EntryMetadata metadata, out MetadataFieldError? error));
        Assert.IsNull(error);
        Assert.AreEqual(("DRAFT-001", "原标题", "中文标题", 8), (metadata.Code, metadata.Title, metadata.TitleZh, metadata.Rating));
        Assert.AreEqual(("系列甲", "出版商乙", "2026-12-19", LibraryStore.SubtitleModeYes),
            (metadata.Series, metadata.Publisher, metadata.ReleaseDate, metadata.SubtitleMode));
        Assert.AreEqual("magnet:?xt=urn:btih:aaa\nmagnet:?xt=urn:btih:bbb", metadata.Magnet);
        Assert.IsTrue(metadata.Watched && metadata.Favorite);
        Assert.AreEqual(("演员甲", "演员乙"), (metadata.Actors[0], metadata.Actors[1]));
        Assert.AreEqual(("导演甲", "剧情", "测试"), (metadata.Directors[0], metadata.Categories[0], metadata.Categories[1]));
    }

    [TestMethod]
    public void EquivalentInputsStayCleanAndRealEditsBecomeDirty()
    {
        var draft = new EntryMetadataDraft();
        draft.Load(SampleEntry());
        draft.SetText("Rating", " 08 ");
        draft.SetText("Actors", "演员甲,演员乙");
        draft.SetText("Title", " 原标题 ");
        draft.SetText("Magnet", "magnet:?xt=urn:btih:aaa\nmagnet:?xt=urn:btih:bbb");
        Assert.IsFalse(draft.IsDirty);

        draft.SetText("Rating", "9");
        Assert.IsTrue(draft.IsDirty);
        draft.SetText("Rating", "8");
        Assert.IsFalse(draft.IsDirty);

        draft.SetFlag("Favorite", false);
        Assert.IsTrue(draft.IsDirty);
        draft.SetFlag("Favorite", true);
        Assert.IsFalse(draft.IsDirty);

        draft.SetText("Rating", "not-a-number");
        Assert.IsTrue(draft.IsDirty);
        draft.SetText("Rating", "8");
        Assert.IsFalse(draft.IsDirty);
    }

    [TestMethod]
    public void InvalidFieldsReportFieldKeyAndSharedMessage()
    {
        var draft = new EntryMetadataDraft();
        draft.Load(SampleEntry());
        draft.SetText("Rating", "11");
        Assert.IsFalse(draft.TryBuildMetadata(out _, out MetadataFieldError? ratingError));
        Assert.AreEqual("Rating", ratingError?.FieldKey);
        Assert.AreEqual(EntryMetadataRules.RatingError, ratingError?.Message);
        Assert.IsTrue(draft.IsDirty);

        draft.SetText("Rating", "8");
        draft.SetText("ReleaseDate", "2026/12/19");
        Assert.IsFalse(draft.TryBuildMetadata(out _, out MetadataFieldError? dateError));
        Assert.AreEqual("ReleaseDate", dateError?.FieldKey);
        Assert.AreEqual(EntryMetadataRules.ReleaseDateError, dateError?.Message);

        draft.SetText("ReleaseDate", "2026-12-20");
        draft.SetText("SubtitleMode", "unknown-mode");
        Assert.IsTrue(draft.TryBuildMetadata(out EntryMetadata metadata, out MetadataFieldError? error));
        Assert.IsNull(error);
        Assert.AreEqual(LibraryStore.SubtitleModeAuto, metadata.SubtitleMode);
        Assert.AreEqual("2026-12-20", metadata.ReleaseDate);
    }

    [TestMethod]
    public void NullLoadClearsDraftAndWrongAccessorsThrow()
    {
        var draft = new EntryMetadataDraft();
        draft.Load(SampleEntry());
        draft.Load(null);
        Assert.IsFalse(draft.IsDirty);
        Assert.AreEqual("", draft.GetText("Title"));
        Assert.AreEqual("", draft.GetText("Rating"));
        Assert.AreEqual(LibraryStore.SubtitleModeAuto, draft.GetText("SubtitleMode"));
        Assert.IsFalse(draft.GetFlag("Watched"));
        Assert.IsFalse(draft.GetFlag("Favorite"));
        Assert.IsTrue(draft.TryBuildMetadata(out EntryMetadata metadata, out _));
        Assert.AreEqual(LibraryStore.SubtitleModeAuto, metadata.SubtitleMode);
        Assert.AreEqual(0, metadata.Actors.Count);

        Assert.ThrowsExactly<ArgumentException>(() => draft.SetText("NoSuchField", "x"));
        Assert.ThrowsExactly<ArgumentException>(() => draft.GetText("NoSuchField"));
        Assert.ThrowsExactly<InvalidOperationException>(() => draft.SetText("Watched", "true"));
        Assert.ThrowsExactly<InvalidOperationException>(() => draft.GetFlag("Title"));
    }
}
