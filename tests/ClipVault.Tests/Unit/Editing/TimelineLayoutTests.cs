using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>时间轴布局 module：缩略图带/声波带/轨道几何、秒/像素换算、片段单轨直接重叠框、命中优先级、关键帧刻度、待定起点标记与片段修饰。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class TimelineLayoutTests
{
    private const double DefaultWidth = 1000;
    private const double DefaultHeight = 100;

    private static TimelineViewSnapshot FitView()
        => new TimelineViewSnapshot(60, 0, 60, 60, false);

    private static TimelineViewSnapshot ZoomedView()
        => new TimelineViewSnapshot(60, 20, 25, 5, true);

    private static TimelineStripSnapshot NoStrip()
        => new TimelineStripSnapshot(false, false, 0, 0, 0, 0);

    private static TimelineStripSnapshot FullStrip(double start = 0, double end = 60)
        => new TimelineStripSnapshot(true, false, start, end, 0, 0);

    private static TimelineStripSnapshot PartialStrip(double start = 0, double end = 60)
        => new TimelineStripSnapshot(false, true, 0, 0, start, end);

    private static TimelineLayoutResult Compute(
        TimelineViewSnapshot view,
        TimelineStripSnapshot strip,
        double width = DefaultWidth,
        double height = DefaultHeight,
        IReadOnlyList<SegmentRange>? segments = null,
        IReadOnlyList<double>? keyframes = null,
        bool showKeyframes = false,
        double draftStart = double.NaN,
        bool showThumbnails = true,
        bool showWaveform = false)
    {
        return TimelineLayout.Compute(new TimelineLayoutInput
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
    }

    [TestMethod]
    public void EmptyWhenTooNarrowOrZeroHeight()
    {
        SegmentRange[] segments = [new SegmentRange(0, 60, 0)];
        double[] keyframes = [0, 30];

        TimelineLayoutResult narrow = Compute(
            FitView(),
            NoStrip(),
            width: 24,
            height: 100,
            segments: segments,
            keyframes: keyframes,
            showKeyframes: true,
            draftStart: 30);
        Assert.IsTrue(narrow.IsEmpty);
        Assert.AreEqual(-1, narrow.HitSegment(500, 52));
        Assert.AreEqual(0, narrow.Segments.Count);
        Assert.AreEqual(0, narrow.KeyframeTicks.Count);

        TimelineLayoutResult flat = Compute(FitView(), NoStrip(), width: 1000, height: 0);
        Assert.IsTrue(flat.IsEmpty);
        Assert.AreEqual(-1, flat.HitSegment(500, 52));
        Assert.AreEqual(0, flat.Segments.Count);

        TimelineLayoutResult normal = Compute(FitView(), NoStrip());
        Assert.IsFalse(normal.IsEmpty);
    }

    [TestMethod]
    public void NoStripLayoutFitsTrackAndConvertsUnzoomedCoordinates()
    {
        TimelineLayoutResult result = Compute(FitView(), NoStrip());

        Assert.IsFalse(result.IsEmpty);
        Assert.IsTrue(result.HasDuration);
        Assert.IsFalse(result.ShowStrip);
        Assert.AreEqual(12, result.PadX, 1e-9);
        Assert.AreEqual(976, result.UsableWidth, 1e-9);
        Assert.AreEqual(12, result.TrackX, 1e-9);
        Assert.AreEqual(976, result.TrackWidth, 1e-9);
        Assert.AreEqual(6, result.TrackHeight, 1e-9);
        Assert.AreEqual(52, result.TrackY, 1e-9);
        Assert.AreEqual(43, result.SegmentAreaY, 1e-9);
        Assert.AreEqual(18, result.SegmentAreaHeight, 1e-9);
        Assert.AreEqual(42, result.DraftAreaY, 1e-9);
        Assert.AreEqual(20, result.DraftAreaHeight, 1e-9);

        Assert.AreEqual(12, result.SecondsToX(0), 1e-9);
        Assert.AreEqual(500, result.SecondsToX(30), 1e-9);
        Assert.AreEqual(988, result.SecondsToX(60), 1e-9);
        Assert.AreEqual(0, result.XToSeconds(12), 1e-9);
        Assert.AreEqual(30, result.XToSeconds(500), 1e-9);
        Assert.AreEqual(60, result.XToSeconds(988), 1e-9);
        Assert.AreEqual(0, result.XToSeconds(-100), 1e-9);
        Assert.AreEqual(60, result.XToSeconds(2000), 1e-9);
    }

    [TestMethod]
    public void FullStripLayoutScalesHeightAndHidesBelowMinimum()
    {
        TimelineLayoutResult full = Compute(FitView(), FullStrip(0, 60));
        Assert.IsTrue(full.ShowStrip);
        Assert.IsTrue(full.ShowFullStrip);
        Assert.IsFalse(full.ShowPartialStrip);
        Assert.IsTrue(full.StripRangeMatches);
        Assert.AreEqual(12, full.StripX, 1e-9);
        Assert.AreEqual(2, full.StripY, 1e-9);
        Assert.AreEqual(976, full.StripWidth, 1e-9);
        Assert.AreEqual(44, full.StripHeight, 1e-9);
        Assert.AreEqual(89, full.TrackY, 1e-9);
        Assert.AreEqual(2, full.SegmentAreaY, 1e-9);
        Assert.AreEqual(44, full.SegmentAreaHeight, 1e-9);
        Assert.AreEqual(2, full.DraftAreaY, 1e-9);
        Assert.AreEqual(44, full.DraftAreaHeight, 1e-9);

        TimelineLayoutResult medium = Compute(FitView(), FullStrip(0, 60), height: 50);
        Assert.IsTrue(medium.ShowStrip);
        Assert.AreEqual(26, medium.StripHeight, 1e-9);

        TimelineLayoutResult shortLayout = Compute(FitView(), FullStrip(0, 60), height: 43);
        Assert.IsFalse(shortLayout.ShowStrip);
        Assert.IsFalse(shortLayout.ShowFullStrip);
        Assert.AreEqual(23.5, shortLayout.TrackY, 1e-9);
        Assert.AreEqual(14.5, shortLayout.SegmentAreaY, 1e-9);
    }

    [TestMethod]
    public void PartialStripShowsOnlyWithoutFullStripAndFullStripWins()
    {
        TimelineLayoutResult partial = Compute(FitView(), PartialStrip());
        Assert.IsTrue(partial.ShowStrip);
        Assert.IsTrue(partial.ShowPartialStrip);
        Assert.IsFalse(partial.ShowFullStrip);

        TimelineLayoutResult both = Compute(
            FitView(),
            new TimelineStripSnapshot(true, true, 0, 60, 0, 60));
        Assert.IsTrue(both.ShowStrip);
        Assert.IsFalse(both.ShowPartialStrip);
        Assert.IsTrue(both.ShowFullStrip);

        TimelineLayoutResult none = Compute(
            FitView(),
            new TimelineStripSnapshot(false, false, 0, 60, 0, 0));
        Assert.IsFalse(none.ShowStrip);
        Assert.IsFalse(none.ShowFullStrip);
        Assert.IsFalse(none.ShowPartialStrip);
    }

    [TestMethod]
    public void ZoomedStripRangeMismatchHidesStripAndMovesHitBand()
    {
        SegmentRange[] segments = [new SegmentRange(20, 25, 0)];

        TimelineLayoutResult mismatched = Compute(
            ZoomedView(),
            FullStrip(0, 60),
            segments: segments);
        Assert.IsFalse(mismatched.StripRangeMatches);
        Assert.IsFalse(mismatched.ShowStrip);
        Assert.AreEqual(52, mismatched.TrackY, 1e-9);
        Assert.AreEqual(-1, mismatched.HitSegment(250, 10));
        Assert.AreEqual(0, mismatched.HitSegment(250, 52));

        TimelineLayoutResult matched = Compute(
            ZoomedView(),
            FullStrip(20, 25),
            segments: segments);
        Assert.IsTrue(matched.StripRangeMatches);
        Assert.IsTrue(matched.ShowStrip);
        Assert.AreEqual(89, matched.TrackY, 1e-9);
        Assert.AreEqual(0, matched.HitSegment(250, 20));
        Assert.AreEqual(-1, matched.HitSegment(250, 52));
    }

    [TestMethod]
    public void StripRangeToleranceBoundaryMatchesAtTolerance()
    {
        TimelineLayoutResult within = Compute(ZoomedView(), FullStrip(20.08, 25));
        Assert.IsTrue(within.StripRangeMatches);
        Assert.IsTrue(within.ShowStrip);
        Assert.AreEqual(89, within.TrackY, 1e-9);

        TimelineLayoutResult beyond = Compute(ZoomedView(), FullStrip(20.09, 25));
        Assert.IsFalse(beyond.StripRangeMatches);
        Assert.IsFalse(beyond.ShowStrip);
        Assert.AreEqual(52, beyond.TrackY, 1e-9);
    }

    [TestMethod]
    public void ZoomedLayoutMapsSecondsAndClampsCoordinates()
    {
        TimelineLayoutResult result = Compute(ZoomedView(), NoStrip());

        Assert.AreEqual(12, result.SecondsToX(20), 1e-9);
        Assert.AreEqual(500, result.SecondsToX(22.5), 1e-9);
        Assert.AreEqual(988, result.SecondsToX(25), 1e-9);
        Assert.AreEqual(22.5, result.XToSeconds(500), 1e-9);
        Assert.AreEqual(20, result.XToSeconds(-50), 1e-9);
        Assert.AreEqual(25, result.XToSeconds(2000), 1e-9);
        Assert.AreEqual(-1940, result.SecondsToX(10), 1e-9);
        Assert.IsTrue(result.SecondsToX(10) < 0);
    }

    [TestMethod]
    public void NonOverlappingSegmentsShareSingleLaneAndClipToBand()
    {
        SegmentRange[] segments =
        [
            new SegmentRange(0, 10, 0),
            new SegmentRange(20, 30, 1),
            new SegmentRange(70, 80, 2),
        ];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        Assert.IsFalse(result.HasOverlap);
        Assert.AreEqual(3, result.Segments.Count);

        TimelineSegmentBox first = result.Segments[0];
        Assert.AreEqual(0, first.SegmentIndex);
        Assert.AreEqual(0, first.Lane);
        Assert.IsTrue(first.Visible);
        Assert.AreEqual(43, first.BoxY, 1e-9);
        Assert.AreEqual(18, first.BoxHeight, 1e-9);
        Assert.AreEqual(12, first.BoxX, 1e-9);
        Assert.AreEqual(976.0 * 10 / 60, first.BoxWidth, 1e-6);

        TimelineSegmentBox second = result.Segments[1];
        Assert.AreEqual(1, second.SegmentIndex);
        Assert.AreEqual(0, second.Lane);
        Assert.IsTrue(second.Visible);
        Assert.AreEqual(43, second.BoxY, 1e-9);
        Assert.AreEqual(18, second.BoxHeight, 1e-9);
        Assert.AreEqual(12 + 976.0 * 20 / 60, second.BoxX, 1e-6);
        Assert.AreEqual(976.0 * 10 / 60, second.BoxWidth, 1e-6);

        TimelineSegmentBox offscreen = result.Segments[2];
        Assert.AreEqual(2, offscreen.SegmentIndex);
        Assert.AreEqual(0, offscreen.Lane);
        Assert.IsFalse(offscreen.Visible);
        Assert.AreEqual(988, offscreen.BoxX, 1e-6);
        Assert.AreEqual(0, offscreen.BoxWidth, 1e-6);
    }

    [TestMethod]
    public void OverlappingSegmentsShareSingleLaneDirectlyAndKeepLabels()
    {
        SegmentRange[] segments =
        [
            new SegmentRange(0, 30, 0, false, 1, 1),
            new SegmentRange(10, 20, 1, false, 2, 2),
            new SegmentRange(40, 50, 2, false, 3, 3),
        ];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        Assert.IsTrue(result.HasOverlap);
        Assert.AreEqual(3, result.Segments.Count);
        Assert.AreEqual(0, result.Segments[0].Lane);
        Assert.AreEqual(0, result.Segments[1].Lane);
        Assert.AreEqual(0, result.Segments[2].Lane);
        Assert.AreEqual(18, result.Segments[0].BoxHeight, 1e-9);
        Assert.AreEqual(18, result.Segments[1].BoxHeight, 1e-9);
        Assert.AreEqual(18, result.Segments[2].BoxHeight, 1e-9);
        Assert.AreEqual(43, result.Segments[0].BoxY, 1e-9);
        Assert.AreEqual(43, result.Segments[1].BoxY, 1e-9);
        Assert.AreEqual(43, result.Segments[2].BoxY, 1e-9);
        Assert.IsTrue(result.Segments[0].ShowLabel);
        Assert.IsTrue(result.Segments[1].ShowLabel);
        Assert.AreEqual(1, result.Segments[0].GenerationIndex);
        Assert.AreEqual(2, result.Segments[1].GenerationIndex);
        Assert.AreEqual(2, result.Segments[1].ColorSlot);
    }

    [TestMethod]
    public void HitTestWithoutOverlapUsesDrawBoxAndVerticalPadding()
    {
        SegmentRange[] segments =
        [
            new SegmentRange(0, 10, 0),
            new SegmentRange(20, 30, 1),
        ];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        Assert.AreEqual(0, result.HitSegment(50, 41));
        Assert.AreEqual(0, result.HitSegment(50, 63));
        Assert.AreEqual(-1, result.HitSegment(50, 40.9));
        Assert.AreEqual(-1, result.HitSegment(50, 63.1));
        Assert.AreEqual(0, result.HitSegment(12, 52));
        Assert.AreEqual(0, result.HitSegment(174.6, 52));
        Assert.AreEqual(-1, result.HitSegment(175, 52));
        Assert.AreEqual(-1, result.HitSegment(11, 52));
        Assert.AreEqual(1, result.HitSegment(400, 52));
        Assert.AreEqual(-1, result.HitSegment(600, 52));
    }

    [TestMethod]
    public void HitTestWithOverlapPrefersSelectedThenNewestGeneration()
    {
        SegmentRange[] segments =
        [
            new SegmentRange(0, 30, 0, false, 1, 1),
            new SegmentRange(10, 20, 1, false, 5, 2),
            new SegmentRange(40, 50, 2, false, 2, 3),
        ];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        // 同一点同时落在 gen1 与 gen5 的 X 范围：命中生成序号更大的（最新创建）
        Assert.AreEqual(1, result.HitSegment(250, 52));
        Assert.AreEqual(1, result.HitSegment(250, 45));
        Assert.AreEqual(-1, result.HitSegment(250, 40));
        Assert.AreEqual(-1, result.HitSegment(250, 65));
        Assert.AreEqual(-1, result.HitSegment(600, 45));
        Assert.AreEqual(2, result.HitSegment(700, 45));

        // 旧片段被选中时优先命中选中片段
        SegmentRange[] withSelected =
        [
            new SegmentRange(0, 30, 0, true, 1, 1),
            new SegmentRange(10, 40, 1, false, 5, 2),
        ];
        TimelineLayoutResult selectedResult = Compute(FitView(), NoStrip(), segments: withSelected);
        Assert.AreEqual(0, selectedResult.HitSegment(250, 52));
        Assert.AreEqual(0, selectedResult.HitSegment(50, 52));
        // 选中片段未覆盖、但未选中片段覆盖的位置仍命中未选中片段
        Assert.AreEqual(1, selectedResult.HitSegment(600, 52));
        Assert.AreEqual(-1, selectedResult.HitSegment(700, 52));
    }

    [TestMethod]
    public void KeyframeTicksEmptyWhenHiddenOrMissing()
    {
        double[] keyframes = [0, 2, 4, 6, 8, 10];

        TimelineLayoutResult hidden = Compute(
            FitView(),
            NoStrip(),
            keyframes: keyframes,
            showKeyframes: false);
        Assert.AreEqual(0, hidden.KeyframeTicks.Count);

        TimelineLayoutResult missing = Compute(FitView(), NoStrip(), showKeyframes: true);
        Assert.AreEqual(0, missing.KeyframeTicks.Count);
    }

    [TestMethod]
    public void KeyframeTicksUnzoomedAreHalfPixelAndAscending()
    {
        double[] keyframes = [0, 2, 4, 6, 8, 10];
        TimelineLayoutResult result = Compute(
            FitView(),
            NoStrip(),
            keyframes: keyframes,
            showKeyframes: true);
        double[] expected = [12.5, 45.5, 77.5, 110.5, 142.5, 175.5];

        Assert.AreEqual(expected.Length, result.KeyframeTicks.Count);
        for (int i = 0; i < result.KeyframeTicks.Count; i++)
        {
            float tick = result.KeyframeTicks[i];
            Assert.IsTrue((double)tick >= 12);
            Assert.IsTrue((double)tick <= 988);
            Assert.AreEqual(0.5, (double)tick - Math.Floor((double)tick), 1e-4);
            Assert.AreEqual(expected[i], (double)tick, 1e-4);
            if (i > 0)
            {
                Assert.IsTrue(result.KeyframeTicks[i] > result.KeyframeTicks[i - 1]);
            }
        }
    }

    [TestMethod]
    public void KeyframeTicksZoomedMapToViewportCoordinates()
    {
        double[] keyframes = [19.98, 20, 22.5, 25, 25.02];
        TimelineLayoutResult result = Compute(
            ZoomedView(),
            NoStrip(),
            keyframes: keyframes,
            showKeyframes: true);

        Assert.AreEqual(3, result.KeyframeTicks.Count);
        Assert.AreEqual(12.5, (double)result.KeyframeTicks[0], 1e-4);
        Assert.AreEqual(500.5, (double)result.KeyframeTicks[1], 1e-4);
        Assert.AreEqual(988.5, (double)result.KeyframeTicks[2], 1e-4);
    }

    [TestMethod]
    public void KeyframeTickTimeMarginIsLimitedByPixelMarginAtEdges()
    {
        double[] justBefore = [19.995];
        TimelineLayoutResult left = Compute(
            ZoomedView(),
            NoStrip(),
            keyframes: justBefore,
            showKeyframes: true);
        Assert.AreEqual(1, left.KeyframeTicks.Count);
        Assert.AreEqual(11.5, (double)left.KeyframeTicks[0], 1e-4);

        double[] justAfter = [25.01];
        TimelineLayoutResult right = Compute(
            ZoomedView(),
            NoStrip(),
            keyframes: justAfter,
            showKeyframes: true);
        Assert.AreEqual(0, right.KeyframeTicks.Count);
    }

    [TestMethod]
    public void KeyframeTicksAreThinnedAtThreePixelSpacing()
    {
        double[] keyframes = [0, 0.05, 0.1, 0.2];
        TimelineLayoutResult result = Compute(
            FitView(),
            NoStrip(),
            keyframes: keyframes,
            showKeyframes: true);

        Assert.AreEqual(2, result.KeyframeTicks.Count);
        Assert.AreEqual(12.5, (double)result.KeyframeTicks[0], 1e-4);
        Assert.AreEqual(15.5, (double)result.KeyframeTicks[1], 1e-4);
    }

    [TestMethod]
    public void KeyframeTicksOutsideZeroToDurationAreIgnored()
    {
        double[] keyframes = [-1, -0.005, 0, 30, 60, 60.005, 61];
        TimelineLayoutResult result = Compute(
            FitView(),
            NoStrip(),
            keyframes: keyframes,
            showKeyframes: true);

        Assert.AreEqual(3, result.KeyframeTicks.Count);
        Assert.AreEqual(12.5, (double)result.KeyframeTicks[0], 1e-4);
        Assert.AreEqual(500.5, (double)result.KeyframeTicks[1], 1e-4);
        Assert.AreEqual(988.5, (double)result.KeyframeTicks[2], 1e-4);
    }

    [TestMethod]
    public void DraftMarkerHiddenWhenNaNOrOutsideViewport()
    {
        TimelineLayoutResult nan = Compute(FitView(), NoStrip(), draftStart: double.NaN);
        Assert.IsNull(nan.DraftMarkerX);

        TimelineLayoutResult before = Compute(FitView(), NoStrip(), draftStart: -1);
        Assert.IsNull(before.DraftMarkerX);

        TimelineLayoutResult after = Compute(FitView(), NoStrip(), draftStart: 61);
        Assert.IsNull(after.DraftMarkerX);
    }

    [TestMethod]
    public void DraftMarkerMapsAndClampsInFitAndZoomedViewports()
    {
        TimelineLayoutResult fit = Compute(FitView(), NoStrip(), draftStart: 30);
        Assert.IsNotNull(fit.DraftMarkerX);
        Assert.AreEqual(500, fit.DraftMarkerX.Value, 1e-9);

        TimelineLayoutResult end = Compute(ZoomedView(), NoStrip(), draftStart: 25);
        Assert.IsNotNull(end.DraftMarkerX);
        Assert.AreEqual(988, end.DraftMarkerX.Value, 1e-9);

        TimelineLayoutResult start = Compute(ZoomedView(), NoStrip(), draftStart: 20);
        Assert.IsNotNull(start.DraftMarkerX);
        Assert.AreEqual(12, start.DraftMarkerX.Value, 1e-9);

        double edge = 20 - 1e-6;
        TimelineLayoutResult atEdge = Compute(ZoomedView(), NoStrip(), draftStart: edge);
        Assert.IsNotNull(atEdge.DraftMarkerX);
        Assert.AreEqual(12, atEdge.DraftMarkerX.Value, 1e-9);
    }

    [TestMethod]
    public void SelectedSegmentShowsLabelAndClampedHandles()
    {
        SegmentRange[] segments = [new SegmentRange(0, 60, 0, IsSelected: true)];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        TimelineSegmentBox box = result.Segments[0];
        Assert.IsTrue(box.ShowLabel);
        Assert.AreEqual(17, box.LabelX, 1e-9);
        Assert.AreEqual(45, box.LabelY, 1e-9);
        Assert.IsNotNull(box.StartHandleX);
        Assert.AreEqual(12, box.StartHandleX.Value, 1e-9);
        Assert.IsNotNull(box.EndHandleX);
        Assert.AreEqual(985, box.EndHandleX.Value, 1e-9);
    }

    [TestMethod]
    public void UnselectedSegmentHasNoHandles()
    {
        SegmentRange[] segments = [new SegmentRange(0, 60, 0)];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        TimelineSegmentBox box = result.Segments[0];
        Assert.IsTrue(box.ShowLabel);
        Assert.IsNull(box.StartHandleX);
        Assert.IsNull(box.EndHandleX);
    }

    [TestMethod]
    public void LabelIndexUsesSegmentRangeIndexWhileSegmentIndexIsListPosition()
    {
        SegmentRange[] segments =
        [
            new SegmentRange(0, 10, 7),
            new SegmentRange(20, 30, 9),
        ];
        TimelineLayoutResult result = Compute(FitView(), NoStrip(), segments: segments);

        Assert.AreEqual(0, result.Segments[0].SegmentIndex);
        Assert.AreEqual(7, result.Segments[0].LabelIndex);
        Assert.AreEqual(1, result.Segments[1].SegmentIndex);
        Assert.AreEqual(9, result.Segments[1].LabelIndex);
    }

    [TestMethod]
    public void WaveformBandStacksBelowStripAtHeight96AndFillsBandAlone()
    {
        TimelineLayoutResult both = Compute(
            FitView(),
            FullStrip(0, 60),
            height: 96,
            showThumbnails: true,
            showWaveform: true);
        Assert.IsTrue(both.ShowStrip);
        Assert.IsTrue(both.ShowWaveform);
        Assert.AreEqual(44, both.StripHeight, 1e-9);
        Assert.AreEqual(22, both.WaveformHeight, 1e-9);
        Assert.AreEqual(48, both.WaveformY, 1e-9);
        Assert.AreEqual(68, both.SegmentAreaHeight, 1e-9);
        Assert.AreEqual(85, both.TrackY, 1e-9);
        Assert.AreEqual(12, both.WaveformX, 1e-9);
        Assert.AreEqual(976, both.WaveformWidth, 1e-9);

        TimelineLayoutResult waveOnly = Compute(
            FitView(),
            NoStrip(),
            height: 68,
            showThumbnails: true,
            showWaveform: true);
        Assert.IsFalse(waveOnly.ShowStrip);
        Assert.IsTrue(waveOnly.ShowWaveform);
        Assert.AreEqual(44, waveOnly.WaveformHeight, 1e-9);
        Assert.AreEqual(2, waveOnly.WaveformY, 1e-9);
        Assert.AreEqual(44, waveOnly.SegmentAreaHeight, 1e-9);
        Assert.AreEqual(57, waveOnly.TrackY, 1e-9);
    }

    [TestMethod]
    public void DisabledThumbnailsHideStripAndCollapseBandSpace()
    {
        SegmentRange[] segments = [new SegmentRange(0, 60, 1, false, 1, 1)];
        TimelineLayoutResult hidden = Compute(
            FitView(),
            FullStrip(0, 60),
            height: 68,
            segments: segments,
            showThumbnails: false,
            showWaveform: false);
        Assert.IsFalse(hidden.ShowStrip);
        Assert.IsFalse(hidden.ShowFullStrip);
        Assert.IsFalse(hidden.ShowWaveform);
        Assert.AreEqual(36, hidden.TrackY, 1e-9);
        Assert.AreEqual(27, hidden.SegmentAreaY, 1e-9);
        Assert.AreEqual(18, hidden.SegmentAreaHeight, 1e-9);
        Assert.AreEqual(0, hidden.StripHeight, 1e-9);
        Assert.AreEqual(0, hidden.WaveformHeight, 1e-9);

        TimelineLayoutResult waveOnly = Compute(
            FitView(),
            FullStrip(0, 60),
            height: 50,
            showThumbnails: false,
            showWaveform: true);
        Assert.IsFalse(waveOnly.ShowStrip);
        Assert.IsTrue(waveOnly.ShowWaveform);
        Assert.AreEqual(26, waveOnly.WaveformHeight, 1e-9);
        Assert.AreEqual(39, waveOnly.TrackY, 1e-9);
    }

    [TestMethod]
    public void ZeroDurationLayoutHasNoContentButIsNotEmpty()
    {
        var view = new TimelineViewSnapshot(0, 0, 0, 0, false);
        SegmentRange[] segments = [new SegmentRange(0, 60, 0)];
        double[] keyframes = [0, 30];
        TimelineLayoutResult result = Compute(
            view,
            FullStrip(0, 0),
            segments: segments,
            keyframes: keyframes,
            showKeyframes: true,
            draftStart: 30);

        Assert.IsFalse(result.IsEmpty);
        Assert.IsFalse(result.HasDuration);
        Assert.AreEqual(0, result.Segments.Count);
        Assert.AreEqual(0, result.KeyframeTicks.Count);
        Assert.IsNull(result.DraftMarkerX);
        Assert.AreEqual(-1, result.HitSegment(500, 52));
    }
}
