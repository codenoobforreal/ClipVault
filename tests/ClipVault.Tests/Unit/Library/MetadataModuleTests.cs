using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>条目元数据 module：规范化与字段级校验合一，错误按字段键返回，不抛异常。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class MetadataModuleTests
{
    private static EntryMetadata Raw() => new()
    {
        Code = "  META-001  ",
        Title = "  原标题  ",
        TitleZh = " 中文标题 ",
        Rating = 8,
        Series = " 系列甲 ",
        Publisher = " 出版商乙 ",
        ReleaseDate = "20261219",
        Magnet = "magnet:?xt=urn:btih:aaa\r\nmagnet:?xt=urn:btih:bbb",
        SubtitleMode = "YES",
        Watched = true,
        Notes = " 备注 ",
        Content = " 内容描述 ",
        AudioLanguage = "ZH, en",
        SubtitleLanguages = "ZH",
        ContentGroupCodes = ["  META-002 ", "", "META-002"],
        SegmentMatchText = "  META-002|overlap|0|1|0|1|备注 ",
        Actors = [" 演员甲 ", "演员甲", "演员乙"],
        Directors = [" 导演甲 "],
        Categories = [" 剧情 ", "剧情"],
    };

    [TestMethod]
    public void NormalizeTrimsAndCanonicalizesEveryField()
    {
        Assert.IsTrue(MetadataModule.TryNormalize(Raw(), out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors));
        Assert.AreEqual(0, errors.Count);
        Assert.AreEqual("META-001", normalized.Code);
        Assert.AreEqual("原标题", normalized.Title);
        Assert.AreEqual("中文标题", normalized.TitleZh);
        Assert.AreEqual(8, normalized.Rating);
        Assert.AreEqual("系列甲", normalized.Series);
        Assert.AreEqual("出版商乙", normalized.Publisher);
        Assert.AreEqual("2026-12-19", normalized.ReleaseDate);
        Assert.AreEqual("magnet:?xt=urn:btih:aaa\nmagnet:?xt=urn:btih:bbb", normalized.Magnet);
        Assert.AreEqual(LibraryStore.SubtitleModeYes, normalized.SubtitleMode);
        Assert.IsTrue(normalized.Watched);
        Assert.AreEqual("备注", normalized.Notes);
        Assert.AreEqual("内容描述", normalized.Content);
        Assert.AreEqual("zh,en", normalized.AudioLanguage);
        Assert.AreEqual("zh", normalized.SubtitleLanguages);
        Assert.AreEqual("META-002", string.Join(",", normalized.ContentGroupCodes));
        Assert.AreEqual("META-002|overlap|0|1|0|1|备注", normalized.SegmentMatchText);
        Assert.AreEqual("演员甲,演员乙", string.Join(",", normalized.Actors));
        Assert.AreEqual("导演甲", string.Join(",", normalized.Directors));
        Assert.AreEqual("剧情", string.Join(",", normalized.Categories));
    }

    [TestMethod]
    public void InvalidRatingIsReportedByFieldKeyAndValueIsCleared()
    {
        EntryMetadata raw = Raw();
        raw.Rating = 11;
        Assert.IsFalse(MetadataModule.TryNormalize(raw, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors));
        Assert.AreEqual(1, errors.Count);
        Assert.AreEqual("Rating", errors[0].FieldKey);
        Assert.AreEqual(MetadataModule.RatingError, errors[0].Message);
        Assert.IsNull(normalized.Rating);
    }

    [TestMethod]
    public void InvalidReleaseDateIsReportedByFieldKeyAndValueIsCleared()
    {
        EntryMetadata raw = Raw();
        raw.ReleaseDate = "2026-02-30";
        Assert.IsFalse(MetadataModule.TryNormalize(raw, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors));
        Assert.AreEqual(1, errors.Count);
        Assert.AreEqual("ReleaseDate", errors[0].FieldKey);
        Assert.AreEqual(MetadataModule.ReleaseDateError, errors[0].Message);
        Assert.AreEqual("", normalized.ReleaseDate);
    }

    [TestMethod]
    public void BothInvalidFieldsAreReportedTogether()
    {
        EntryMetadata raw = Raw();
        raw.Rating = -1;
        raw.ReleaseDate = "abc";
        Assert.IsFalse(MetadataModule.TryNormalize(raw, out _, out IReadOnlyList<MetadataFieldError> errors));
        Assert.AreEqual(2, errors.Count);
        Assert.AreEqual("Rating", errors[0].FieldKey);
        Assert.AreEqual("ReleaseDate", errors[1].FieldKey);
    }

    [TestMethod]
    public void RatingTextParsesToIntegerWithinRange()
    {
        Assert.IsTrue(MetadataModule.TryParseRatingText("", out int? empty, out string emptyError));
        Assert.IsNull(empty);
        Assert.AreEqual("", emptyError);
        Assert.IsTrue(MetadataModule.TryParseRatingText(" 08 ", out int? padded, out _));
        Assert.AreEqual(8, padded);
        foreach (string bad in new[] { "not-a-number", "11", "-1", "1.5" })
        {
            Assert.IsFalse(MetadataModule.TryParseRatingText(bad, out _, out string err), bad);
            Assert.AreEqual(MetadataModule.RatingError, err);
        }
    }

    [TestMethod]
    public void ReleaseDateAcceptsCommonFormsAndRejectsInvalidDates()
    {
        Assert.IsTrue(MetadataModule.TryNormalizeReleaseDate("20261219", out string compact, out _));
        Assert.AreEqual("2026-12-19", compact);
        Assert.IsTrue(MetadataModule.TryNormalizeReleaseDate(" 2026/12/19 ", out string slash, out _));
        Assert.AreEqual("2026-12-19", slash);
        Assert.IsTrue(MetadataModule.TryNormalizeReleaseDate("2026.12.19", out string dot, out _));
        Assert.AreEqual("2026-12-19", dot);
        Assert.IsTrue(MetadataModule.TryNormalizeReleaseDate("", out string empty, out _));
        Assert.AreEqual("", empty);
        foreach (string bad in new[] { "20261301", "2026-02-30", "2026-13-01", "202612", "abc", "2026/12/19x", "26-12-19" })
        {
            Assert.IsFalse(MetadataModule.TryNormalizeReleaseDate(bad, out _, out string err), bad);
            Assert.AreEqual(MetadataModule.ReleaseDateError, err);
        }
    }

    [TestMethod]
    public void ContentEqualsComparesEveryFieldIncludingNameLists()
    {
        Assert.IsTrue(MetadataModule.TryNormalize(Raw(), out EntryMetadata left, out _));
        Assert.IsTrue(MetadataModule.TryNormalize(Raw(), out EntryMetadata right, out _));
        Assert.IsTrue(MetadataModule.ContentEquals(left, right));
        right.Title = "另一个标题";
        Assert.IsFalse(MetadataModule.ContentEquals(left, right));
        right.Title = left.Title;
        right.Actors = ["演员甲"];
        Assert.IsFalse(MetadataModule.ContentEquals(left, right), "人员列表长度不同应判不等");
    }

    [TestMethod]
    public void SubtitleModeFallsBackToAutoForUnknownValues()
    {
        Assert.AreEqual(LibraryStore.SubtitleModeAuto, MetadataModule.NormalizeSubtitleMode("unknown-mode"));
        Assert.AreEqual(LibraryStore.SubtitleModeYes, MetadataModule.NormalizeSubtitleMode(" YES "));
        Assert.AreEqual(LibraryStore.SubtitleModeNo, MetadataModule.NormalizeSubtitleMode("no"));
    }

    [TestMethod]
    public void LanguageListNormalizesToLowercaseCommaSeparated()
    {
        Assert.AreEqual("zh,en", MetadataModule.NormalizeLanguageList("ZH, en"));
        Assert.AreEqual("zh", MetadataModule.NormalizeLanguageList("zh,ZH"));
        Assert.AreEqual("", MetadataModule.NormalizeLanguageList("   "));
    }
}
