using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>裁剪点吸附与校验：起点必须是关键帧，终点允许关键帧或片尾。</summary>
[TestClass]
public sealed class KeyframeSnapTests
{
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 10.0];
    private const double Duration = 12.0;

    [TestMethod]
    public void StartAlignedWithinTolerance()
    {
        Assert.IsTrue(KeyframeSnap.IsStartAligned(2.0 + 0.005, Keyframes));
        Assert.IsFalse(KeyframeSnap.IsStartAligned(2.5, Keyframes));
    }

    [TestMethod]
    public void EndAcceptsKeyframeAndDurationWithinTolerance()
    {
        Assert.IsTrue(KeyframeSnap.IsEndAligned(Duration - 0.02, Keyframes, Duration));
        Assert.IsTrue(KeyframeSnap.IsEndAligned(10.004, Keyframes, Duration));
        Assert.IsFalse(KeyframeSnap.IsEndAligned(11.0, Keyframes, Duration));
    }

    [TestMethod]
    public void NearestUsesDurationForEnd()
    {
        Assert.AreEqual(4.0, KeyframeSnap.NearestKeyframe(4.4, Keyframes, isEnd: false, Duration));
        Assert.AreEqual(Duration, KeyframeSnap.NearestKeyframe(11.9, Keyframes, isEnd: true, Duration));
    }

    [TestMethod]
    public void SnapClampsTimeAboveDuration()
    {
        var snapped = KeyframeSnap.SnapNearest(Duration + 3, Keyframes, Duration, isEnd: true);
        Assert.AreEqual(Duration, snapped.Time, 1e-9);
        Assert.IsFalse(snapped.Snapped);
    }

    [TestMethod]
    public void SnapWithoutKeyframesKeepsTime()
    {
        var snapped = KeyframeSnap.SnapNearest(3.0, Array.Empty<double>(), Duration, isEnd: false);
        Assert.AreEqual(3.0, snapped.Time, 1e-9);
        Assert.IsFalse(snapped.Snapped);
    }

    [TestMethod]
    public void ValidateAcceptsKeyframeStartAndDurationEnd()
    {
        Assert.IsTrue(KeyframeSnap.Validate(2.0, Duration, Keyframes, Duration).Ok);
    }

    [TestMethod]
    public void ValidateRejectsNonKeyframeStart()
    {
        var result = KeyframeSnap.Validate(2.5, Duration, Keyframes, Duration);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Error, "不在关键帧");
    }

    [TestMethod]
    public void ValidateRejectsInvertedRange()
    {
        var result = KeyframeSnap.Validate(4.0, 2.0, Keyframes, Duration);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Error, "起点必须早于终点");
    }

    [TestMethod]
    public void ValidateRejectsMissingKeyframes()
    {
        var result = KeyframeSnap.Validate(1.0, 2.0, Array.Empty<double>(), Duration);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Error, "关键帧");
    }
}
