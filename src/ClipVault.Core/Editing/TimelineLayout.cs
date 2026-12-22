using ClipVault.Config;

namespace ClipVault.Editing;

/// <summary>时间轴视口快照：来自 <see cref="TimelineViewport"/> 的只读值，保证布局计算不受可变状态影响。</summary>
public readonly record struct TimelineViewSnapshot(double Duration, double ViewStart, double ViewEnd, double Span, bool IsZoomed)
{
    public static TimelineViewSnapshot From(TimelineViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        return new(viewport.Duration, viewport.ViewStart, viewport.ViewEnd, viewport.Span, viewport.IsZoomed);
    }
}

public readonly record struct TimelineStripSnapshot(
    bool HasFullStrip, bool HasPartialFrames, double StripStart, double StripEnd, double PartialStart, double PartialEnd);

public sealed record TimelineLayoutInput
{
    public double Width { get; init; }
    public double Height { get; init; }
    public TimelineViewSnapshot View { get; init; }
    public TimelineStripSnapshot Strip { get; init; }
    public IReadOnlyList<SegmentRange>? Segments { get; init; }
    public IReadOnlyList<double>? Keyframes { get; init; }
    public bool ShowKeyframes { get; init; }
    public double DraftStart { get; init; } = double.NaN;
    public bool ShowThumbnails { get; init; } = true;
    public bool ShowWaveform { get; init; }
    /// <summary>目标声波带高度（DIP）；0 表示沿用旧版自动高度（测试与旧调用兼容）。</summary>
    public double WaveformHeight { get; init; }
    /// <summary>是否生成低透明度关键帧密度带（不再把关键帧画成贯穿进度条的长线）。</summary>
    public bool ShowKeyframeDensity { get; init; }
}

public readonly record struct TimelineSegmentBox
{
    public int SegmentIndex { get; init; }
    public int LabelIndex { get; init; }
    public int GenerationIndex { get; init; }
    public int ColorSlot { get; init; }
    /// <summary>覆盖次序（z 序）：数值越大越靠上（后画），由生成序号升序排名得出；绘制与标签可见性共用这一份次序。</summary>
    public int Z { get; init; }
    public bool IsSelected { get; init; }
    public bool Visible { get; init; }
    public double RawX1 { get; init; }
    public double RawX2 { get; init; }
    public double BoxX { get; init; }
    public double BoxY { get; init; }
    public double BoxWidth { get; init; }
    public double BoxHeight { get; init; }
    public bool ShowLabel { get; init; }
    public double LabelX { get; init; }
    public double LabelY { get; init; }
    public double? StartHandleX { get; init; }
    public double? EndHandleX { get; init; }
}

public sealed class TimelineLayoutResult
{
    private readonly double _duration, _viewStart, _span, _padX, _usableWidth;

    internal TimelineLayoutResult(TimelineLayoutInput input, double padX, double usableWidth)
    {
        _duration = double.IsFinite(input.View.Duration) && input.View.Duration > 0 ? input.View.Duration : 0;
        _viewStart = double.IsNaN(input.View.ViewStart) ? 0 : input.View.ViewStart;
        _span = double.IsFinite(input.View.Span) && input.View.Span > 0 ? input.View.Span : 0;
        (_padX, _usableWidth) = (padX, usableWidth);
    }

