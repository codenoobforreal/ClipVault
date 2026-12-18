using System.Globalization;
using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>搜索条件：任意一项非空即视为有筛选，用于决定是否走空查询短路。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EntryQueryTests
{
    [TestMethod]
    public void DefaultQueryIsEmpty()
    {
        Assert.IsTrue(new EntryQuery().IsEmpty);
    }

    [TestMethod]
    [DataRow("keyword", "M1-UT-001")]
    [DataRow("code", "C-001")]
    [DataRow("actor", "演员甲")]
    [DataRow("director", "导演甲")]
    [DataRow("category", "测试")]
    [DataRow("minDuration", "0")]
    [DataRow("maxDuration", "60")]
    [DataRow("resolution", "1080p")]
    [DataRow("videoCodec", "h264")]
    [DataRow("audioCodec", "aac")]
    [DataRow("fileStatus", "missing")]
    [DataRow("entryFlag", "pending")]
    public void AnyNonEmptyFilterMakesQueryNonEmpty(string field, string value)
    {
        var query = new EntryQuery();
        switch (field)
        {
            case "keyword": query.Keyword = value; break;
            case "code": query.Code = value; break;
            case "actor": query.Actor = value; break;
            case "director": query.Director = value; break;
            case "category": query.Category = value; break;
            case "minDuration": query.MinDuration = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "maxDuration": query.MaxDuration = double.Parse(value, CultureInfo.InvariantCulture); break;
            case "resolution": query.Resolution = value; break;
            case "videoCodec": query.VideoCodec = value; break;
            case "audioCodec": query.AudioCodec = value; break;
            case "fileStatus": query.FileStatus = value; break;
            case "entryFlag": query.EntryFlag = value; break;
            default: Assert.Fail("未知筛选字段：" + field); break;
        }
        Assert.IsFalse(query.IsEmpty);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void WhitespaceOnlyTextFiltersKeepQueryEmpty(string value)
    {
        var query = new EntryQuery
        {
            Keyword = value,
            Code = value,
            Actor = value,
            Director = value,
            Category = value,
            Resolution = value,
            VideoCodec = value,
            AudioCodec = value,
            FileStatus = value,
            EntryFlag = value,
        };
        Assert.IsTrue(query.IsEmpty);
    }
}
