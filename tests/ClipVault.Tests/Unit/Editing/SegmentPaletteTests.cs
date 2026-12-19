using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>片段配色 module：首选色位循环回绕、非重叠复用、重叠撞色顺延、链式避让、10 色占满回退到最早生成序号色位、端点相接不冲突、输入乱序仍按输入下标返回与生成序号非正处理。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class SegmentPaletteTests
{
    private static readonly int[] CycleTen = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    private static readonly int[] ExpectedSingle = [5];
    private static readonly int[] ExpectedOneOne = [1, 1];
    private static readonly int[] ExpectedOneTwo = [1, 2];
    private static readonly int[] ExpectedOneOneTwo = [1, 1, 2];
    private static readonly int[] ExpectedFourFour = [4, 4];
    private static readonly int[] ExpectedSixSix = [6, 6];
    private static readonly int[] ExpectedFourFive = [4, 5];
    private static readonly int[] ExpectedTenOne = [10, 1];
    private static readonly int[] ExpectedChain = [1, 2, 3, 4];
    private static readonly int[] ExpectedOverlapGenerations = [2, 1];
    private static readonly int[] ExpectedInputOrder = [3, 1, 2];
    private static readonly int[] ExpectedTenOccupied = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 1, 1];
    private static readonly int[] ExpectedShuffledOccupied = [5, 1, 4, 3, 2, 6, 7, 8, 9, 10, 1, 1];
    private static readonly int[] ShuffledGenerations = [5, 1, 4, 3, 2, 6, 7, 8, 9, 10, 11, 12];

    [TestMethod]
    public void PreferredSlotCyclesOneToTenAndWrapsAtElevenAndTwelve()
    {
        CollectionAssert.AreEqual(CycleTen, Enumerable.Range(1, SegmentPalette.ColorCount).Select(SegmentPalette.PreferredSlot).ToArray());
        Assert.AreEqual(1, SegmentPalette.PreferredSlot(11));
        Assert.AreEqual(2, SegmentPalette.PreferredSlot(12));
        Assert.AreEqual(10, SegmentPalette.PreferredSlot(20));
        Assert.AreEqual(1, SegmentPalette.PreferredSlot(21));
    }

    [TestMethod]
    public void EmptyAndSingleInputReturnEmptyAndPreferredSlot()
    {
        Assert.AreEqual(0, SegmentPalette.Assign(Array.Empty<SegmentPalette.Input>()).Count);

        var one = SegmentPalette.Assign([Segment(0, 10, 5)]);
        CollectionAssert.AreEqual(ExpectedSingle, one.ToArray());

        var wrapped = SegmentPalette.Assign([Segment(0, 10, 11)]);
        Assert.AreEqual(1, wrapped[0]);
    }

    [TestMethod]
    public void NonOverlappingSegmentsReusePreferredColors()
    {
        // 生成序号对 10 同余（1 与 11）且时间不相交：各自保留首选色位 1
        CollectionAssert.AreEqual(ExpectedOneOneTwo, AssignSlots(
            Segment(0, 10, 1),
            Segment(10, 20, 11),
            Segment(20, 30, 2)));

        // 相同生成序号的不相交片段也复用同一色位
        CollectionAssert.AreEqual(ExpectedFourFour, AssignSlots(
            Segment(0, 5, 4),
            Segment(6, 9, 4)));
    }

    [TestMethod]
    public void TouchingEndpointsDoNotConflict()
    {
        // [0,10] 与 [10,20] 只在端点相接，不算重叠，首选同为 1 也无需避让
        CollectionAssert.AreEqual(ExpectedOneOne, AssignSlots(
            Segment(0, 10, 1),
            Segment(10, 20, 11)));

        // 间隙小于 1e-6 容差同样不算重叠
        CollectionAssert.AreEqual(ExpectedSixSix, AssignSlots(
            Segment(0, 10, 6),
            Segment(10 + 5e-7, 20, 16)));
    }

    [TestMethod]
    public void OverlappingSegmentsWithSamePreferredShiftLaterOneToNextFreeSlot()
    {
        // 生成序号 1 与 11 首选同为 1：先处理 g1 占 1，g11 顺延到 2
        CollectionAssert.AreEqual(ExpectedOneTwo, AssignSlots(
            Segment(0, 10, 1),
            Segment(4, 8, 11)));

        // 首选不同且不冲突时保持各自首选
        CollectionAssert.AreEqual(ExpectedOneTwo, AssignSlots(
            Segment(0, 10, 1),
            Segment(4, 8, 2)));

        // 相同生成序号按输入顺序先到先得
        CollectionAssert.AreEqual(ExpectedFourFive, AssignSlots(
            Segment(0, 10, 4),
            Segment(2, 8, 4)));
    }

    [TestMethod]
    public void ConflictAtColorTenWrapsAroundToColorOne()
    {
        CollectionAssert.AreEqual(ExpectedTenOne, AssignSlots(
            Segment(0, 10, 10),
            Segment(5, 15, 20)));
    }

    [TestMethod]
    public void OverlapChainAvoidsOnlyDirectlyOverlappingSegments()
    {
        // g1 占 [0,10] 色1；g2 占 [5,15] 色2；g12 首选 2 只与 g2 直接重叠（与 g1 不相交）故顺延到 3；
        // g13 首选 3 与 g2、g12 都重叠，顺延到 4
        CollectionAssert.AreEqual(ExpectedChain, AssignSlots(
            Segment(0, 10, 1),
            Segment(5, 15, 2),
            Segment(12, 20, 12),
            Segment(14, 16, 13)));
    }

    [TestMethod]
    public void TenOrMoreMutuallyOverlappingSegmentsReuseEarliestGenerationSlot()
    {
        var inputs = Enumerable.Range(1, 12)
            .Select(generation => Segment(0, 10, generation))
            .ToArray();
        CollectionAssert.AreEqual(ExpectedTenOccupied, AssignSlots(inputs));

        // 输入乱序时回退仍取重叠片段中生成序号最小者（g1 的色位 1），结果按输入下标返回
        var shuffled = ShuffledGenerations
            .Select(generation => Segment(0, 10, generation))
            .ToArray();
        CollectionAssert.AreEqual(ExpectedShuffledOccupied, AssignSlots(shuffled));
    }

    [TestMethod]
    public void OutputMatchesInputOrderWhenInputIsNotGenerationSorted()
    {
        // 输入顺序生成序号为 [3,1,2] 且三段互相重叠：按生成序号依次得 1/2/3，结果仍按输入下标排列
        CollectionAssert.AreEqual(ExpectedInputOrder, AssignSlots(
            Segment(0, 10, 3),
            Segment(2, 8, 1),
            Segment(4, 12, 2)));
    }

    [TestMethod]
    public void GenerationAtOrBelowZeroIsHandledSafely()
    {
        Assert.AreEqual(1, SegmentPalette.PreferredSlot(0));
        Assert.AreEqual(1, SegmentPalette.PreferredSlot(-5));

        // 不相交时都取首选色位 1
        CollectionAssert.AreEqual(ExpectedOneOne, AssignSlots(
            Segment(0, 10, 0),
            Segment(20, 30, -5)));

        // 重叠时按生成序号先 -5 后 0：输入下标 0 顺延到 2，下标 1 保留 1
        CollectionAssert.AreEqual(ExpectedOverlapGenerations, AssignSlots(
            Segment(0, 10, 0),
            Segment(5, 15, -5)));
    }

    private static int[] AssignSlots(params SegmentPalette.Input[] segments)
        => SegmentPalette.Assign(segments).ToArray();

    private static SegmentPalette.Input Segment(double startSeconds, double endSeconds, int generationIndex)
        => new(startSeconds, endSeconds, generationIndex);
}