    public bool IsEmpty { get; init; }
    public bool HasDuration { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double PadX { get; init; }
    public double UsableWidth { get; init; }
    public double TrackX { get; init; }
    public double TrackY { get; init; }
    public double TrackWidth { get; init; }
    public double TrackHeight { get; init; }
    public double TrackTop { get; init; }
    public double TrackBottom { get; init; }
    public bool ShowStrip { get; init; }
    public bool ShowFullStrip { get; init; }
    public bool ShowPartialStrip { get; init; }
    public bool StripRangeMatches { get; init; }
    public bool ShowWaveform { get; init; }
    public double StripX { get; init; }
    public double StripY { get; init; }
    public double StripWidth { get; init; }
    public double StripHeight { get; init; }
    public double StripStart { get; init; }
    public double StripEnd { get; init; }
    public double PartialStripStart { get; init; }
    public double PartialStripEnd { get; init; }
    public double WaveformX { get; init; }
    public double WaveformY { get; init; }
    public double WaveformWidth { get; init; }
    public double WaveformHeight { get; init; }
    public double SegmentAreaX { get; init; }
    public double SegmentAreaY { get; init; }
    public double SegmentAreaWidth { get; init; }
    public double SegmentAreaHeight { get; init; }
    public double DraftAreaY { get; init; }
    public double DraftAreaHeight { get; init; }
    public bool HasOverlap { get; init; }
    public IReadOnlyList<TimelineSegmentBox> Segments { get; init; } = Array.Empty<TimelineSegmentBox>();
    public IReadOnlyList<float> KeyframeTicks { get; init; } = Array.Empty<float>();
    /// <summary>关键帧密度带：每桶归一化强度（0..1），桶宽 <see cref="TimelineLayout.KeyframeDensityBucketWidth"/>，从时间轴左内边距起算。</summary>
    public IReadOnlyList<float> KeyframeDensity { get; init; } = Array.Empty<float>();
    public double? DraftMarkerX { get; init; }

    public double SecondsToX(double seconds) => _padX + (_span > 0 ? (seconds - _viewStart) / _span : 0) * _usableWidth;

    public double XToSeconds(double x)
    {
        if (_duration <= 0 || _span <= 0) return 0;
        double fraction = _usableWidth > 0 ? (x - _padX) / _usableWidth : 0;
        return _viewStart + Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * _span;
    }

    /// <summary>片段命中：单轨框 Y 方向 ±<see cref="TimelineLayout.HitPadding"/> 容差；重叠时优先已选中，其次覆盖次序最靠上（生成序号最大即最新创建），再按输入顺序靠后者。</summary>
    public int HitSegment(double x, double y)
    {
        if (!HasDuration) return -1;
        int best = -1, bestGeneration = int.MinValue;
        bool bestSelected = false;
        for (int i = 0; i < Segments.Count; i++)
        {
            var box = Segments[i];
            if (!box.Visible || y < box.BoxY - TimelineLayout.HitPadding || y > box.BoxY + box.BoxHeight + TimelineLayout.HitPadding) continue;
            if (x < box.BoxX || x > box.BoxX + box.BoxWidth) continue;
            bool better = best < 0 || (box.IsSelected && !bestSelected) || (box.IsSelected == bestSelected && box.GenerationIndex >= bestGeneration);
            if (!better) continue;
            (best, bestSelected, bestGeneration) = (box.SegmentIndex, box.IsSelected, box.GenerationIndex);
        }
        return best;
    }
}

public static class TimelineLayout
{
    public const double PadX = 12, HitPadding = 2, MinKeyframeTickSpacingPx = 3, StripRangeToleranceSeconds = 0.08, KeyframeDensityBucketWidth = 4;
    private const double StripTop = 2, MaxStripHeight = 44, WaveformGap = 2,
        CompactWaveformHeight = 22;
    /// <summary>无媒体带时的最小剪辑台高度：仅保留进度轨与操作余量。</summary>
    public const double MinNoBandHeight = 48;
    /// <summary>进度+片段轨道：顶距 2 + 媒体带间隔 3 + 轨道 16 + 底距 3 = 24（与旧底部轨道区等高，缩略图/声波不被压缩）。</summary>
    public const double TrackHeight = 16, TrackBottomMargin = 3, TrackMediaGap = 3, TrackAreaHeight = StripTop + TrackMediaGap + TrackHeight + TrackBottomMargin;
    private const double NoStripDraftBandHeight = TrackHeight, MinBoxWidth = 0.5,
        MinLabelBandHeight = 12, MinLabelRawWidth = 20;
    private const double LabelRightMargin = 18, LabelOffsetX = 5, LabelOffsetY = 2, HandleHalfWidth = 1.5, KeyframeViewMarginSeconds = 0.01;
    private const double KeyframePixelMargin = 1, HitTolerance = 1e-6, LabelStartTolerance = 0.5, HandleEndOverflow = 1.5;

