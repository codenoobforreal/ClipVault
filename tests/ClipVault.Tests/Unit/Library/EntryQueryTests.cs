using System.Globalization;
using System.Reflection;
using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>搜索条件：任意一项非空即视为有筛选，用于决定是否走空查询短路。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EntryQueryTests
{
    [TestMethod]
    public void DefaultQueryIsEmpty() => Assert.IsTrue(new EntryQuery().IsEmpty);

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
        var property = typeof(EntryQuery).GetProperty(field, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)!;
        property.SetValue(query, property.PropertyType == typeof(double?) ? double.Parse(value, CultureInfo.InvariantCulture) : value);
        Assert.IsFalse(query.IsEmpty);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void WhitespaceOnlyTextFiltersKeepQueryEmpty(string value)
        => Assert.IsTrue(new EntryQuery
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
        }.IsEmpty);

    [TestMethod]
    public void EveryWritableFilterPropertyIsCoveredByIsEmpty()
    {
        var properties = typeof(EntryQuery).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .ToArray();
        Assert.IsTrue(properties.Length > 0);
        foreach (var property in properties)
        {
            var query = new EntryQuery();
            object value = property.PropertyType == typeof(string)
                ? "筛选值"
                : property.PropertyType == typeof(double?) ? 1d
                : property.PropertyType == typeof(int?) ? 1
                : property.PropertyType == typeof(long?) ? 1L
                : property.PropertyType == typeof(bool?) ? true
                : 1L;
            property.SetValue(query, value);
            Assert.IsFalse(query.IsEmpty, "任一筛选项有值时查询都不应为空：" + property.Name);
        }
    }
}
