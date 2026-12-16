using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ClipVault.Editing;

namespace ClipVault.Controls;

/// <summary>
/// 自绘时间轴：
///  - 单击：ScrubStarted（精确 seek + 播放）→ 松手 ScrubCompleted
///  - 拖拽：节流触发 ScrubPreview（关键帧快速 seek），松手 ScrubCompleted（精确 seek）
///  - 关键帧刻度由 Keyframes 提供，仅作视觉参考与拖拽预览
///  - 剪辑模式：ThumbnailStrip 缩略图条 + Segments 片段区间叠加 + 播放头贯穿缩略图条
/// </summary>
public sealed class TimelineControl : Control
{
    public static readonly StyledProperty<double> DurationProperty =
        AvaloniaProperty.Register<TimelineControl, double>(nameof(Duration));

    public static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<TimelineControl, double>(nameof(Position));

    public static readonly StyledProperty<IReadOnlyList<double>?> KeyframesProperty =
        AvaloniaProperty.Register<TimelineControl, IReadOnlyList<double>?>(nameof(Keyframes));

    public static readonly StyledProperty<bool> IsScrubbingProperty =
        AvaloniaProperty.Register<TimelineControl, bool>(nameof(IsScrubbing));

    public static readonly StyledProperty<Bitmap?> ThumbnailStripProperty =
        AvaloniaProperty.Register<TimelineControl, Bitmap?>(nameof(ThumbnailStrip));

    public static readonly StyledProperty<IReadOnlyList<SegmentRange>?> SegmentsProperty =
        AvaloniaProperty.Register<TimelineControl, IReadOnlyList<SegmentRange>?>(nameof(Segments));

    public double Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public double Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public IReadOnlyList<double>? Keyframes
    {
        get => GetValue(KeyframesProperty);
        set => SetValue(KeyframesProperty, value);
    }

    public bool IsScrubbing
    {
        get => GetValue(IsScrubbingProperty);
        private set => SetValue(IsScrubbingProperty, value);
    }

    /// <summary>剪辑台缩略图条（预抽拼图）；为 null 时保持普通播放时间轴外观。</summary>
    public Bitmap? ThumbnailStrip
    {
        get => GetValue(ThumbnailStripProperty);
        set => SetValue(ThumbnailStripProperty, value);
    }