    public static TimelineLayoutResult Compute(TimelineLayoutInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        double width = Normalize(input.Width), height = Normalize(input.Height);
        double usableWidth = Math.Max(1, width - PadX * 2);
        var view = input.View;
        double viewStart = double.IsNaN(view.ViewStart) ? 0 : view.ViewStart, viewEnd = double.IsNaN(view.ViewEnd) ? 0 : view.ViewEnd;
        double span = double.IsNaN(view.Span) ? 0 : view.Span, duration = Normalize(view.Duration);
        if (width <= PadX * 2 || height <= 0)
            return new TimelineLayoutResult(input, PadX, usableWidth)
            {
                IsEmpty = true,
                Width = width,
                Height = height,
                PadX = PadX,
                UsableWidth = usableWidth,
            };

        var strip = input.Strip;
        bool stripRangeMatches = !view.IsZoomed
            || (Math.Abs(strip.StripStart - viewStart) <= StripRangeToleranceSeconds
                && Math.Abs(strip.StripEnd - viewEnd) <= StripRangeToleranceSeconds);
        bool stripEligible = input.ShowThumbnails && height >= MaxStripHeight && stripRangeMatches;
        bool showFullStrip = stripEligible && strip.HasFullStrip, showPartialStrip = stripEligible && !strip.HasFullStrip && strip.HasPartialFrames;
        bool showStrip = showFullStrip || showPartialStrip;

        double availableBand = height - TrackAreaHeight, stripHeight = 0, waveformHeight = 0;
        double requestedWave = input.WaveformHeight > 0 ? input.WaveformHeight : 0;
        if (showStrip)
        {
            bool both = input.ShowWaveform && availableBand >= MaxStripHeight + WaveformGap + AppConfig.MinWaveformHeight;
            stripHeight = both ? MaxStripHeight : Math.Min(MaxStripHeight, availableBand);
            if (both)
            {
                double cap = availableBand - MaxStripHeight - WaveformGap;
                waveformHeight = requestedWave > 0
                    ? Math.Min(Math.Max(AppConfig.MinWaveformHeight, requestedWave), cap)
                    : Math.Min(CompactWaveformHeight, cap);
            }
        }
        else if (input.ShowWaveform && availableBand >= AppConfig.MinWaveformHeight)
        {
            waveformHeight = requestedWave > 0
                ? Math.Min(Math.Max(AppConfig.MinWaveformHeight, requestedWave), availableBand)
                : Math.Min(MaxStripHeight, availableBand);
        }
        bool showWaveform = waveformHeight > 0;

        double stripX = PadX, stripY = StripTop, stripWidth = width - PadX * 2;
        double waveformX = PadX, waveformWidth = stripWidth, waveformY = showStrip ? StripTop + stripHeight + WaveformGap : StripTop;
        bool hasBand = showStrip || showWaveform;
        double mediaBottom = hasBand ? (showWaveform ? waveformY + waveformHeight : stripY + stripHeight) : 0;
        double trackX = PadX, trackWidth = width - PadX * 2, trackHeight = TrackHeight,
            trackY = hasBand ? height - TrackBottomMargin - trackHeight / 2 : height * 0.5 + 2,
            trackTop = trackY - trackHeight / 2, trackBottom = trackY + trackHeight / 2;
        bool hasDuration = duration > 0;
        double segmentAreaX = 0, segmentAreaY = 0, segmentAreaWidth = 0, segmentAreaHeight = 0, draftAreaY = 0, draftAreaHeight = 0;
        IReadOnlyList<TimelineSegmentBox> boxes = Array.Empty<TimelineSegmentBox>();
        IReadOnlyList<float> ticks = Array.Empty<float>();
        IReadOnlyList<float> density = Array.Empty<float>();
        bool overlap = false;
        double? draftMarkerX = null;
        if (hasDuration)
        {
            // 片段只画在进度+片段轨道内（缩略图带与声波带不再被片段蒙层覆盖）
            (segmentAreaX, segmentAreaY, segmentAreaWidth, segmentAreaHeight) = (PadX, trackTop, stripWidth, trackHeight);
            (draftAreaY, draftAreaHeight) = hasBand
                ? (StripTop, mediaBottom - StripTop)
                : (trackTop, NoStripDraftBandHeight);
            boxes = BuildSegments(input.Segments, segmentAreaX, segmentAreaY, segmentAreaWidth, segmentAreaHeight,
                viewStart, span, PadX, usableWidth, out overlap);
            var keyframes = KeyframeIndex.Create(input.Keyframes);
            ticks = BuildKeyframeTicks(keyframes, input.ShowKeyframes, duration, viewStart, viewEnd, span, PadX, usableWidth,
                stripX + stripWidth);
            if (input.ShowKeyframes && input.ShowKeyframeDensity)
                density = BuildKeyframeDensity(keyframes, duration, viewStart, viewEnd, span, PadX, usableWidth);
            if (!double.IsNaN(input.DraftStart) && input.DraftStart >= viewStart - HitTolerance && input.DraftStart <= viewEnd + HitTolerance)
                draftMarkerX = Math.Clamp(SecondsToX(input.DraftStart, viewStart, span, PadX, usableWidth),
                    segmentAreaX, segmentAreaX + segmentAreaWidth);
        }

        return new TimelineLayoutResult(input, PadX, usableWidth)
        {
            IsEmpty = false,
            HasDuration = hasDuration,
            Width = width,
            Height = height,
            PadX = PadX,
            UsableWidth = usableWidth,
            TrackX = trackX,
            TrackY = trackY,
            TrackWidth = trackWidth,
            TrackHeight = TrackHeight,
            TrackTop = trackTop,
            TrackBottom = trackBottom,
            ShowStrip = showStrip,
            ShowFullStrip = showFullStrip,
            ShowPartialStrip = showPartialStrip,
            StripRangeMatches = stripRangeMatches,
            ShowWaveform = showWaveform,
            StripX = stripX,
            StripY = stripY,
            StripWidth = stripWidth,
            StripHeight = stripHeight,
            StripStart = strip.StripStart,
            StripEnd = strip.StripEnd,
            PartialStripStart = strip.PartialStart,
            PartialStripEnd = strip.PartialEnd,
            WaveformX = waveformX,
            WaveformY = waveformY,
            WaveformWidth = waveformWidth,
            WaveformHeight = waveformHeight,
            SegmentAreaX = segmentAreaX,
            SegmentAreaY = segmentAreaY,
            SegmentAreaWidth = segmentAreaWidth,
            SegmentAreaHeight = segmentAreaHeight,
            DraftAreaY = draftAreaY,
            DraftAreaHeight = draftAreaHeight,
            HasOverlap = overlap,
            Segments = boxes,
            KeyframeTicks = ticks,
            KeyframeDensity = density,
            DraftMarkerX = draftMarkerX,
        };
    }

