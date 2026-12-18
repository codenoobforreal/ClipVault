using ClipVault.Editing;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace ClipVault.Win.Controls;

/// <summary>
/// Win2D 自绘时间轴（Avalonia TimelineControl 的 WinUI 对应物）：
///  - 单击：ScrubStarted（精确 seek + 播放）→ 松手 ScrubCompleted
///  - 拖拽：节流触发 ScrubPreview（关键帧快速 seek），松手 ScrubCompleted（精确 seek）
///  - 关键帧刻度由 Keyframes 提供，仅作视觉参考与拖拽预览
///  - 剪辑模式：ThumbnailStrip 缩略图条 + Segments 片段区间叠加 + 播放头贯穿缩略图条
/// 所有色值来自 Theme/Tokens.xaml，与 XAML 共用同一套 token。
/// </summary>
public sealed partial class TimelineCanvas : UserControl
{
    private const double PadX = 12;
    private const int PreviewIntervalMs = 70;

    private readonly CanvasControl _canvas;
    private Color _trackColor;
    private Color _hoverTrackColor;
    private Color _progressColor;
    private Color _keyframeColor;
    private Color _knobColor;
    private Color _knobRingColor;
    private Color _segmentFillColor;
    private Color _segmentOutlineColor;
    private Color _stripBackColor;
    private Color _stripKeyframeColor;
    private Color _playheadColor;
    private float _cornerRadius = 4f;

    private double _duration;
    private double _position;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();
    private IReadOnlyList<SegmentRange>? _segments;
    private CanvasBitmap? _strip;
    private int _stripVersion;
    private bool _dragging;
    private bool _hover;
    private uint _activePointerId;
    private double _dragSeconds;
    private double _lastPreviewSeconds;
    private long _lastPreviewTick;

    public TimelineCanvas()
    {
        // 透明背景保证空白区域也能命中指针事件（子画布可能不参与命中测试）
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _canvas = new CanvasControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _canvas.Draw += OnDraw;
        Content = _canvas;
        IsTabStop = true;
        UseSystemFocusVisuals = true;

        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += OnPointerCanceled;
        PointerCaptureLost += OnPointerCaptureLost;
        KeyDown += OnKeyDown;
        ActualThemeChanged += (_, _) => LoadPalette();
        LoadPalette();
    }

    /// <summary>从应用资源解析调色板与圆角；主题变化时重新读取并重绘。</summary>
    private void LoadPalette()
    {
        ResourceDictionary tokens = ResolveTokenDictionary();
        _trackColor = ColorOf(tokens, "TrackBrush");
        _hoverTrackColor = ColorOf(tokens, "Track.Hover");
        _progressColor = ColorOf(tokens, "AccentBrush");
        _keyframeColor = ColorOf(tokens, "Accent.Muted");
        _knobColor = ColorOf(tokens, "Playhead");
        _knobRingColor = ColorOf(tokens, "Accent.Light");
        _segmentFillColor = ColorOf(tokens, "Timeline.SegmentFill");
        _segmentOutlineColor = ColorOf(tokens, "Accent.Deep");
        _stripBackColor = ColorOf(tokens, "Bg.Deep");
        _stripKeyframeColor = ColorOf(tokens, "Timeline.StripKeyframe");
        _playheadColor = ColorOf(tokens, "Timeline.Playhead");
        _cornerRadius = 4f;
        if (tokens.TryGetValue("ControlCornerRadius", out object? corner) && corner is CornerRadius cr && cr.TopLeft > 0)
        {
            _cornerRadius = (float)cr.TopLeft;
        }
        Invalidate();
    }

    /// <summary>优先复用应用级资源（随主题资源更新）；应用资源尚未就绪时回退解析独立字典。</summary>
    private static ResourceDictionary ResolveTokenDictionary()
    {
        try
        {
            ResourceDictionary? app = Application.Current?.Resources;
            if (app is not null && app.TryGetValue("TrackBrush", out object? probe) && probe is SolidColorBrush)
            {
                return app;
            }
        }
        catch
        {
            // 应用资源尚未就绪时走独立字典回退
        }
        return new ResourceDictionary { Source = new Uri("ms-appx:///Theme/Tokens.xaml") };
    }

    public double Duration
    {
        get => _duration;
        set
        {
            if (_duration == value) return;
            _duration = value;
            Invalidate();
        }
    }

    public double Position
    {
        get => _position;
        set
        {
            if (_position == value) return;
            _position = value;
            Invalidate();
        }
    }

    public IReadOnlyList<double> Keyframes
    {
        get => _keyframes;
        set
        {
            _keyframes = value ?? Array.Empty<double>();
            Invalidate();
        }
    }

    /// <summary>剪辑台已规划的片段区间（叠加高亮）；为 null 时保持普通播放时间轴外观。</summary>
    public IReadOnlyList<SegmentRange>? Segments
    {
        get => _segments;
        set
        {
            _segments = value;
            Invalidate();
        }
    }

