using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>搜索条件：任意一项非空即视为有筛选，用于决定是否走空查询短路。</summary>
[TestClass]
public sealed class EntryQueryTests
{
    [TestMethod]
    public void DefaultQueryIsEmpty()
    {
        Assert.IsTrue(new EntryQuery().IsEmpty);
    }

    [TestMethod]
    public void KeywordMakesQueryNonEmpty()
    {
        var query = new EntryQuery { Keyword = "M1-UT-001" };
        Assert.IsFalse(query.IsEmpty);
    }

    [TestMethod]
    public void DurationFilterMakesQueryNonEmpty()
    {
        var query = new EntryQuery { MinDuration = 0 };
        Assert.IsFalse(query.IsEmpty);
    }

    [TestMethod]
    public void WhitespaceOnlyKeywordKeepsQueryEmpty()
    {
        var query = new EntryQuery { Keyword = "   " };
        Assert.IsTrue(query.IsEmpty);
    }
}
