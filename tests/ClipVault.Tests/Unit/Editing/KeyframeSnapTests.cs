using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>裁剪点吸附与校验：起点必须是关键帧，终点允许关键帧或片尾。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class KeyframeSnapTests
{
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 10.0];
    private const double Duration = 12.0;

    [TestMethod]
    public void StartAlignedWithinTolerance()
        => Eq((true, KeyframeSnap.IsStartAligned(2.0 + 0.005, Keyframes)), (false, KeyframeSnap.IsStartAligned(2.5, Keyframes)));

    [TestMethod]
    public void EndAcceptsKeyframeAndDurationWithinTolerance()
        => Eq(
            (true, KeyframeSnap.IsEndAligned(Duration - 0.02, Keyframes, Duration)),
            (true, KeyframeSnap.IsEndAligned(10.004, Keyframes, Duration)),
            (false, KeyframeSnap.IsEndAligned(11.0, Keyframes, Duration)));

    [TestMethod]
    public void NearestUsesDurationForEnd()
        => Assert.AreEqual(
            (4.0, Duration),
            (KeyframeSnap.NearestKeyframe(4.4, Keyframes, isEnd: false, Duration), KeyframeSnap.NearestKeyframe(11.9, Keyframes, isEnd: true, Duration)));

    [TestMethod]
    public void SnapClampsTimeAboveDuration() => AssertSnap(Duration, false, Duration + 3, Keyframes, isEnd: true);

    [TestMethod]
    public void SnapWithoutKeyframesKeepsTime() => AssertSnap(3.0, false, 3.0, [], isEnd: false);

    [TestMethod]
    public void ValidateAcceptsKeyframeStartAndDurationEnd()
        => Assert.IsTrue(KeyframeSnap.Validate(2.0, Duration, Keyframes, Duration).Ok);

    [TestMethod]
    public void ValidateRejectsNonKeyframeStart() => AssertValidateRejects(2.5, Duration, Keyframes, "不在关键帧");

    [TestMethod]
    public void ValidateRejectsInvertedRange() => AssertValidateRejects(4.0, 2.0, Keyframes, "起点必须早于终点");

    [TestMethod]
    public void ValidateRejectsMissingKeyframes() => AssertValidateRejects(1.0, 2.0, [], "关键帧");

    private static void AssertValidateRejects(double start, double end, double[] keyframes, string error)
    {
        var result = KeyframeSnap.Validate(start, end, keyframes, Duration);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Error, error);
    }

    private static void AssertSnap(double expectedTime, bool expectedSnapped, double time, double[] keyframes, bool isEnd)
    {
        var snapped = KeyframeSnap.SnapNearest(time, keyframes, Duration, isEnd);
        Close((expectedTime, snapped.Time));
        Assert.AreEqual(expectedSnapped, snapped.Snapped);
    }

    private static void Eq(params (bool Expected, bool Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual));

    private static void Close(params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, 1e-9));
}
