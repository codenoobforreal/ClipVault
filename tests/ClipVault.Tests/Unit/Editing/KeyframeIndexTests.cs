using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>关键帧索引：构建（排序去重）、步进、对齐、最近、吸附、校验与可视区间查询。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class KeyframeIndexTests
{
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 10.0];
    private const double Duration = 12.0;
    private static KeyframeIndex Index => KeyframeIndex.Create(Keyframes);

    [TestMethod]
    public void CreateSortsAndDeduplicates()
    {
        var index = KeyframeIndex.Create([5.0, 1.0, 5.0, 3.0, 1.0]);
        Eq((3, index.Count), (1.0, index[0]), (3.0, index[1]));
        Assert.AreSame(KeyframeIndex.Empty, KeyframeIndex.Create(null));
        Assert.AreSame(KeyframeIndex.Empty, KeyframeIndex.Create(Array.Empty<double>()));
    }

    [TestMethod]
    public void StepForwardAndBackwardStrictlyCrossesCurrent()
    {
        var index = Index;
        Close((2.0, index.Step(0.5, 1)), (4.0, index.Step(2.5, 1)), (10.0, index.Step(9.999, 1)));
        Close((4.0, index.Step(4.5, -1)), (2.0, index.Step(2.5, -1)), (0.0, index.Step(0.5, -1)));
    }

    [TestMethod]
    public void StepFromKeyframeSkipsItselfAndReturnsNaNWhenOutOfRange()
    {
        var index = Index;
        Close((4.0, index.Step(2.0, 1)), (0.0, index.Step(2.0, -1)));
        Assert.IsTrue(double.IsNaN(index.Step(11.0, 1)));
        Assert.IsTrue(double.IsNaN(index.Step(-1.0, -1)));
        Assert.IsTrue(double.IsNaN(index.Step(5.0, 0)));
        Assert.IsTrue(double.IsNaN(KeyframeIndex.Empty.Step(1.0, 1)));
    }

    [TestMethod]
    public void StartAlignedWithinTolerance()
        => Eq((true, Index.IsAligned(2.0 + 0.005)), (false, Index.IsAligned(2.5)));

    [TestMethod]
    public void EndAcceptsKeyframeAndDurationWithinTolerance()
        => Eq(
            (true, Index.IsEndAligned(Duration - 0.02, Duration)),
            (true, Index.IsEndAligned(10.004, Duration)),
            (false, Index.IsEndAligned(11.0, Duration)));

    [TestMethod]
    public void NearestUsesDurationForEnd()
        => Eq((4.0, Index.Nearest(4.4, false, Duration)), (Duration, Index.Nearest(11.9, true, Duration)));

    [TestMethod]
    public void NearestTiePicksEarlierKeyframe()
        => Eq((2.0, KeyframeIndex.Create([2.0, 4.0]).Nearest(3.0, false, 10.0)));

    [TestMethod]
    public void SnapClampsTimeAboveDuration() => AssertSnap(Duration, false, Duration + 3, Index, isEnd: true);

    [TestMethod]
    public void SnapWithoutKeyframesKeepsTime() => AssertSnap(3.0, false, 3.0, KeyframeIndex.Empty, isEnd: false);

    [TestMethod]
    public void ValidateAcceptsKeyframeStartAndDurationEnd()
        => Assert.IsTrue(Index.Validate(2.0, Duration, Duration).Ok);

    [TestMethod]
    public void ValidateRejectsNonKeyframeStart() => AssertValidateRejects(2.5, Duration, Index, "不在关键帧");

    [TestMethod]
    public void ValidateRejectsInvertedRange() => AssertValidateRejects(4.0, 2.0, Index, "起点必须早于终点");

    [TestMethod]
    public void ValidateRejectsMissingKeyframes() => AssertValidateRejects(1.0, 2.0, KeyframeIndex.Empty, "关键帧");

    [TestMethod]
    public void LowerBoundReturnsFirstIndexAtOrAfterValue()
    {
        var index = Index;
        Eq((0, index.LowerBound(-1.0)), (1, index.LowerBound(2.0)), (2, index.LowerBound(2.5)), (4, index.LowerBound(11.0)));
    }

    private static void AssertValidateRejects(double start, double end, KeyframeIndex index, string error)
    {
        var result = index.Validate(start, end, Duration);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Error, error);
    }

    private static void AssertSnap(double expectedTime, bool expectedSnapped, double time, KeyframeIndex index, bool isEnd)
    {
        var snapped = index.SnapNearest(time, Duration, isEnd);
        Close((expectedTime, snapped.Time));
        Assert.AreEqual(expectedSnapped, snapped.Snapped);
    }

    private static void Eq(params (object? Expected, object? Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual));

    private static void Close(params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, 1e-9));
}