    /// <summary>剪辑台已规划的片段区间（叠加高亮）。</summary>
    public IReadOnlyList<SegmentRange>? Segments
    {
        get => GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubPreview;
    public event Action<double>? ScrubCompleted;

    private const double PadX = 12;
    private const int PreviewIntervalMs = 70;

    // 单一色源：从 Theme/Tokens.axaml 读取，与 XAML 共用 alias token。
    private static IBrush Token(string key) =>
        Application.Current is { } app && app.TryGetResource(key, null, out var value) && value is IBrush brush
            ? brush
            : Brushes.Transparent;

    private static readonly IBrush TrackBrush = Token("TrackBrush");
    private static readonly IBrush HoverTrackBrush = Token("Track.Hover");
    private static readonly IBrush ProgressBrush = Token("AccentBrush");
    private static readonly IBrush KeyframeBrush = Token("Accent.Muted");
    private static readonly IBrush KnobBrush = Brushes.White;
    private static readonly IBrush KnobRingBrush = Token("Accent.Light");
    private static readonly IBrush SegmentFillBrush = Token("Timeline.SegmentFill");
    private static readonly IBrush StripBackBrush = Token("Bg.Deep");
    private static readonly IBrush PlayheadBrush = Token("Timeline.Playhead");
    private static readonly Pen SegmentPen = new Pen(Token("Accent.Deep"), 1.4);
    private static readonly Pen StripKeyframePen = new Pen(Token("Timeline.StripKeyframe"), 1);
    private static readonly Pen PlayheadPen = new Pen(PlayheadBrush, 1.2);

    private bool _dragging;
    private bool _hover;
    private double _dragSeconds;
    private double _lastPreviewSeconds;
    private long _lastPreviewTick;

    static TimelineControl()
    {
        AffectsRender<TimelineControl>(
            DurationProperty, PositionProperty, KeyframesProperty, IsScrubbingProperty,
            ThumbnailStripProperty, SegmentsProperty);
    }

    public TimelineControl()
    {
        Focusable = false;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    private double UsableWidth => Math.Max(1, Bounds.Width - PadX * 2);

    private double SecondsToX(double s)
    {
        var d = Duration;
        double f = d > 0 ? Math.Clamp(s / d, 0, 1) : 0;
        return PadX + f * UsableWidth;
    }

    private double XToSeconds(double x)
    {
        var d = Duration;
        if (d <= 0) return 0;
        return Math.Clamp((x - PadX) / UsableWidth, 0, 1) * d;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 2 * PadX || h <= 0) return;

        var strip = ThumbnailStrip;
        bool hasStrip = strip != null && h >= 44;
        double stripTop = 2;
        double stripH = hasStrip ? Math.Min(44, h - 24) : 0;
        var stripRect = hasStrip ? new Rect(PadX, stripTop, w - PadX * 2, stripH) : default;
        double cy = hasStrip ? h - 11 : h * 0.5 + 2;
        const double trackH = 6;
        double d = Duration;

        if (hasStrip)
        {
            // 缩略图条背景 + 图像（按比例铺满宽度，垂直居中裁剪）
            context.DrawRectangle(StripBackBrush, null, stripRect, 4, 4);
            using (context.PushClip(new RoundedRect(stripRect, 4)))
            {
                var stripBitmap = strip!;
                double imgH = stripRect.Width * stripBitmap.PixelSize.Height / Math.Max(1, stripBitmap.PixelSize.Width);
                double drawTop = stripRect.Y + (stripRect.Height - imgH) / 2;
                context.DrawImage(stripBitmap, new Rect(0, 0, stripBitmap.PixelSize.Width, stripBitmap.PixelSize.Height),
                    new Rect(stripRect.X, drawTop, stripRect.Width, Math.Max(stripRect.Height, imgH)));
            }
            context.DrawRectangle(null, new Pen(TrackBrush, 1), stripRect, 4, 4);

            // 片段区间叠加到缩略图条
            var segs = Segments;
            if (segs != null && d > 0)
            {
                foreach (var seg in segs)
                {
                    if (seg.End <= seg.Start) continue;
                    double x1 = SecondsToX(seg.Start);
                    double x2 = SecondsToX(seg.End);
                    if (x2 - x1 < 1) continue;
                    var r = new Rect(x1, stripRect.Y, x2 - x1, stripRect.Height);
                    context.DrawRectangle(SegmentFillBrush, SegmentPen, r, 2, 2);
                }
            }

            // 关键帧刻度（叠在缩略图条底部）
            var kfs = Keyframes;
            if (kfs is { Count: > 0 } && kfs.Count <= 6000 && d > 0)
            {
                foreach (var kf in kfs)
                {
                    if (kf < 0 || kf > d) continue;
                    double x = Math.Round(SecondsToX(kf)) + 0.5;
                    context.DrawLine(StripKeyframePen,
                        new Point(x, stripRect.Y + stripRect.Height - 6), new Point(x, stripRect.Y + stripRect.Height));
                }
            }
        }

        var trackRect = new Rect(PadX, cy - trackH / 2, w - PadX * 2, trackH);
        context.DrawRectangle(_hover || _dragging ? HoverTrackBrush : TrackBrush, null, trackRect, 3, 3);

        if (d <= 0) return;

        var segsNoStrip = Segments;
        if (!hasStrip && segsNoStrip != null)
        {
            foreach (var seg in segsNoStrip)
            {
                if (seg.End <= seg.Start) continue;
                double x1 = SecondsToX(seg.Start);
                double x2 = SecondsToX(seg.End);
                if (x2 - x1 < 1) continue;
                context.DrawRectangle(SegmentFillBrush, SegmentPen, new Rect(x1, cy - 9, x2 - x1, 18), 2, 2);
            }
        }

        if (!hasStrip)
        {
            var kfs = Keyframes;
            if (kfs is { Count: > 0 } && kfs.Count <= 6000)
            {
                var kfPen = new Pen(KeyframeBrush, 1.2);
                double top = cy - 11, bottom = cy + 9;
                foreach (var kf in kfs)
                {
                    if (kf < 0 || kf > d) continue;
                    double x = Math.Round(SecondsToX(kf)) + 0.5;
                    context.DrawLine(kfPen, new Point(x, top), new Point(x, bottom));
                }
            }
        }

        double sec = _dragging ? _dragSeconds : Math.Clamp(Position, 0, d);
        double px = SecondsToX(sec);
        double fillW = px - PadX;
        if (fillW > 0.5)
            context.DrawRectangle(ProgressBrush, null, new Rect(PadX, cy - trackH / 2, fillW, trackH), 3, 3);

        if (hasStrip)
        {
            context.DrawLine(PlayheadPen, new Point(px, stripRect.Y), new Point(px, stripRect.Y + stripRect.Height));
        }

        context.DrawEllipse(KnobRingBrush, null, new Point(px, cy), 9, 9);
        context.DrawEllipse(KnobBrush, null, new Point(px, cy), 6, 6);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        _hover = true;
        InvalidateVisual();
        base.OnPointerEntered(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _hover = false;
        InvalidateVisual();
        base.OnPointerExited(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Duration <= 0) return;
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;

        _dragging = true;
        IsScrubbing = true;
        e.Pointer.Capture(this);

        _dragSeconds = XToSeconds(pt.Position.X);
        _lastPreviewSeconds = _dragSeconds;
        _lastPreviewTick = Environment.TickCount64;

        ScrubStarted?.Invoke(_dragSeconds);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;

        var pt = e.GetCurrentPoint(this);
        double prev = _dragSeconds;
        _dragSeconds = XToSeconds(pt.Position.X);
        if (Math.Abs(_dragSeconds - prev) < 1e-6) return;

        InvalidateVisual();
        long now = Environment.TickCount64;
        if (now - _lastPreviewTick >= PreviewIntervalMs && Math.Abs(_dragSeconds - _lastPreviewSeconds) >= 0.01)
        {
            _lastPreviewTick = now;
            _lastPreviewSeconds = _dragSeconds;
            ScrubPreview?.Invoke(_dragSeconds);
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;

        var pt = e.GetCurrentPoint(this);
        _dragSeconds = XToSeconds(pt.Position.X);
        _dragging = false;
        IsScrubbing = false;
        e.Pointer.Capture(null);

        ScrubCompleted?.Invoke(_dragSeconds);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragging)
        {
            _dragging = false;
            IsScrubbing = false;
            InvalidateVisual();
        }
    }
}