    private static double Normalize(double value) => double.IsFinite(value) && value > 0 ? value : 0;

    /// <summary>剪辑台控制区高度：两带同开 = 缩略图带 + 间隔 + 声波带 + 进度轨区；单带与无带按几何下限取。声波高度先按配置区间收敛。</summary>
    public static double ComputeHeight(bool showThumbnails, bool showWaveform, double waveformHeight)
    {
        int bands = (showThumbnails ? 1 : 0) + (showWaveform ? 1 : 0);
        double wave = Math.Clamp(waveformHeight, AppConfig.MinWaveformHeight, AppConfig.MaxWaveformHeight);
        return bands switch
        {
            2 => MaxStripHeight + WaveformGap + wave + TrackAreaHeight,
            1 => showThumbnails
                ? MaxStripHeight + TrackAreaHeight
                : Math.Max(MaxStripHeight + TrackAreaHeight, wave + WaveformGap + TrackAreaHeight),
            _ => MinNoBandHeight,
        };
    }
    private static double SecondsToX(double seconds, double viewStart, double span, double padX, double usableWidth)
        => padX + (span > 0 ? (seconds - viewStart) / span : 0) * usableWidth;

    /// <summary>片段框：单轨覆盖——所有框同高同 Y，重叠部分由覆盖次序靠上的框盖住；标签只在左端未被更高层框盖住时显示。</summary>
    private static List<TimelineSegmentBox> BuildSegments(IReadOnlyList<SegmentRange>? segments, double areaX, double areaY, double areaW, double areaH,
        double viewStart, double span, double padX, double usableWidth, out bool overlap)
    {
        var boxes = new List<TimelineSegmentBox>();
        overlap = segments is not null && segments.Count > 0 && HasAnyOverlap(segments);
        if (segments is null || segments.Count == 0) return boxes;
        double boxHeight = areaH, maxX = areaX + areaW, maxHandleX = Math.Max(areaX, maxX - HandleHalfWidth * 2);
        for (int i = 0; i < segments.Count; i++)
        {
            SegmentRange seg = segments[i];
            double rawX1 = SecondsToX(seg.Start, viewStart, span, padX, usableWidth),
                rawX2 = SecondsToX(seg.End, viewStart, span, padX, usableWidth);
            double x1 = Math.Max(areaX, rawX1), x2 = Math.Min(maxX, rawX2);
            bool visible = seg.End > seg.Start && (x2 - x1) >= MinBoxWidth;
            bool showLabel = visible && boxHeight >= MinLabelBandHeight && rawX2 - rawX1 >= MinLabelRawWidth
                && rawX1 >= areaX - LabelStartTolerance && rawX1 <= maxX - LabelRightMargin;
            double? startHandle = null, endHandle = null;
            if (visible && seg.IsSelected)
            {
                if (rawX1 >= areaX - HandleHalfWidth && rawX1 <= maxX)
                    startHandle = Math.Clamp(rawX1 - HandleHalfWidth, areaX, maxHandleX);
                if (rawX2 >= areaX - HandleHalfWidth && rawX2 <= maxX + HandleEndOverflow)
                    endHandle = Math.Clamp(rawX2 - HandleHalfWidth, areaX, maxHandleX);
            }
            boxes.Add(new TimelineSegmentBox
            {
                SegmentIndex = i,
                LabelIndex = seg.Index,
                GenerationIndex = seg.GenerationIndex,
                ColorSlot = seg.ColorSlot,
                IsSelected = seg.IsSelected,
                Visible = visible,
                RawX1 = rawX1,
                RawX2 = rawX2,
                BoxX = Math.Min(x1, maxX),
                BoxY = areaY,
                BoxWidth = visible ? x2 - x1 : 0,
                BoxHeight = boxHeight,
                ShowLabel = showLabel,
                LabelX = rawX1 + LabelOffsetX,
                LabelY = areaY + LabelOffsetY,
                StartHandleX = startHandle,
                EndHandleX = endHandle,
            });
        }
        int[] zOrder = RankCoverageOrder(boxes);
        for (int i = 0; i < boxes.Count; i++)
            boxes[i] = boxes[i] with { Z = zOrder[i], ShowLabel = boxes[i].ShowLabel && !LeftEndCovered(boxes, i, zOrder) };
        return boxes;
    }

