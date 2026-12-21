using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>时间轴新增布局：可配置声波带高度与关键帧密度带（聚合桶、越界忽略、隐藏为空）。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class TimelineLayoutNewFeatureTests
{
    private static TimelineLayoutInput Input(double height = 100, bool showWaveform = false, bool showKeyframes = false,
        bool showKeyframeDensity = false, double waveformHeight = 0, IReadOnlyList<double>? keyframes = null, bool showThumbnails = true)
        => new()
        {
            Width = 1000,
            Height = height,
            View = new TimelineViewSnapshot(60, 0, 60, 60, false),
            Strip = new TimelineStripSnapshot(true, false, 0, 60, 0, 0),
            Keyframes = keyframes,
            ShowKeyframes = showKeyframes,
            ShowKeyframeDensity = showKeyframeDensity,
            ShowThumbnails = showThumbnails,
            ShowWaveform = showWaveform,
            WaveformHeight = waveformHeight,
        };

    [TestMethod]
    public void ConfiguredWaveformHeightGetsMinimumRoomWhenBothBandsOpen()
    {
        var layout = TimelineLayout.Compute(Input(height: 110, showWaveform: true, waveformHeight: 40));
        Assert.IsTrue(layout.ShowStrip && layout.ShowWaveform);
        Assert.AreEqual(44, layout.StripHeight, 1e-9);
        Assert.AreEqual(40, layout.WaveformHeight, 1e-9);
        Assert.AreEqual(48, layout.WaveformY, 1e-9);
        Assert.AreEqual(110 - 11, layout.TrackY, 1e-9);
        Assert.AreEqual(91, layout.SegmentAreaY, 1e-9);
        Assert.AreEqual(16, layout.SegmentAreaHeight, 1e-9);
        // 片段轨道在声波带下方且不重叠（声波底 48+40=88，轨道顶 91）
        Assert.IsTrue(layout.SegmentAreaY >= layout.WaveformY + layout.WaveformHeight);
        var waveOnly = TimelineLayout.Compute(Input(height: 68, showWaveform: true, waveformHeight: 40, showThumbnails: false));
        Assert.IsTrue(waveOnly.ShowWaveform);
        Assert.AreEqual(40, waveOnly.WaveformHeight, 1e-9);
        Assert.AreEqual(2, waveOnly.WaveformY, 1e-9);
        var legacy = TimelineLayout.Compute(Input(height: 96, showWaveform: true));
        Assert.AreEqual(22, legacy.WaveformHeight, 1e-9);
    }

    [TestMethod]
    public void DensityBucketsAreNormalizedAndOnlyProducedWhenEnabled()
    {
        double[] keyframes = [0, 1, 1.02, 1.04, 1.06, 1.08, 2, 30, 60];
        var layout = TimelineLayout.Compute(Input(showKeyframes: true, showKeyframeDensity: true, keyframes: keyframes));
        Assert.AreEqual((int)Math.Ceiling(layout.UsableWidth / TimelineLayout.KeyframeDensityBucketWidth), layout.KeyframeDensity.Count);
        Assert.AreEqual(1f, layout.KeyframeDensity.Max(), 1e-6);
        Assert.IsTrue(layout.KeyframeDensity.Any(v => v > 0f && v < 1f));
        Assert.IsTrue(layout.KeyframeDensity.Any(v => v == 0f));
        var hidden = TimelineLayout.Compute(Input(showKeyframes: true, showKeyframeDensity: false, keyframes: keyframes));
        Assert.AreEqual(0, hidden.KeyframeDensity.Count);
        var notEditing = TimelineLayout.Compute(Input(showKeyframes: false, showKeyframeDensity: true, keyframes: keyframes));
        Assert.AreEqual(0, notEditing.KeyframeDensity.Count);
        var empty = TimelineLayout.Compute(Input(showKeyframes: true, showKeyframeDensity: true));
        Assert.AreEqual(0, empty.KeyframeDensity.Count);
    }

    [TestMethod]
    public void DensityIgnoresKeyframesOutsideViewAndDuration()
    {
        double[] keyframes = [-5, 0, 60, 75];
        var layout = TimelineLayout.Compute(Input(showKeyframes: true, showKeyframeDensity: true, keyframes: keyframes));
        Assert.AreEqual(2, layout.KeyframeDensity.Count(v => v > 0f));
        var zoomed = TimelineLayout.Compute(new TimelineLayoutInput
        {
            Width = 1000,
            Height = 100,
            View = new TimelineViewSnapshot(60, 20, 25, 5, true),
            Strip = new TimelineStripSnapshot(true, false, 20, 25, 0, 0),
            Keyframes = [19, 20, 22, 25, 26],
            ShowKeyframes = true,
            ShowKeyframeDensity = true,
            ShowThumbnails = true,
        });
        Assert.AreEqual(3, zoomed.KeyframeDensity.Count(v => v > 0f));
    }
}
