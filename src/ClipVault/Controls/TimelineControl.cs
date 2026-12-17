using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ClipVault.Controls;

/// <summary>
/// 自绘时间轴：
///  - 单击：ScrubStarted（精确 seek + 播放）→ 松手 ScrubCompleted
///  - 拖拽：节流触发 ScrubPreview（关键帧快速 seek），松手 ScrubCompleted（精确 seek）
///  - 关键帧刻度由 Keyframes 提供，仅作视觉参考与拖拽预览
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

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubPreview;
    public event Action<double>? ScrubCompleted;

    private const double PadX = 12;
    private const int PreviewIntervalMs = 70;

    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.Parse("#2A313D"));
    private static readonly IBrush HoverTrackBrush = new SolidColorBrush(Color.Parse("#394352"));
    private static readonly IBrush ProgressBrush = new SolidColorBrush(Color.Parse("#3B82F6"));
    private static readonly IBrush KeyframeBrush = new SolidColorBrush(Color.Parse("#8792A6"));
    private static readonly IBrush KnobBrush = Brushes.White;
    private static readonly IBrush KnobRingBrush = new SolidColorBrush(Color.Parse("#93C5FD"));

    private bool _dragging;
    private bool _hover;
    private double _dragSeconds;
    private double _lastPreviewSeconds;
    private long _lastPreviewTick;

    static TimelineControl()
    {
        AffectsRender<TimelineControl>(DurationProperty, PositionProperty, KeyframesProperty, IsScrubbingProperty);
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

        double cy = h * 0.5 + 2;
        const double trackH = 6;
        var trackRect = new Rect(PadX, cy - trackH / 2, w - PadX * 2, trackH);
        context.DrawRectangle(_hover || _dragging ? HoverTrackBrush : TrackBrush, null, trackRect, 3, 3);

        double d = Duration;
        if (d <= 0) return;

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

        double sec = _dragging ? _dragSeconds : Math.Clamp(Position, 0, d);
        double px = SecondsToX(sec);
        double fillW = px - PadX;
        if (fillW > 0.5)
            context.DrawRectangle(ProgressBrush, null, new Rect(PadX, cy - trackH / 2, fillW, trackH), 3, 3);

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
