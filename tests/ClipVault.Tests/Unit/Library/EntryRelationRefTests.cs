using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>条目关系引用：编号优先，编号缺失时退回 #&lt;id&gt;，让无编号成员在往返中不丢。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EntryRelationRefTests
{
    [TestMethod]
    public void FormatPrefersCodeAndFallsBackToIdWhenCodeIsEmpty()
    {
        Assert.AreEqual("REL-A", EntryRelationRef.Format("REL-A", 42));
        Assert.AreEqual("REL-A", EntryRelationRef.Format("  REL-A  ", 42));
        Assert.AreEqual("#42", EntryRelationRef.Format("", 42));
        Assert.AreEqual("#42", EntryRelationRef.Format("   ", 42));
        Assert.AreEqual("#42", EntryRelationRef.Format(null, 42));
    }

    [TestMethod]
    public void IdRefIsRecognizedAndParsed()
    {
        Assert.IsTrue(EntryRelationRef.IsIdRef("#42"));
        Assert.AreEqual(42L, EntryRelationRef.ParseIdRef("#42"));
        Assert.AreEqual(42L, EntryRelationRef.ParseIdRef("  #42  "));
        Assert.IsFalse(EntryRelationRef.IsIdRef("REL-A"));
        Assert.IsFalse(EntryRelationRef.IsIdRef("#"));
        Assert.IsFalse(EntryRelationRef.IsIdRef("#abc"));
        Assert.IsFalse(EntryRelationRef.IsIdRef(""));
        Assert.IsNull(EntryRelationRef.ParseIdRef("REL-A"));
    }

    [TestMethod]
    public void CodeRefIsAnyNonIdReference()
    {
        Assert.IsTrue(EntryRelationRef.IsCodeRef("REL-A"));
        Assert.IsFalse(EntryRelationRef.IsCodeRef("#42"));
        Assert.IsFalse(EntryRelationRef.IsCodeRef("  "));
    }

    [TestMethod]
    public void NormalizeRefsDropsBlanksAndDeduplicatesKeepingOrder()
    {
        var refs = EntryRelationRef.NormalizeRefs(["  REL-A ", "", "REL-B", "REL-A", "   ", "#7"]);
        Assert.AreEqual(3, refs.Count);
        Assert.AreEqual("REL-A", refs[0]);
        Assert.AreEqual("REL-B", refs[1]);
        Assert.AreEqual("#7", refs[2]);
        Assert.AreEqual(0, EntryRelationRef.NormalizeRefs(null).Count);
    }

    [TestMethod]
    public void ParseRefsSplitsOnSeparatorsAndKeepsIdRefsIntact()
    {
        var refs = EntryRelationRef.ParseRefs("REL-A、REL-B,#7");
        Assert.AreEqual(3, refs.Count);
        Assert.AreEqual("REL-A", refs[0]);
        Assert.AreEqual("REL-B", refs[1]);
        Assert.AreEqual("#7", refs[2]);
        Assert.AreEqual(0, EntryRelationRef.ParseRefs(null).Count);
        Assert.AreEqual(0, EntryRelationRef.ParseRefs("  ").Count);
    }
}
