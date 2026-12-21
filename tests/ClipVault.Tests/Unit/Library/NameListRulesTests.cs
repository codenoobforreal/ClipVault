using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>名称列表规则：分隔、去空白、去重并保留首次出现顺序。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class NameListRulesTests
{
    [TestMethod]
    public void ParseSplitsOnAllSupportedSeparators()
    {
        Assert.AreEqual("甲,乙,丙,丁", string.Join(",", NameListRules.Parse("甲、乙，丙;丁")));
        Assert.AreEqual("甲,乙", string.Join(",", NameListRules.Parse("甲\n乙")));
        Assert.AreEqual("甲,乙", string.Join(",", NameListRules.Parse("甲\r\n乙")));
    }

    [TestMethod]
    public void ParseDropsBlanksAndDeduplicatesIgnoringCase()
    {
        Assert.AreEqual("甲,乙", string.Join(",", NameListRules.Parse("  甲 , 乙 ,甲 , ,乙 ")));
        Assert.AreEqual(0, NameListRules.Parse(null).Count);
        Assert.AreEqual(0, NameListRules.Parse("   ").Count);
        Assert.AreEqual(0, NameListRules.Parse(" , ， ").Count);
    }

    [TestMethod]
    public void NormalizeKeepsFirstOccurrenceOrderAndCase()
    {
        List<string> result = NameListRules.Normalize([" 演员甲 ", "演员乙", "演员甲", "", "  "]);
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual("演员甲", result[0]);
        Assert.AreEqual("演员乙", result[1]);
        Assert.AreEqual(0, NameListRules.Normalize(null).Count);
    }
}
