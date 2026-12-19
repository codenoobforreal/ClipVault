namespace ClipVault.Editing;

/// <summary>时间轴视口快照：来自 <see cref="TimelineViewport"/> 的只读值，保证布局计算不受可变状态影响。</summary>
public readonly record struct TimelineViewSnapshot(
    double Duration,
    double ViewStart,
    double ViewEnd,
    double Span,
    bool IsZoomed)
{
    /// <summary>读取视口当前值作为快照。</summary>
    public static TimelineViewSnapshot From(TimelineViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        return new TimelineViewSnapshot(viewport.Duration, viewport.ViewStart, viewport.ViewEnd, viewport.Span, viewport.IsZoomed);
    }
}

/// <summary>时间轴缩略图条快照：是否已有整片条 / 渐进帧，以及整片条与渐进帧覆盖的时间区间。</summary>
public readonly record struct TimelineStripSnapshot(
    bool HasFullStrip,
    bool HasPartialFrames,
    double StripStart,
    double StripEnd,
    double PartialStart,
    double PartialEnd);

/// <summary>时间轴布局输入（单位为 DIP）：一次绘制或命中所需的全部状态。</summary>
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
}

/// <summary>单个片段的绘制框与命中框（像素坐标，已按时间轴带区裁剪）。</summary>
public readonly record struct TimelineSegmentBox
{
    public int SegmentIndex { get; init; }
    public int LabelIndex { get; init; }
    public int Lane { get; init; }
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

/// <summary>
/// 时间轴布局结果：绘制与命中共享同一份带区几何、轨道中心、双轨 lane 框、抽稀刻度、待定起点标记与秒/像素换算。
/// </summary>
public sealed class TimelineLayoutResult
{
    private readonly double _duration;
    private readonly double _viewStart;
    private readonly double _span;
    private readonly double _padX;
    private readonly double _usableWidth;

    internal TimelineLayoutResult(TimelineLayoutInput input, double padX, double usableWidth)
    {
        _duration = double.IsFinite(input.View.Duration) && input.View.Duration > 0 ? input.View.Duration : 0;
        _viewStart = double.IsNaN(input.View.ViewStart) ? 0 : input.View.ViewStart;
        _span = double.IsFinite(input.View.Span) && input.View.Span > 0 ? input.View.Span : 0;
        _padX = padX;
        _usableWidth = usableWidth;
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
    public bool ShowStrip { get; init; }
    public bool ShowFullStrip { get; init; }
    public bool ShowPartialStrip { get; init; }
    public bool StripRangeMatches { get; init; }
    public double StripX { get; init; }
    public double StripY { get; init; }
    public double StripWidth { get; init; }
    public double StripHeight { get; init; }
    public double StripStart { get; init; }
    public double StripEnd { get; init; }
    public double PartialStripStart { get; init; }
    public double PartialStripEnd { get; init; }
    public double SegmentAreaX { get; init; }
    public double SegmentAreaY { get; init; }
    public double SegmentAreaWidth { get; init; }
    public double SegmentAreaHeight { get; init; }
    public double DraftAreaY { get; init; }
    public double DraftAreaHeight { get; init; }
    public bool HasOverlap { get; init; }
    public IReadOnlyList<TimelineSegmentBox> Segments { get; init; } = Array.Empty<TimelineSegmentBox>();
    public IReadOnlyList<float> KeyframeTicks { get; init; } = Array.Empty<float>();
    public double? DraftMarkerX { get; init; }

    /// <summary>时间（秒）→ 时间轴像素 X；视口外返回范围外坐标，规则与 <see cref="TimelineViewport.TimeToFraction"/> 一致。</summary>
    public double SecondsToX(double seconds)
    {
        double fraction = _span > 0 ? (seconds - _viewStart) / _span : 0;
        return _padX + fraction * _usableWidth;
    }

    /// <summary>像素 X → 时间（秒），比例收敛到 [0,1]；时长为 0 或视口跨度为 0 时返回 0。</summary>
    public double XToSeconds(double x)
    {
        if (_duration <= 0 || _span <= 0) return 0;
        double fraction = _usableWidth > 0 ? (x - _padX) / _usableWidth : 0;
        if (double.IsNaN(fraction)) fraction = 0;
        return _viewStart + Math.Clamp(fraction, 0, 1) * _span;
    }

    /// <summary>
    /// 片段命中：取绘制用 lane 框（Y 方向 ±<see cref="TimelineLayout.HitPadding"/> 像素容差），
    /// 重叠时按绘制顺序逆序返回最上层片段；返回输入 <see cref="TimelineLayoutInput.Segments"/> 中的 0 起始下标，未命中 -1。
    /// </summary>
    public int HitSegment(double x, double y)
    {
        if (!HasDuration) return -1;
        for (int i = Segments.Count - 1; i >= 0; i--)
        {
            TimelineSegmentBox box = Segments[i];
            if (!box.Visible) continue;
            if (y < box.BoxY - TimelineLayout.HitPadding || y > box.BoxY + box.BoxHeight + TimelineLayout.HitPadding) continue;
            if (x >= box.BoxX && x <= box.BoxX + box.BoxWidth) return box.SegmentIndex;
        }
        return -1;
    }
}

/// <summary>
/// 时间轴几何 module：把 <see cref="TimelineLayoutInput"/> 一次算成 <see cref="TimelineLayoutResult"/>。
/// 带区几何（缩略图条带与轨道二选一）、秒/像素换算、片段双轨分配与裁剪框、关键帧刻度可见性与 3px 抽稀、
/// 待定起点标记位置与命中查询都集中在这里；绘制与命中读取同一结果，不再各自推导。
/// </summary>
public static class TimelineLayout
{
    /// <summary>时间轴左右内边距（DIP）。</summary>
    public const double PadX = 12;
    /// <summary>命中查询在片段 lane 框上下各放宽的像素数。</summary>
    public const double HitPadding = 2;
    /// <summary>关键帧刻度最小像素间距；小于该间距的刻度被抽稀。</summary>
    public const double MinKeyframeTickSpacingPx = 3;
    /// <summary>放大后缩略图条区间与视口起止的匹配容差（秒）。</summary>
    public const double StripRangeToleranceSeconds = 0.08;

    private const double StripTop = 2;
    private const double StripBottomMargin = 24;
    private const double MinStripHeight = 44;
    private const double MaxStripHeight = 44;
    private const double TrackHeight = 6;
    private const double NoStripSegmentBandHeight = 18;
    private const double NoStripDraftBandHeight = 20;
    private const double OverlapLaneGap = 2;
    private const double MinLaneHeight = 4;
    private const double MinBoxWidth = 0.5;
    private const double MinLabelLaneHeight = 12;
    private const double MinLabelRawWidth = 20;
    private const double LabelRightMargin = 18;
    private const double LabelOffsetX = 5;
    private const double LabelOffsetY = 2;
    private const double HandleHalfWidth = 1.5;
    private const double KeyframeViewMarginSeconds = 0.01;
    private const double KeyframePixelMargin = 1;
    private const double HitTolerance = 1e-6;
    private const double LabelStartTolerance = 0.5;
    private const double HandleEndOverflow = 1.5;

    /// <summary>计算时间轴布局；只产出几何，不触碰调色板、位图与输入控件的可变状态。</summary>
    public static TimelineLayoutResult Compute(TimelineLayoutInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        double width = Normalize(input.Width);
        double height = Normalize(input.Height);
        double usableWidth = Math.Max(1, width - PadX * 2);
        var view = input.View;
        double viewStart = double.IsNaN(view.ViewStart) ? 0 : view.ViewStart;
        double viewEnd = double.IsNaN(view.ViewEnd) ? 0 : view.ViewEnd;
        double span = double.IsNaN(view.Span) ? 0 : view.Span;
        double duration = Normalize(view.Duration);

        if (width <= PadX * 2 || height <= 0)
        {
            return new TimelineLayoutResult(input, PadX, usableWidth)
            {
                IsEmpty = true,
                Width = width,
                Height = height,
                PadX = PadX,
                UsableWidth = usableWidth,
            };
        }

        var strip = input.Strip;
        bool stripRangeMatches = !view.IsZoomed
            || (Math.Abs(strip.StripStart - viewStart) <= StripRangeToleranceSeconds
                && Math.Abs(strip.StripEnd - viewEnd) <= StripRangeToleranceSeconds);
        bool showFullStrip = strip.HasFullStrip && height >= MinStripHeight && stripRangeMatches;
        bool showPartialStrip = !strip.HasFullStrip && strip.HasPartialFrames && height >= MinStripHeight && stripRangeMatches;
        bool showStrip = showFullStrip || showPartialStrip;

        double stripX = PadX;
        double stripY = StripTop;
        double stripWidth = width - PadX * 2;
        double stripHeight = showStrip ? Math.Min(MaxStripHeight, height - StripBottomMargin) : 0;
        double trackX = PadX;
        double trackWidth = width - PadX * 2;
        double trackY = showStrip ? height - 11 : height * 0.5 + 2;
        bool hasDuration = duration > 0;

        if (!hasDuration)
        {
            return new TimelineLayoutResult(input, PadX, usableWidth)
            {
                IsEmpty = false,
                HasDuration = false,
                Width = width,
                Height = height,
                PadX = PadX,
                UsableWidth = usableWidth,
                TrackX = trackX,
                TrackY = trackY,
                TrackWidth = trackWidth,
                TrackHeight = TrackHeight,
                ShowStrip = showStrip,
                ShowFullStrip = showFullStrip,
                ShowPartialStrip = showPartialStrip,
                StripRangeMatches = stripRangeMatches,
                StripX = stripX,
                StripY = stripY,
                StripWidth = stripWidth,
                StripHeight = stripHeight,
                StripStart = strip.StripStart,
                StripEnd = strip.StripEnd,
                PartialStripStart = strip.PartialStart,
                PartialStripEnd = strip.PartialEnd,
            };
        }

        double segmentAreaX = PadX;
        double segmentAreaY = showStrip ? stripY : trackY - 9;
        double segmentAreaWidth = stripWidth;
        double segmentAreaHeight = showStrip ? stripHeight : NoStripSegmentBandHeight;
        double draftAreaY = showStrip ? stripY : trackY - 10;
        double draftAreaHeight = showStrip ? stripHeight : NoStripDraftBandHeight;

        var boxes = BuildSegments(
            input.Segments,
            segmentAreaX,
            segmentAreaY,
            segmentAreaWidth,
            segmentAreaHeight,
            viewStart,
            span,
            PadX,
            usableWidth,
            out bool overlap);

        List<float> ticks = BuildKeyframeTicks(
            input.Keyframes,
            input.ShowKeyframes,
            duration,
            viewStart,
            viewEnd,
            span,
            PadX,
            usableWidth,
            stripX + stripWidth);

        double? draftMarkerX = null;
        if (!double.IsNaN(input.DraftStart)
            && input.DraftStart >= viewStart - HitTolerance
            && input.DraftStart <= viewEnd + HitTolerance)
        {
            double dx = SecondsToX(input.DraftStart, viewStart, span, PadX, usableWidth);
            draftMarkerX = Math.Clamp(dx, segmentAreaX, segmentAreaX + segmentAreaWidth);
        }

        return new TimelineLayoutResult(input, PadX, usableWidth)
        {
            IsEmpty = false,
            HasDuration = true,
            Width = width,
            Height = height,
            PadX = PadX,
            UsableWidth = usableWidth,
            TrackX = trackX,
            TrackY = trackY,
            TrackWidth = trackWidth,
            TrackHeight = TrackHeight,
            ShowStrip = showStrip,
            ShowFullStrip = showFullStrip,
            ShowPartialStrip = showPartialStrip,
            StripRangeMatches = stripRangeMatches,
            StripX = stripX,
            StripY = stripY,
            StripWidth = stripWidth,
            StripHeight = stripHeight,
            StripStart = strip.StripStart,
            StripEnd = strip.StripEnd,
            PartialStripStart = strip.PartialStart,
            PartialStripEnd = strip.PartialEnd,
            SegmentAreaX = segmentAreaX,
            SegmentAreaY = segmentAreaY,
            SegmentAreaWidth = segmentAreaWidth,
            SegmentAreaHeight = segmentAreaHeight,
            DraftAreaY = draftAreaY,
            DraftAreaHeight = draftAreaHeight,
            HasOverlap = overlap,
            Segments = boxes,
            KeyframeTicks = ticks,
            DraftMarkerX = draftMarkerX,
        };
    }

    private static double Normalize(double value)
        => double.IsFinite(value) && value > 0 ? value : 0;

    private static double SecondsToX(double seconds, double viewStart, double span, double padX, double usableWidth)
    {
        double fraction = span > 0 ? (seconds - viewStart) / span : 0;
        return padX + fraction * usableWidth;
    }

    private static List<TimelineSegmentBox> BuildSegments(
        IReadOnlyList<SegmentRange>? segments,
        double areaX,
        double areaY,
        double areaW,
        double areaH,
        double viewStart,
        double span,
        double padX,
        double usableWidth,
        out bool overlap)
    {
        var boxes = new List<TimelineSegmentBox>();
        overlap = false;
        if (segments is null || segments.Count == 0) return boxes;

        int[] lanes = AssignLanes(segments, out overlap);
        double laneH = overlap ? Math.Max(MinLaneHeight, (areaH - OverlapLaneGap) / 2) : areaH;
        for (int i = 0; i < segments.Count; i++)
        {
            SegmentRange seg = segments[i];
            double rawX1 = SecondsToX(seg.Start, viewStart, span, padX, usableWidth);
            double rawX2 = SecondsToX(seg.End, viewStart, span, padX, usableWidth);
            double x1 = Math.Max(areaX, rawX1);
            double x2 = Math.Min(areaX + areaW, rawX2);
            bool visible = seg.End > seg.Start && (x2 - x1) >= MinBoxWidth;
            double boxX = Math.Min(x1, areaX + areaW);
            double boxWidth = visible ? x2 - x1 : 0;
            double laneY = areaY + lanes[i] * (laneH + OverlapLaneGap);
            bool showLabel = visible
                && laneH >= MinLabelLaneHeight
                && rawX2 - rawX1 >= MinLabelRawWidth
                && rawX1 >= areaX - LabelStartTolerance
                && rawX1 <= areaX + areaW - LabelRightMargin;

            double? startHandle = null;
            double? endHandle = null;
            if (visible && seg.IsSelected)
            {
                double maxHandleX = Math.Max(areaX, areaX + areaW - HandleHalfWidth * 2);
                if (rawX1 >= areaX - HandleHalfWidth && rawX1 <= areaX + areaW)
                {
                    startHandle = Math.Clamp(rawX1 - HandleHalfWidth, areaX, maxHandleX);
                }
                if (rawX2 >= areaX - HandleHalfWidth && rawX2 <= areaX + areaW + HandleEndOverflow)
                {
                    endHandle = Math.Clamp(rawX2 - HandleHalfWidth, areaX, maxHandleX);
                }
            }

            boxes.Add(new TimelineSegmentBox
            {
                SegmentIndex = i,
                LabelIndex = seg.Index,
                Lane = lanes[i],
                IsSelected = seg.IsSelected,
                Visible = visible,
                RawX1 = rawX1,
                RawX2 = rawX2,
                BoxX = boxX,
                BoxY = laneY,
                BoxWidth = boxWidth,
                BoxHeight = laneH,
                ShowLabel = showLabel,
                LabelX = rawX1 + LabelOffsetX,
                LabelY = laneY + LabelOffsetY,
                StartHandleX = startHandle,
                EndHandleX = endHandle,
            });
        }
        return boxes;
    }

    /// <summary>贪心分配 0/1 两条轨道：有重叠时上下错层半格；无重叠时单轨铺满。</summary>
    private static int[] AssignLanes(IReadOnlyList<SegmentRange> segs, out bool overlap)
    {
        int n = segs.Count;
        var lanes = new int[n];
        double lane0End = double.NegativeInfinity;
        double lane1End = double.NegativeInfinity;
        overlap = false;
        for (int i = 0; i < n; i++)
        {
            double s = segs[i].Start;
            double e = segs[i].End;
            int lane;
            if (s >= lane0End - HitTolerance)
            {
                lane = 0;
                lane0End = Math.Max(lane0End, e);
            }
            else if (s >= lane1End - HitTolerance)
            {
                lane = 1;
                lane1End = Math.Max(lane1End, e);
                overlap = true;
            }
            else
            {
                lane = lane0End <= lane1End ? 0 : 1;
                if (lane == 0) lane0End = Math.Max(lane0End, e);
                else lane1End = Math.Max(lane1End, e);
                overlap = true;
            }
            lanes[i] = lane;
        }
        return lanes;
    }

    private static List<float> BuildKeyframeTicks(
        IReadOnlyList<double>? keyframes,
        bool showKeyframes,
        double duration,
        double viewStart,
        double viewEnd,
        double span,
        double padX,
        double usableWidth,
        double limitRight)
    {
        var ticks = new List<float>();
        if (!showKeyframes || keyframes is null || keyframes.Count == 0) return ticks;

        double vStart = viewStart - KeyframeViewMarginSeconds;
        double vEnd = viewEnd + KeyframeViewMarginSeconds;
        int i = LowerBound(keyframes, vStart);
        float lastX = float.NegativeInfinity;
        for (; i < keyframes.Count; i++)
        {
            double kf = keyframes[i];
            if (kf > vEnd) break;
            if (kf < 0 || kf > duration) continue;
            float x = (float)Math.Round(SecondsToX(kf, viewStart, span, padX, usableWidth)) + 0.5f;
            if (x < PadX - KeyframePixelMargin || x > limitRight + KeyframePixelMargin) continue;
            if (x - lastX < MinKeyframeTickSpacingPx) continue;
            lastX = x;
            ticks.Add(x);
        }
        return ticks;
    }

    private static int LowerBound(IReadOnlyList<double> sorted, double value)
    {
        int lo = 0;
        int hi = sorted.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sorted[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
