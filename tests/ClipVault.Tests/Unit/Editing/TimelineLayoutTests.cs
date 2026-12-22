using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>时间轴布局 module：缩略图带/声波带/轨道几何、秒/像素换算、片段单轨直接重叠框、命中优先级、关键帧刻度、待定起点标记与片段修饰。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class TimelineLayoutTests
{
    private const double DefaultWidth = 1000;
    private const double DefaultHeight = 100;

    private static TimelineViewSnapshot FitView() => new(60, 0, 60, 60, false);
    private static TimelineViewSnapshot ZoomedView() => new(60, 20, 25, 5, true);
    private static TimelineStripSnapshot NoStrip() => new(false, false, 0, 0, 0, 0);
    private static TimelineStripSnapshot FullStrip(double start = 0, double end = 60) => new(true, false, start, end, 0, 0);
    private static TimelineStripSnapshot PartialStrip(double start = 0, double end = 60) => new(false, true, 0, 0, start, end);

    private static TimelineLayoutResult Compute(TimelineViewSnapshot view, TimelineStripSnapshot strip, double width = DefaultWidth,
        double height = DefaultHeight, IReadOnlyList<SegmentRange>? segments = null, IReadOnlyList<double>? keyframes = null,
        bool showKeyframes = false, double draftStart = double.NaN, bool showThumbnails = true, bool showWaveform = false)
        => TimelineLayout.Compute(new TimelineLayoutInput
        {
            Width = width,
            Height = height,
            View = view,
            Strip = strip,
            Segments = segments,
            Keyframes = keyframes,
            ShowKeyframes = showKeyframes,
            DraftStart = draftStart,
            ShowThumbnails = showThumbnails,
            ShowWaveform = showWaveform,
        });

    private static void Close(params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, 1e-9));

    private static void Close(double tolerance, params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, tolerance));

    private static void Eq(params (object? Expected, object? Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual));

    private static void Null(params object?[] values)
        => Array.ForEach(values, v => Assert.IsNull(v));

    private static void AssertTicks(IReadOnlyList<float> ticks, params double[] expected)
    {
        Assert.AreEqual(expected.Length, ticks.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], ticks[i], 1e-4);
    }

    [TestMethod]
    public void EmptyWhenTooNarrowOrZeroHeight()
    {
        SegmentRange[] segments = [new SegmentRange(0, 60, 0)];
        double[] keyframes = [0, 30];
        var narrow = Compute(FitView(), NoStrip(), width: 24, height: 100, segments: segments, keyframes: keyframes, showKeyframes: true, draftStart: 30);
        Assert.IsTrue(narrow.IsEmpty);
        Eq((0, narrow.Segments.Count), (0, narrow.KeyframeTicks.Count), (-1, narrow.HitSegment(500, 52)));
        var flat = Compute(FitView(), NoStrip(), width: 1000, height: 0);
        Assert.IsTrue(flat.IsEmpty);
        Eq((0, flat.Segments.Count), (-1, flat.HitSegment(500, 52)));
        Assert.IsFalse(Compute(FitView(), NoStrip()).IsEmpty);
    }

    [TestMethod]
    public void NoStripLayoutFitsTrackAndConvertsUnzoomedCoordinates()
    {
        var result = Compute(FitView(), NoStrip());
        Assert.IsTrue(result.HasDuration && !result.IsEmpty);
        Assert.IsFalse(result.ShowStrip);
        Close(
            (12, result.PadX),
            (976, result.UsableWidth),
            (12, result.TrackX),
            (976, result.TrackWidth),
            (16, result.TrackHeight),
            (52, result.TrackY),
            (44, result.TrackTop),
            (60, result.TrackBottom),
            (44, result.SegmentAreaY),
            (16, result.SegmentAreaHeight),
            (44, result.DraftAreaY),
            (16, result.DraftAreaHeight),
            (12, result.SecondsToX(0)),
            (500, result.SecondsToX(30)),
            (988, result.SecondsToX(60)),
            (0, result.XToSeconds(12)),
            (30, result.XToSeconds(500)),
            (60, result.XToSeconds(988)),
            (0, result.XToSeconds(-100)),
            (60, result.XToSeconds(2000)));
    }

    [TestMethod]
    public void FullStripLayoutScalesHeightAndHidesBelowMinimum()
    {
        var full = Compute(FitView(), FullStrip(0, 60));
        Assert.IsTrue(full.ShowStrip && full.ShowFullStrip && full.StripRangeMatches);
        Assert.IsFalse(full.ShowPartialStrip);
        Close(
            (12, full.StripX),
            (2, full.StripY),
            (976, full.StripWidth),
            (44, full.StripHeight),
            (89, full.TrackY),
            (81, full.TrackTop),
            (97, full.TrackBottom),
            (81, full.SegmentAreaY),
            (16, full.SegmentAreaHeight),
            (2, full.DraftAreaY),
            (44, full.DraftAreaHeight));
        var medium = Compute(FitView(), FullStrip(0, 60), height: 50);
        Assert.IsTrue(medium.ShowStrip);
        Close((26, medium.StripHeight));
        var shortLayout = Compute(FitView(), FullStrip(0, 60), height: 43);
        Assert.IsFalse(shortLayout.ShowStrip || shortLayout.ShowFullStrip);
        Close((23.5, shortLayout.TrackY), (15.5, shortLayout.SegmentAreaY));
    }

    [TestMethod]
    public void PartialStripShowsOnlyWithoutFullStripAndFullStripWins()
    {
        var partial = Compute(FitView(), PartialStrip());
        Assert.IsTrue(partial.ShowStrip && partial.ShowPartialStrip);
        Assert.IsFalse(partial.ShowFullStrip);
        var both = Compute(FitView(), new TimelineStripSnapshot(true, true, 0, 60, 0, 60));
        Assert.IsTrue(both.ShowStrip && both.ShowFullStrip);
        Assert.IsFalse(both.ShowPartialStrip);
        var none = Compute(FitView(), new TimelineStripSnapshot(false, false, 0, 60, 0, 0));
        Assert.IsFalse(none.ShowStrip || none.ShowFullStrip || none.ShowPartialStrip);
    }

    [TestMethod]
    public void ZoomedStripRangeMismatchHidesStripAndMovesHitBand()
    {
        SegmentRange[] segments = [new(20, 25, 0)];
        var mismatched = Compute(ZoomedView(), FullStrip(0, 60), segments: segments);
        Assert.IsFalse(mismatched.StripRangeMatches || mismatched.ShowStrip);
        Close((52, mismatched.TrackY));
        Eq((-1, mismatched.HitSegment(250, 10)), (0, mismatched.HitSegment(250, 52)));
        var matched = Compute(ZoomedView(), FullStrip(20, 25), segments: segments);
        Assert.IsTrue(matched.StripRangeMatches && matched.ShowStrip);
        Close((89, matched.TrackY), (81, matched.SegmentAreaY));
        Eq((0, matched.HitSegment(250, 89)), (-1, matched.HitSegment(250, 20)), (-1, matched.HitSegment(250, 52)));
    }

    [TestMethod]
    public void StripRangeToleranceBoundaryMatchesAtTolerance()
    {
        var within = Compute(ZoomedView(), FullStrip(20.08, 25));
        Assert.IsTrue(within.StripRangeMatches && within.ShowStrip);
        Close((89, within.TrackY));
        var beyond = Compute(ZoomedView(), FullStrip(20.09, 25));
        Assert.IsFalse(beyond.StripRangeMatches || beyond.ShowStrip);
        Close((52, beyond.TrackY));
    }

    [TestMethod]
    public void ZoomedLayoutMapsSecondsAndClampsCoordinates()
    {
        var result = Compute(ZoomedView(), NoStrip());
        Close(
            (12, result.SecondsToX(20)),
            (500, result.SecondsToX(22.5)),
            (988, result.SecondsToX(25)),
            (22.5, result.XToSeconds(500)),
            (20, result.XToSeconds(-50)),
            (25, result.XToSeconds(2000)),
            (-1940, result.SecondsToX(10)));
        Assert.IsTrue(result.SecondsToX(10) < 0);
    }

    [TestMethod]
    public void NonOverlappingSegmentsShareSingleLaneAndClipToBand()
    {
        SegmentRange[] segments = [new(0, 10, 0), new(20, 30, 1), new(70, 80, 2)];
        var result = Compute(FitView(), NoStrip(), segments: segments);
        Assert.IsFalse(result.HasOverlap);
        Assert.AreEqual(3, result.Segments.Count);
        var first = result.Segments[0];
        Eq((0, first.SegmentIndex), (0, first.Z), (true, first.Visible));
        Close((44, first.BoxY), (16, first.BoxHeight), (12, first.BoxX));
        Close(1e-6, (976.0 * 10 / 60, first.BoxWidth));
        var second = result.Segments[1];
        Eq((1, second.SegmentIndex), (1, second.Z), (true, second.Visible));
        Close((44, second.BoxY), (16, second.BoxHeight));
        Close(1e-6, (12 + 976.0 * 20 / 60, second.BoxX), (976.0 * 10 / 60, second.BoxWidth));
        var offscreen = result.Segments[2];
        Eq((2, offscreen.SegmentIndex), (2, offscreen.Z), (false, offscreen.Visible));
        Close(1e-6, (988, offscreen.BoxX), (0, offscreen.BoxWidth));
    }

    [TestMethod]
    public void OverlappingSegmentsShareSingleTrackAndKeepLabelsWhenLeftEndsVisible()
    {
        SegmentRange[] segments = [new(0, 30, 0, false, 1, 1), new(10, 20, 1, false, 2, 2), new(40, 50, 2, false, 3, 3)];
        var result = Compute(FitView(), NoStrip(), segments: segments);
        Assert.IsTrue(result.HasOverlap);
        Assert.AreEqual(3, result.Segments.Count);
        var segs = result.Segments;
        // 覆盖显示：所有框同高同 Y，占满 16px 轨道，不再分上下子带
        Close((16, segs[0].BoxHeight), (16, segs[1].BoxHeight), (16, segs[2].BoxHeight),
            (44, segs[0].BoxY), (44, segs[1].BoxY), (44, segs[2].BoxY));
        Eq((0, segs[0].Z), (1, segs[1].Z), (2, segs[2].Z));
        Assert.IsTrue(segs[0].ShowLabel && segs[1].ShowLabel && segs[2].ShowLabel, "左端未被更高层盖住时应保留序号标签");
        Eq((1, segs[0].GenerationIndex), (2, segs[1].GenerationIndex), (2, segs[1].ColorSlot));
        // 片段框整体位于进度轨道内，不进入缩略图/声波带
        foreach (var box in segs)
            Assert.IsTrue(box.BoxY >= result.TrackTop - 1e-9 && box.BoxY + box.BoxHeight <= result.TrackBottom + 1e-9);
    }

    [TestMethod]
    public void CoveredLeftEndHidesLabelSoOnlyTopmostSegmentShowsItsNumber()
    {
        // 第 2 段（生成序号更大）从片头开始，盖住第 1 段左端：只显示上层序号，避免叠字
        SegmentRange[] segments = [new(0, 30, 0, false, 1, 1), new(0, 10, 1, false, 2, 2)];
        var result = Compute(FitView(), NoStrip(), segments: segments);
        Assert.IsTrue(result.HasOverlap);
        Assert.IsFalse(result.Segments[0].ShowLabel, "被覆盖的左端不画序号");
        Assert.IsTrue(result.Segments[1].ShowLabel);
        Close((16, result.Segments[0].BoxHeight), (16, result.Segments[1].BoxHeight), (44, result.Segments[1].BoxY));
    }

    [TestMethod]
    public void CoverageOrderRanksByGenerationSoNewestDrawsOnTop()
    {
        SegmentRange[] segments = [new(0, 30, 0, false, 5, 1), new(10, 20, 1, false, 1, 2)];
        var result = Compute(FitView(), NoStrip(), segments: segments);
        Eq((1, result.Segments[0].Z), (0, result.Segments[1].Z));
        Assert.IsTrue(result.Segments[0].ShowLabel);
        Assert.IsFalse(result.Segments[1].ShowLabel, "低层片段左端被高层盖住时不画序号");
    }

    [TestMethod]
    public void HitTestWithoutOverlapUsesDrawBoxAndVerticalPadding()
    {
        SegmentRange[] segments = [new(0, 10, 0), new(20, 30, 1)];
        var result = Compute(FitView(), NoStrip(), segments: segments);
        Eq(
            (0, result.HitSegment(50, 42)),
            (0, result.HitSegment(50, 62)),
            (-1, result.HitSegment(50, 41.9)),
            (-1, result.HitSegment(50, 62.1)),
            (0, result.HitSegment(12, 52)),
            (0, result.HitSegment(174.6, 52)),
            (-1, result.HitSegment(175, 52)),
            (-1, result.HitSegment(11, 52)),
            (1, result.HitSegment(400, 52)),
            (-1, result.HitSegment(600, 52)));
    }

    [TestMethod]
    public void HitTestWithOverlapPrefersSelectedThenNewestGeneration()
    {
        SegmentRange[] segments = [new(0, 30, 0, false, 1, 1), new(10, 20, 1, false, 5, 2), new(40, 50, 2, false, 2, 3)];
        var result = Compute(FitView(), NoStrip(), segments: segments);
        // 单轨覆盖：同一点同时落在 gen1 与 gen5 的 X 范围，命中覆盖次序靠上的（最新创建）；Y 不再区分层
        Eq(
            (1, result.HitSegment(250, 52)),
            (1, result.HitSegment(250, 46)),
            (1, result.HitSegment(250, 57)),
            (-1, result.HitSegment(250, 40)),
            (-1, result.HitSegment(250, 65)),
            (-1, result.HitSegment(600, 46)),
            (2, result.HitSegment(700, 46)),
            (0, result.HitSegment(50, 52)));
        // 旧片段被选中时优先命中选中片段；选中片段未覆盖、但未选中片段覆盖的位置仍命中未选中片段
        SegmentRange[] withSelected = [new(0, 30, 0, true, 1, 1), new(10, 40, 1, false, 5, 2)];
        var selectedResult = Compute(FitView(), NoStrip(), segments: withSelected);
        Eq(
            (0, selectedResult.HitSegment(250, 52)),
            (0, selectedResult.HitSegment(50, 52)),
            (1, selectedResult.HitSegment(600, 52)),
            (-1, selectedResult.HitSegment(700, 52)));
    }

    [TestMethod]
    public void KeyframeTicksEmptyWhenHiddenOrMissing()
        => Eq(
            (0, Compute(FitView(), NoStrip(), keyframes: [0, 2, 4, 6, 8, 10], showKeyframes: false).KeyframeTicks.Count),
            (0, Compute(FitView(), NoStrip(), showKeyframes: true).KeyframeTicks.Count));

    [TestMethod]
    public void KeyframeTicksUnzoomedAreHalfPixelAndAscending()
    {
        var ticks = Compute(FitView(), NoStrip(), keyframes: [0, 2, 4, 6, 8, 10], showKeyframes: true).KeyframeTicks;
        double[] expected = [12.5, 45.5, 77.5, 110.5, 142.5, 175.5];
        Assert.AreEqual(expected.Length, ticks.Count);
        for (int i = 0; i < ticks.Count; i++)
        {
            double tick = ticks[i];
            Assert.IsTrue(tick >= 12 && tick <= 988);
            Assert.AreEqual(0.5, tick - Math.Floor(tick), 1e-4);
            Assert.AreEqual(expected[i], tick, 1e-4);
            if (i > 0)
                Assert.IsTrue(ticks[i] > ticks[i - 1]);
        }
    }

    [TestMethod]
    public void KeyframeTicksZoomedMapToViewportCoordinates()
        => AssertTicks(Compute(ZoomedView(), NoStrip(), keyframes: [19.98, 20, 22.5, 25, 25.02], showKeyframes: true).KeyframeTicks, 12.5, 500.5, 988.5);

    [TestMethod]
    public void KeyframeTickTimeMarginIsLimitedByPixelMarginAtEdges()
    {
        AssertTicks(Compute(ZoomedView(), NoStrip(), keyframes: [19.995], showKeyframes: true).KeyframeTicks, 11.5);
        AssertTicks(Compute(ZoomedView(), NoStrip(), keyframes: [25.01], showKeyframes: true).KeyframeTicks);
    }

    [TestMethod]
    public void KeyframeTicksAreThinnedAtThreePixelSpacing()
        => AssertTicks(Compute(FitView(), NoStrip(), keyframes: [0, 0.05, 0.1, 0.2], showKeyframes: true).KeyframeTicks, 12.5, 15.5);

    [TestMethod]
    public void KeyframeTicksOutsideZeroToDurationAreIgnored()
        => AssertTicks(Compute(FitView(), NoStrip(), keyframes: [-1, -0.005, 0, 30, 60, 60.005, 61], showKeyframes: true).KeyframeTicks, 12.5, 500.5, 988.5);

    [TestMethod]
    public void DraftMarkerHiddenWhenNaNOrOutsideViewport()
        => Null(
            Compute(FitView(), NoStrip(), draftStart: double.NaN).DraftMarkerX,
            Compute(FitView(), NoStrip(), draftStart: -1).DraftMarkerX,
            Compute(FitView(), NoStrip(), draftStart: 61).DraftMarkerX);

    [TestMethod]
    public void DraftMarkerMapsAndClampsInFitAndZoomedViewports()
    {
        Close(
            (500, Compute(FitView(), NoStrip(), draftStart: 30).DraftMarkerX!.Value),
            (988, Compute(ZoomedView(), NoStrip(), draftStart: 25).DraftMarkerX!.Value),
            (12, Compute(ZoomedView(), NoStrip(), draftStart: 20).DraftMarkerX!.Value),
            (12, Compute(ZoomedView(), NoStrip(), draftStart: 20 - 1e-6).DraftMarkerX!.Value));
    }

    [TestMethod]
    public void SelectedSegmentShowsLabelAndClampedHandles()
    {
        var box = Compute(FitView(), NoStrip(), segments: [new SegmentRange(0, 60, 0, IsSelected: true)]).Segments[0];
        Assert.IsTrue(box.ShowLabel);
        Close((17, box.LabelX), (46, box.LabelY), (12, box.StartHandleX!.Value), (985, box.EndHandleX!.Value));
    }

    [TestMethod]
    public void UnselectedSegmentHasNoHandles()
    {
        var box = Compute(FitView(), NoStrip(), segments: [new SegmentRange(0, 60, 0)]).Segments[0];
        Assert.IsTrue(box.ShowLabel);
        Null(box.StartHandleX, box.EndHandleX);
    }

    [TestMethod]
    public void LabelIndexUsesSegmentRangeIndexWhileSegmentIndexIsListPosition()
    {
        var result = Compute(FitView(), NoStrip(), segments: [new SegmentRange(0, 10, 7), new SegmentRange(20, 30, 9)]);
        Eq((0, result.Segments[0].SegmentIndex), (7, result.Segments[0].LabelIndex), (1, result.Segments[1].SegmentIndex), (9, result.Segments[1].LabelIndex));
    }

    [TestMethod]
    public void WaveformBandStacksBelowStripAtHeight96AndFillsBandAlone()
    {
        var both = Compute(FitView(), FullStrip(0, 60), height: 96, showThumbnails: true, showWaveform: true);
        Assert.IsTrue(both.ShowStrip && both.ShowWaveform);
        Close((44, both.StripHeight), (22, both.WaveformHeight), (48, both.WaveformY), (16, both.SegmentAreaHeight), (85, both.TrackY),
            (77, both.SegmentAreaY), (12, both.WaveformX), (976, both.WaveformWidth));
        var waveOnly = Compute(FitView(), NoStrip(), height: 68, showThumbnails: true, showWaveform: true);
        Assert.IsFalse(waveOnly.ShowStrip);
        Assert.IsTrue(waveOnly.ShowWaveform);
        Close((44, waveOnly.WaveformHeight), (2, waveOnly.WaveformY), (16, waveOnly.SegmentAreaHeight), (57, waveOnly.TrackY),
            (49, waveOnly.SegmentAreaY));
    }

    [TestMethod]
    public void DisabledThumbnailsHideStripAndCollapseBandSpace()
    {
        var hidden = Compute(FitView(), FullStrip(0, 60), height: 68, segments: [new SegmentRange(0, 60, 1, false, 1, 1)],
            showThumbnails: false, showWaveform: false);
        Assert.IsFalse(hidden.ShowStrip || hidden.ShowFullStrip || hidden.ShowWaveform);
        Close((36, hidden.TrackY), (28, hidden.SegmentAreaY), (16, hidden.SegmentAreaHeight), (0, hidden.StripHeight), (0, hidden.WaveformHeight));
        var waveOnly = Compute(FitView(), FullStrip(0, 60), height: 50, showThumbnails: false, showWaveform: true);
        Assert.IsFalse(waveOnly.ShowStrip);
        Assert.IsTrue(waveOnly.ShowWaveform);
        Close((26, waveOnly.WaveformHeight), (39, waveOnly.TrackY), (31, waveOnly.SegmentAreaY));
    }

    [TestMethod]
    public void ComputeHeightMatchesBandFormula()
    {
        Close(
            (48, TimelineLayout.ComputeHeight(false, false, 40)),
            (68, TimelineLayout.ComputeHeight(true, false, 40)),
            (68, TimelineLayout.ComputeHeight(false, true, 40)),
            (110, TimelineLayout.ComputeHeight(true, true, 40)),
            (150, TimelineLayout.ComputeHeight(true, true, 200)),
            (68, TimelineLayout.ComputeHeight(false, true, 5)),
            (94, TimelineLayout.ComputeHeight(true, true, 12)));
    }

    [TestMethod]
    public void ZeroDurationLayoutHasNoContentButIsNotEmpty()
    {
        var result = Compute(new TimelineViewSnapshot(0, 0, 0, 0, false), FullStrip(0, 0), segments: [new SegmentRange(0, 60, 0)],
            keyframes: [0, 30], showKeyframes: true, draftStart: 30);
        Assert.IsFalse(result.IsEmpty || result.HasDuration);
        Eq((0, result.Segments.Count), (0, result.KeyframeTicks.Count), (-1, result.HitSegment(500, 52)));
        Null(result.DraftMarkerX);
    }
}