    /// <summary>剪辑台缩略图条是否已加载（未加载时保持普通播放时间轴外观）。</summary>
    public bool HasThumbnailStrip => _strip != null;

    public string StripPath { get; private set; } = "";

    public int StripPixelWidth => _strip is null ? 0 : (int)_strip.SizeInPixels.Width;

    public int StripPixelHeight => _strip is null ? 0 : (int)_strip.SizeInPixels.Height;

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubPreview;
    public event Action<double>? ScrubCompleted;

    /// <summary>加载剪辑台缩略图条（Win2D 位图，固定 96 DPI 便于按像素尺寸绘制）。</summary>
    public async Task<bool> LoadStripAsync(string path)
    {
        int version = ++_stripVersion;
        var bmp = await CanvasBitmap.LoadAsync(_canvas, path, 96f);
        if (version != _stripVersion)
        {
            bmp.Dispose();
            return false;
        }
        _strip?.Dispose();
        _strip = bmp;
        StripPath = path;
        Invalidate();
        return true;
    }

    public void ClearStrip()
    {
        _stripVersion++;
        _strip?.Dispose();
        _strip = null;
        StripPath = "";
        Invalidate();
    }

    /// <summary>窗口关闭时释放 Win2D 画布（解除 Draw 订阅并离树释放设备）。</summary>
    public void Detach()
    {
        _canvas.Draw -= OnDraw;
        try
        {
            _canvas.RemoveFromVisualTree();
        }
        catch
        {
            // 已离树或设备已释放时忽略
        }
        ClearStrip();
    }

    private static Color ColorOf(ResourceDictionary tokens, string key)
    {
        if (tokens.TryGetValue(key, out object? value) && value is SolidColorBrush brush)
        {
            Color c = brush.Color;
            byte a = (byte)Math.Round(c.A * brush.Opacity);
            return Color.FromArgb(a, c.R, c.G, c.B);
        }
        return Color.FromArgb(0, 0, 0, 0);
    }

    private double UsableWidth => Math.Max(1, ActualWidth - PadX * 2);

    private double SecondsToX(double s)
    {
        double d = _duration;
        double f = d > 0 ? Math.Clamp(s / d, 0, 1) : 0;
        return PadX + f * UsableWidth;
    }

    private double XToSeconds(double x)
    {
        double d = _duration;
        if (d <= 0) return 0;
        return Math.Clamp((x - PadX) / UsableWidth, 0, 1) * d;
    }

    private void Invalidate()
    {
        if (_canvas.IsLoaded)
        {
            _canvas.Invalidate();
        }
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        float w = (float)sender.ActualWidth;
        float h = (float)sender.ActualHeight;
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        if (w <= PadX * 2 || h <= 0) return;

        var strip = _strip;
        bool hasStrip = strip != null && h >= 44;
        float stripX = (float)PadX;
        float stripY = 2f;
        float stripW = w - (float)PadX * 2;
        float stripH = hasStrip ? Math.Min(44f, h - 24f) : 0f;
        var stripRect = new Rect(stripX, stripY, stripW, stripH);
        float cy = hasStrip ? h - 11f : h * 0.5f + 2f;
        const float trackH = 6f;
        float trackX = (float)PadX;
        float trackW = w - (float)PadX * 2;
        double d = _duration;

        if (strip != null && hasStrip)
        {
            // 缩略图条背景 + 图像（按比例铺满宽度，垂直居中裁剪）
            ds.FillRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _stripBackColor);
            using (ds.CreateLayer(1f, stripRect))
            {
                double iw = strip.Size.Width;
                double ih = strip.Size.Height;
                double imgH = stripW * ih / Math.Max(1, iw);
                double drawTop = stripY + (stripH - imgH) / 2;
                ds.DrawImage(strip,
                    new Rect(stripX, drawTop, stripW, Math.Max(stripH, imgH)),
                    new Rect(0, 0, iw, ih));
            }
            ds.DrawRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _trackColor, 1f);

            // 片段区间叠加到缩略图条
            var segs = _segments;
            if (segs != null && d > 0)
            {
                foreach (var seg in segs)
                {
                    if (seg.End <= seg.Start) continue;
                    float x1 = (float)SecondsToX(seg.Start);
                    float x2 = (float)SecondsToX(seg.End);
                    float sw = x2 - x1;
                    if (sw < 1f) continue;
                    ds.FillRoundedRectangle(x1, stripY, sw, stripH, _cornerRadius, _cornerRadius, _segmentFillColor);
                    ds.DrawRoundedRectangle(x1, stripY, sw, stripH, _cornerRadius, _cornerRadius, _segmentOutlineColor, 1.4f);
                }
            }

