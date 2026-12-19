using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>片段配色 module：首选色位循环回绕、非重叠复用、重叠撞色顺延、链式避让、10 色占满回退到最早生成序号色位、端点相接不冲突、输入乱序仍按输入下标返回与生成序号非正处理。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class SegmentPaletteTests
{
    private static readonly int[] ShuffledGenerations = [5, 1, 4, 3, 2, 6, 7, 8, 9, 10, 11, 12];

    [TestMethod]
    public void PreferredSlotCyclesOneToTenAndWrapsAtElevenAndTwelve()
    {
        CollectionAssert.AreEqual(
            Enumerable.Range(1, 10).ToArray(),
            Enumerable.Range(1, SegmentPalette.ColorCount).Select(SegmentPalette.PreferredSlot).ToArray());
        Assert.AreEqual(
            (1, 2, 10, 1),
            (SegmentPalette.PreferredSlot(11), SegmentPalette.PreferredSlot(12), SegmentPalette.PreferredSlot(20), SegmentPalette.PreferredSlot(21)));
    }

    [TestMethod]
    public void EmptyAndSingleInputReturnEmptyAndPreferredSlot()
    {
        Assert.AreEqual(0, SegmentPalette.Assign([]).Count);
        AssertSlots([5], Segment(0, 10, 5));
        AssertSlots([1], Segment(0, 10, 11));
    }

    [TestMethod]
    public void NonOverlappingSegmentsReusePreferredColors()
    {
        // 生成序号对 10 同余（1 与 11）且时间不相交：各自保留首选色位 1；相同生成序号的不相交片段也复用同一色位
        AssertSlots([1, 1, 2], Segment(0, 10, 1), Segment(10, 20, 11), Segment(20, 30, 2));
        AssertSlots([4, 4], Segment(0, 5, 4), Segment(6, 9, 4));
    }

    [TestMethod]
    public void TouchingEndpointsDoNotConflict()
    {
        // [0,10] 与 [10,20] 只在端点相接，不算重叠，首选同为 1 也无需避让；间隙小于 1e-6 容差同样不算重叠
        AssertSlots([1, 1], Segment(0, 10, 1), Segment(10, 20, 11));
        AssertSlots([6, 6], Segment(0, 10, 6), Segment(10 + 5e-7, 20, 16));
    }

    [TestMethod]
    public void OverlappingSegmentsWithSamePreferredShiftLaterOneToNextFreeSlot()
    {
        // 生成序号 1 与 11 首选同为 1：先处理 g1 占 1，g11 顺延到 2；首选不同且不冲突时保持各自首选；相同生成序号按输入顺序先到先得
        AssertSlots([1, 2], Segment(0, 10, 1), Segment(4, 8, 11));
        AssertSlots([1, 2], Segment(0, 10, 1), Segment(4, 8, 2));
        AssertSlots([4, 5], Segment(0, 10, 4), Segment(2, 8, 4));
    }

    [TestMethod]
    public void ConflictAtColorTenWrapsAroundToColorOne()
        => AssertSlots([10, 1], Segment(0, 10, 10), Segment(5, 15, 20));

    [TestMethod]
    public void OverlapChainAvoidsOnlyDirectlyOverlappingSegments()
        // g1 占 [0,10] 色1；g2 占 [5,15] 色2；g12 首选 2 只与 g2 直接重叠（与 g1 不相交）故顺延到 3；g13 首选 3 与 g2、g12 都重叠，顺延到 4
        => AssertSlots([1, 2, 3, 4], Segment(0, 10, 1), Segment(5, 15, 2), Segment(12, 20, 12), Segment(14, 16, 13));

    [TestMethod]
    public void TenOrMoreMutuallyOverlappingSegmentsReuseEarliestGenerationSlot()
    {
        AssertSlots([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 1, 1], Enumerable.Range(1, 12).Select(g => Segment(0, 10, g)).ToArray());
        // 输入乱序时回退仍取重叠片段中生成序号最小者（g1 的色位 1），结果按输入下标返回
        AssertSlots([5, 1, 4, 3, 2, 6, 7, 8, 9, 10, 1, 1], ShuffledGenerations.Select(g => Segment(0, 10, g)).ToArray());
    }

    [TestMethod]
    public void OutputMatchesInputOrderWhenInputIsNotGenerationSorted()
        // 输入顺序生成序号为 [3,1,2] 且三段互相重叠：按生成序号依次得 1/2/3，结果仍按输入下标排列
        => AssertSlots([3, 1, 2], Segment(0, 10, 3), Segment(2, 8, 1), Segment(4, 12, 2));

    [TestMethod]
    public void GenerationAtOrBelowZeroIsHandledSafely()
    {
        Eq((SegmentPalette.PreferredSlot(0), SegmentPalette.PreferredSlot(-5)), (1, 1));
        AssertSlots([1, 1], Segment(0, 10, 0), Segment(20, 30, -5)); // 不相交时都取首选色位 1
        AssertSlots([2, 1], Segment(0, 10, 0), Segment(5, 15, -5)); // 重叠时按生成序号先 -5 后 0：输入下标 0 顺延到 2，下标 1 保留 1
    }

    private static void AssertSlots(int[] expected, params SegmentPalette.Input[] segments)
        => CollectionAssert.AreEqual(expected, SegmentPalette.Assign(segments).ToArray());

    private static SegmentPalette.Input Segment(double startSeconds, double endSeconds, int generationIndex)
        => new(startSeconds, endSeconds, generationIndex);

    private static void Eq(params (int Expected, int Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual));
}