    /// <summary>覆盖次序：生成序号升序排名（同级按列表位置），排名越大越靠上；绘制顺序与标签可见性共用这一份次序。</summary>
    private static int[] RankCoverageOrder(List<TimelineSegmentBox> boxes)
    {
        var ranks = new int[boxes.Count];
        var order = Enumerable.Range(0, boxes.Count)
            .OrderBy(i => boxes[i].GenerationIndex).ThenBy(i => boxes[i].SegmentIndex).ToList();
        for (int rank = 0; rank < order.Count; rank++) ranks[order[rank]] = rank;
        return ranks;
    }

    /// <summary>框左端是否被更高层框盖住：标签画在框左端，被盖住时只显示最高层片段的序号，避免叠字与半截数字。</summary>
    private static bool LeftEndCovered(List<TimelineSegmentBox> boxes, int index, int[] zOrder)
    {
        double labelLeft = boxes[index].BoxX, labelRight = labelLeft + MinLabelRawWidth;
        for (int j = 0; j < boxes.Count; j++)
        {
            if (j == index || zOrder[j] <= zOrder[index] || !boxes[j].Visible) continue;
            if (boxes[j].BoxX <= labelRight && boxes[j].BoxX + boxes[j].BoxWidth >= labelLeft) return true;
        }
        return false;
    }

