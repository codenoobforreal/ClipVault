using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>演员/导演/类别文本解析：多种分隔符、去空白、大小写不敏感去重。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class LibraryStoreParseTests
{
    [TestMethod]
    public void SplitsOnAllSupportedSeparators()
    {
        var expected = new List<string> { "演员甲", "演员乙", "导演甲", "编剧", "甲", "乙" };
        var parsed = LibraryStore.ParseNameList("演员甲，演员乙、导演甲;编剧；甲\n乙");
        CollectionAssert.AreEqual(expected, parsed);
    }

    [TestMethod]
    public void TrimsAndDeduplicatesIgnoringCase()
    {
        var expected = new List<string> { "ActorA" };
        var parsed = LibraryStore.ParseNameList("  ActorA , actora ");
        CollectionAssert.AreEqual(expected, parsed);
    }

    [TestMethod]
    public void ConsecutiveSeparatorsAndNewlinesAreIgnored()
    {
        var expected = new List<string> { "甲", "乙" };
        var parsed = LibraryStore.ParseNameList("甲,,，、;\r\n\n乙 , 甲");
        CollectionAssert.AreEqual(expected, parsed);
    }

    [TestMethod]
    public void BlankInputYieldsEmptyList()
    {
        Assert.AreEqual(0, LibraryStore.ParseNameList("   ").Count);
        Assert.AreEqual(0, LibraryStore.ParseNameList(null).Count);
        Assert.AreEqual(0, LibraryStore.ParseNameList(" , ， ").Count);
    }
}
