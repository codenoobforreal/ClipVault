using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>演员/导演/类别文本解析：多种分隔符、去空白、大小写不敏感去重。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class LibraryStoreParseTests
{
    [TestMethod]
    public void SplitsOnAllSupportedSeparators()
        => Parses("演员甲，演员乙、导演甲;编剧；甲\n乙", "演员甲", "演员乙", "导演甲", "编剧", "甲", "乙");

    [TestMethod]
    public void TrimsAndDeduplicatesIgnoringCase()
        => Parses("  ActorA , actora ", "ActorA");

    [TestMethod]
    public void ConsecutiveSeparatorsAndNewlinesAreIgnored()
        => Parses("甲,,，、;\r\n\n乙 , 甲", "甲", "乙");

    [TestMethod]
    public void BlankInputYieldsEmptyList()
    {
        Assert.AreEqual(0, LibraryStore.ParseNameList("   ").Count);
        Assert.AreEqual(0, LibraryStore.ParseNameList(null).Count);
        Assert.AreEqual(0, LibraryStore.ParseNameList(" , ， ").Count);
    }

    private static void Parses(string input, params string[] expected)
        => CollectionAssert.AreEqual(expected, LibraryStore.ParseNameList(input));
}