            // 关键帧刻度（叠在缩略图条底部）
            var kfs = _keyframes;
            if (kfs.Count > 0 && kfs.Count <= 6000 && d > 0)
            {
                float stripBottom = stripY + stripH;
                foreach (double kf in kfs)
                {
                    if (kf < 0 || kf > d) continue;
                    float x = (float)Math.Round(SecondsToX(kf)) + 0.5f;
                    ds.DrawLine(x, stripBottom - 6, x, stripBottom, _stripKeyframeColor, 1f);
                }
            }
        }

        float trackRadius = trackH / 2;
        ds.FillRoundedRectangle(trackX, cy - trackH / 2, trackW, trackH, trackRadius, trackRadius,
            _hover || _dragging ? _hoverTrackColor : _trackColor);

        if (d <= 0) return;

        var segsNoStrip = _segments;
        if (!hasStrip && segsNoStrip != null)
        {
            foreach (var seg in segsNoStrip)
            {
                if (seg.End <= seg.Start) continue;
                float x1 = (float)SecondsToX(seg.Start);
                float x2 = (float)SecondsToX(seg.End);
                float sw = x2 - x1;
                if (sw < 1f) continue;
                ds.FillRoundedRectangle(x1, cy - 9f, sw, 18f, _cornerRadius, _cornerRadius, _segmentFillColor);
                ds.DrawRoundedRectangle(x1, cy - 9f, sw, 18f, _cornerRadius, _cornerRadius, _segmentOutlineColor, 1.4f);
            }
        }

        if (!hasStrip)
        {
            var kfs = _keyframes;
            if (kfs.Count > 0 && kfs.Count <= 6000)
            {
                float top = cy - 11, bottom = cy + 9;
                foreach (double kf in kfs)
                {
                    if (kf < 0 || kf > d) continue;
                    float x = (float)Math.Round(SecondsToX(kf)) + 0.5f;
                    ds.DrawLine(x, top, x, bottom, _keyframeColor, 1.2f);
                }
            }
        }

        double sec = _dragging ? _dragSeconds : Math.Clamp(_position, 0, d);
        float px = (float)SecondsToX(sec);
        float fillW = px - trackX;
        if (fillW > 0.5f)
        {
            ds.FillRoundedRectangle(trackX, cy - trackH / 2, fillW, trackH, trackRadius, trackRadius, _progressColor);
        }

        if (hasStrip)
        {
            ds.DrawLine(px, stripY, px, stripY + stripH, _playheadColor, 1.2f);
        }

        ds.FillCircle(px, cy, 9f, _knobRingColor);
        ds.FillCircle(px, cy, 6f, _knobColor);
    }

    /// <summary>键盘操作：←/→ 步进 1 秒精确跳转（与点击落点同一 ScrubCompleted 通道），Home/End 跳到片头/片尾。</summary>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        _ = sender;
        if (_duration <= 0) return;
        double current = _dragging ? _dragSeconds : Math.Clamp(_position, 0, _duration);
        double target;
        switch (e.Key)
        {
            case VirtualKey.Left: target = Math.Max(0, current - 1); break;
            case VirtualKey.Right: target = Math.Min(_duration, current + 1); break;
            case VirtualKey.Home: target = 0; break;
            case VirtualKey.End: target = _duration; break;
            default: return;
        }
        _dragSeconds = target;
        ScrubCompleted?.Invoke(target);
        Invalidate();
        e.Handled = true;
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_hover) return;
        _hover = true;
        Invalidate();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_hover) return;
        _hover = false;
        Invalidate();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (_duration <= 0) return;
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;

        _dragging = true;
        _activePointerId = e.Pointer.PointerId;
        _dragSeconds = XToSeconds(pt.Position.X);
        _lastPreviewSeconds = _dragSeconds;
        _lastPreviewTick = Environment.TickCount64;
        _ = CapturePointer(e.Pointer);
        ScrubStarted?.Invoke(_dragSeconds);
        Invalidate();
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (!_dragging || e.Pointer.PointerId != _activePointerId) return;
        var pt = e.GetCurrentPoint(this);
        double prev = _dragSeconds;
        _dragSeconds = XToSeconds(pt.Position.X);
        if (Math.Abs(_dragSeconds - prev) < 1e-6) return;

        Invalidate();
        long now = Environment.TickCount64;
        if (now - _lastPreviewTick >= PreviewIntervalMs && Math.Abs(_dragSeconds - _lastPreviewSeconds) >= 0.01)
        {
            _lastPreviewTick = now;
            _lastPreviewSeconds = _dragSeconds;
            ScrubPreview?.Invoke(_dragSeconds);
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (!_dragging || e.Pointer.PointerId != _activePointerId) return;
        var pt = e.GetCurrentPoint(this);
        _dragSeconds = XToSeconds(pt.Position.X);
        _dragging = false;
        ReleasePointerCapture(e.Pointer);
        ScrubCompleted?.Invoke(_dragSeconds);
        Invalidate();
        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        CancelDrag();
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        CancelDrag();
    }

    private void CancelDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Invalidate();
    }
}