    /// <summary>是否存在片段重叠：重叠片段在时间轴上互相覆盖，导出仍按排列顺序拼接，重叠内容会重复出现。</summary>
    public static bool HasAnyOverlap(IReadOnlyList<SegmentRange> segs)
    {
        for (int i = 0; i < segs.Count; i++)
            for (int j = i + 1; j < segs.Count; j++)
                if (Math.Min(segs[i].End, segs[j].End) - Math.Max(segs[i].Start, segs[j].Start) > HitTolerance) return true;
        return false;
    }

    private static List<float> BuildKeyframeTicks(KeyframeIndex keyframes, bool showKeyframes, double duration, double viewStart, double viewEnd,
        double span, double padX, double usableWidth, double limitRight)
    {
        var ticks = new List<float>();
        if (!showKeyframes || keyframes.Count == 0) return ticks;
        double vStart = viewStart - KeyframeViewMarginSeconds, vEnd = viewEnd + KeyframeViewMarginSeconds;
        float lastX = float.NegativeInfinity;
        for (int i = keyframes.LowerBound(vStart); i < keyframes.Count; i++)
        {
            double kf = keyframes[i];
            if (kf > vEnd) break;
            if (kf < 0 || kf > duration) continue;
            float x = (float)Math.Round(SecondsToX(kf, viewStart, span, padX, usableWidth)) + 0.5f;
            if (x < PadX - KeyframePixelMargin || x > limitRight + KeyframePixelMargin || x - lastX < MinKeyframeTickSpacingPx) continue;
            lastX = x;
            ticks.Add(x);
        }
        return ticks;
    }

    private static IReadOnlyList<float> BuildKeyframeDensity(KeyframeIndex keyframes, double duration, double viewStart, double viewEnd,
        double span, double padX, double usableWidth)
    {
        if (keyframes.Count == 0 || usableWidth <= 0 || span <= 0) return new List<float>();
        int bucketCount = Math.Clamp((int)Math.Ceiling(usableWidth / KeyframeDensityBucketWidth), 1, 4096);
        var counts = new int[bucketCount];
        int maxCount = 0;
        double vStart = viewStart - KeyframeViewMarginSeconds, vEnd = viewEnd + KeyframeViewMarginSeconds;
        for (int i = keyframes.LowerBound(vStart); i < keyframes.Count; i++)
        {
            double kf = keyframes[i];
            if (kf > vEnd) break;
            if (kf < 0 || kf > duration) continue;
            double x = SecondsToX(kf, viewStart, span, padX, usableWidth);
            int bucket = Math.Clamp((int)((x - padX) / usableWidth * bucketCount), 0, bucketCount - 1);
            counts[bucket]++;
            if (counts[bucket] > maxCount) maxCount = counts[bucket];
        }
        if (maxCount == 0) return new List<float>();
        var density = new float[bucketCount];
        for (int i = 0; i < bucketCount; i++)
            density[i] = counts[i] == 0 ? 0f : (float)counts[i] / maxCount;
        return density;
    }
}
