using ClipVault.Editing;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace ClipVault.Win.Controls;

/// <summary>
/// Win2D 自绘时间轴：
///  - 单击：ScrubStarted（精确 seek + 播放）→ 松手 ScrubCompleted
///  - 拖拽：节流触发 ScrubPreview（关键帧快速 seek），松手 ScrubCompleted（精确 seek）
///  - 关键帧刻度由 Keyframes 提供，仅作视觉参考与拖拽预览；按可视范围取样并按像素抽稀
///  - 剪辑模式：缩略图条（支持按视口区间重抽的区间条）+ 片段区间叠加（选中高亮/手柄、重叠错层、待定起点虚线）
///      + 播放头贯穿缩略图条；点击片段色块触发 SegmentClicked（只选中，不改变选中状态的其他点击仅 seek）
///  - 缩放视口：Ctrl+滚轮以指针为锚缩放，Shift+滚轮平移；1× 为整片适配
/// 所有色值来自 Theme/Tokens.xaml，与 XAML 共用同一套 token。
/// </summary>
public sealed partial class TimelineCanvas : UserControl
{
    private const double PadX = 12;
    private const int PreviewIntervalMs = 70;
    private const double ZoomStepFactor = 1.5;
    private const double WheelZoomFactor = 1.25;
    private const double MinKeyframeTickSpacingPx = 3.0;

    private readonly CanvasControl _canvas;
    private readonly TimelineViewport _viewport = new();
    private Color _trackColor;
    private Color _hoverTrackColor;
    private Color _progressColor;
    private Color _keyframeColor;
    private Color _knobColor;
    private Color _knobRingColor;
    private Color _segmentFillColor;
    private Color _segmentSelectedFillColor;
    private Color _segmentOutlineColor;
    private Color _stripBackColor;
    private Color _stripKeyframeColor;
    private Color _playheadColor;
    private Color _draftColor;
    private Color _labelColor;
    private float _cornerRadius = 4f;

    private double _duration;
    private double _position;
    private double _draftStart = double.NaN;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();
    private bool _showKeyframes;
    private IReadOnlyList<SegmentRange>? _segments;
    private CanvasBitmap? _strip;
    private CanvasBitmap?[]? _stripFrames;
    private int _stripFramesReady;
    private double _stripPartialStart;
    private double _stripPartialEnd;
    private double _stripStart;
    private double _stripEnd;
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
        PointerWheelChanged += OnPointerWheelChanged;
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
        _segmentSelectedFillColor = ColorOf(tokens, "Timeline.SegmentFillSelected");
        _segmentOutlineColor = ColorOf(tokens, "Accent.Deep");
        _stripBackColor = ColorOf(tokens, "Bg.Deep");
        _stripKeyframeColor = ColorOf(tokens, "Timeline.StripKeyframe");
        _playheadColor = ColorOf(tokens, "Timeline.Playhead");
        _draftColor = ColorOf(tokens, "Accent.Light");
        _labelColor = ColorOf(tokens, "Text.Primary");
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
            _viewport.Duration = value;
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

    /// <summary>关键帧刻度只在剪辑台显示；播放视图即使有缓存列表也不绘制。</summary>
    public bool ShowKeyframes
    {
        get => _showKeyframes;
        set
        {
            if (_showKeyframes == value) return;
            _showKeyframes = value;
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

    /// <summary>未选中片段时已按 I 设下的待定起点（NaN 表示无草稿）；绘制为虚线标记。</summary>
    public double DraftStart
    {
        get => _draftStart;
        set
        {
            double v = value;
            if (double.IsNaN(_draftStart) && double.IsNaN(v)) return;
            if (!double.IsNaN(_draftStart) && !double.IsNaN(v) && Math.Abs(_draftStart - v) < 1e-9) return;
            _draftStart = v;
            Invalidate();
        }
    }

    /// <summary>整片缩略图条是否已完整加载（缓存条或全部帧拼好）；渐进生成过程中为 false。</summary>
    public bool HasThumbnailStrip => _strip != null;

    /// <summary>渐进生成过程中已显示的帧数（0..10）；完整条加载后清零。</summary>
    public int PartialStripFramesReady => _stripFramesReady;

    /// <summary>时间轴是否已进入缩略图条外观（完整条或渐进生成的任一帧已就绪）。</summary>
    private bool HasStripVisual => _strip != null || (_stripFrames != null && _stripFramesReady > 0);

    public string StripPath { get; private set; } = "";

    public double StripStart => _stripStart;

    public double StripEnd => _stripEnd;

    public int StripPixelWidth => _strip is null ? 0 : (int)_strip.SizeInPixels.Width;

    public int StripPixelHeight => _strip is null ? 0 : (int)_strip.SizeInPixels.Height;

    // ---- 视口（缩放 / 平移） ----

    public double Zoom => _viewport.Zoom;

    public double MaxZoom => _viewport.MaxZoom;

    public double MinVisibleSpan => _viewport.Span;

    public double ViewStart => _viewport.ViewStart;

    public double ViewEnd => _viewport.ViewEnd;

    public bool IsZoomed => _viewport.IsZoomed;

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubPreview;
    public event Action<double>? ScrubCompleted;

    /// <summary>视口缩放或平移变化（按钮、滚轮、视口条与代码调用都会触发）。</summary>
    public event Action? ZoomChanged;

    /// <summary>点击时间轴上的片段色块（参数为 Segments 中的 0 起始下标）。</summary>
    public event Action<int>? SegmentClicked;

    /// <summary>设置缩放倍率（1 = 整片适配），保持 anchorSeconds 在视口中的相对位置；收敛到 [1, MaxZoom]。</summary>
    public void SetZoom(double zoom, double anchorSeconds)
    {
        _viewport.SetZoom(zoom, anchorSeconds);
        NotifyViewChanged();
    }

    public void ZoomBy(double factor, double anchorSeconds)
    {
        _viewport.ZoomBy(factor, anchorSeconds);
        NotifyViewChanged();
    }

    /// <summary>按钮放大：以播放头为锚（播放头不在视口内时用视口中心）。</summary>
    public void ZoomIn() => ZoomBy(ZoomStepFactor, StepAnchor());

    public void ZoomOut() => ZoomBy(1.0 / ZoomStepFactor, StepAnchor());

    public void ResetZoom()
    {
        _viewport.Reset();
        NotifyViewChanged();
    }

    /// <summary>按整片归一化位置平移视口（底部视口条拖动）。</summary>
    public void PanToFraction(double fraction)
    {
        _viewport.PanToFraction(fraction);
        NotifyViewChanged();
    }

    public void PanBy(double deltaSeconds)
    {
        _viewport.PanBy(deltaSeconds);
        NotifyViewChanged();
    }

    private double StepAnchor()
    {
        if (_position >= _viewport.ViewStart - 1e-6 && _position <= _viewport.ViewEnd + 1e-6) return _position;
        return (_viewport.ViewStart + _viewport.ViewEnd) * 0.5;
    }

    private void NotifyViewChanged()
    {
        Invalidate();
        ZoomChanged?.Invoke();
    }

    /// <summary>加载剪辑台缩略图条（Win2D 位图，固定 96 DPI 便于按像素尺寸绘制），覆盖 [stripStart, stripEnd]。</summary>
    public Task<bool> LoadStripAsync(string path) => LoadStripAsync(path, 0, _duration);

    /// <summary>加载覆盖 [stripStart, stripEnd] 的缩略图条（整片条或放大后的视口区间条）。</summary>
    public async Task<bool> LoadStripAsync(string path, double stripStart, double stripEnd)
    {
        int version = ++_stripVersion;
        var bmp = await CanvasBitmap.LoadAsync(_canvas, path, 96f);
        if (version != _stripVersion)
        {
            bmp.Dispose();
            return false;
        }
        _strip?.Dispose();
        DisposePartialFrames();
        _strip = bmp;
        _stripStart = stripStart;
        _stripEnd = stripEnd;
        StripPath = path;
        Invalidate();
        return true;
    }

    /// <summary>
    /// 渐进显示一帧缩略图：从 path 加载位图放到总帧数 totalFrames 中的 index 槽位，覆盖 [stripStart, stripEnd]。
    /// 完整缩略图条加载或 ClearStrip 后，旧的帧回调自动失效（版本号校验）。
    /// </summary>
    public async Task<bool> LoadStripFrameAsync(int index, int totalFrames, string path, double stripStart, double stripEnd)
    {
        if (index < 0 || totalFrames <= 0 || index >= totalFrames) return false;
        int version = _stripVersion;
        var bmp = await CanvasBitmap.LoadAsync(_canvas, path, 96f);
        if (version != _stripVersion)
        {
            bmp.Dispose();
            return false;
        }
        if (_stripFrames == null || _stripFrames.Length != totalFrames)
        {
            DisposePartialFrames();
            _stripFrames = new CanvasBitmap?[totalFrames];
        }
        if (_stripFrames[index] != null)
        {
            _stripFrames[index]!.Dispose();
        }
        else
        {
            _stripFramesReady++;
        }
        _stripFrames[index] = bmp;
        _stripPartialStart = stripStart;
        _stripPartialEnd = stripEnd;
        Invalidate();
        return true;
    }

    private void DisposePartialFrames()
    {
        if (_stripFrames != null)
        {
            foreach (var frame in _stripFrames) frame?.Dispose();
        }
        _stripFrames = null;
        _stripFramesReady = 0;
    }

    public void ClearStrip()
    {
        _stripVersion++;
        _strip?.Dispose();
        _strip = null;
        DisposePartialFrames();
        _stripStart = 0;
        _stripEnd = 0;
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
        return PadX + _viewport.TimeToFraction(s) * UsableWidth;
    }

    private double XToSeconds(double x)
    {
        if (_duration <= 0) return 0;
        return _viewport.FractionToTime((x - PadX) / UsableWidth);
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
        var partialFrames = strip == null ? _stripFrames : null;
        // 放大后整片条与视口不再对应：不拉伸旧缩略图，等区间条就绪再显示
        const double StripRangeTolerance = 0.08;
        bool stripRangeMatches = !_viewport.IsZoomed
            || (Math.Abs(_stripStart - _viewport.ViewStart) <= StripRangeTolerance
                && Math.Abs(_stripEnd - _viewport.ViewEnd) <= StripRangeTolerance);
        bool hasFullStrip = strip != null && h >= 44 && stripRangeMatches;
        bool hasPartialStrip = partialFrames != null && _stripFramesReady > 0 && h >= 44 && stripRangeMatches;
        bool hasStrip = hasFullStrip || hasPartialStrip;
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

        if (d <= 0)
        {
            float radius = trackH / 2;
            ds.FillRoundedRectangle(trackX, cy - trackH / 2, trackW, trackH, radius, radius, _trackColor);
            return;
        }

        if (hasStrip)
        {
            // 缩略图条背景 + 图像（按时间映射到视口，只绘制落在缩略图条区域内的部分）
            ds.FillRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _stripBackColor);
            if (hasFullStrip && strip != null)
            {
                double iw = strip.Size.Width;
                double ih = strip.Size.Height;
                double fullX = SecondsToX(_stripStart);
                double fullW = SecondsToX(_stripEnd) - fullX;
                if (fullW > 1 && fullX < stripX + stripW && fullX + fullW > stripX)
                {
                    double destH = Math.Max(stripH, ih * (fullW / Math.Max(1, iw)));
                    double drawTop = stripY + (stripH - destH) / 2;
                    using (ds.CreateLayer(1f, stripRect))
                    {
                        ds.DrawImage(strip,
                            new Rect(fullX, drawTop, fullW, destH),
                            new Rect(0, 0, iw, ih));
                    }
                }
            }
            else if (partialFrames != null)
            {
                DrawPartialStrip(ds, partialFrames, stripRect, stripY, stripH);
            }
            ds.DrawRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _trackColor, 1f);

            // 片段区间叠加到缩略图条（重叠错层 + 选中高亮/手柄 + 序号标签）
            var segs = _segments;
            if (segs != null && segs.Count > 0)
            {
                DrawSegments(ds, segs, stripX, stripY, stripW, stripH);
            }

            DrawDraftMarker(ds, stripX, stripY, stripW, stripH);

            // 关键帧刻度（仅剪辑台，叠在缩略图条底部）：只画可视范围并按像素间距抽稀
            if (_showKeyframes)
            {
                DrawKeyframeTicks(ds, stripY + stripH - 6f, stripY + stripH, stripX + stripW, _stripKeyframeColor, 1f);
            }
        }

        float trackRadius = trackH / 2;
        ds.FillRoundedRectangle(trackX, cy - trackH / 2, trackW, trackH, trackRadius, trackRadius,
            _hover || _dragging ? _hoverTrackColor : _trackColor);

        var segsNoStrip = _segments;
        if (!hasStrip && segsNoStrip != null && segsNoStrip.Count > 0)
        {
            DrawSegments(ds, segsNoStrip, stripX, cy - 9f, stripW, 18f);
        }
        if (!hasStrip)
        {
            DrawDraftMarker(ds, stripX, cy - 10f, stripW, 20f);
            if (_showKeyframes)
            {
                DrawKeyframeTicks(ds, cy - 11f, cy + 9f, stripX + stripW, _keyframeColor, 1.2f);
            }
        }

        // 播放头：在视口外时不画旋钮/贯穿线，避免暗示边缘位置；进度填充只画到播放头（视口内）
        double sec = _dragging ? _dragSeconds : Math.Clamp(_position, 0, d);
        if (sec >= _viewport.ViewStart - 1e-6 && sec <= _viewport.ViewEnd + 1e-6)
        {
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
    }

    /// <summary>绘制渐进到达的缩略图帧：每帧绘制在自己均匀时间槽内，未就绪的槽位保留背景色。</summary>
    private void DrawPartialStrip(CanvasDrawingSession ds, CanvasBitmap?[] frames, Rect stripRect, float stripY, float stripH)
    {
        double span = _stripPartialEnd - _stripPartialStart;
        if (span <= 0 || frames.Length == 0) return;
        double fullX = SecondsToX(_stripPartialStart);
        double fullW = SecondsToX(_stripPartialEnd) - fullX;
        if (fullW <= 1 || fullX >= stripRect.X + stripRect.Width || fullX + fullW <= stripRect.X) return;
        using (ds.CreateLayer(1f, stripRect))
        {
            for (int i = 0; i < frames.Length; i++)
            {
                var bmp = frames[i];
                if (bmp == null) continue;
                double slotStart = _stripPartialStart + span * i / frames.Length;
                double slotEnd = _stripPartialStart + span * (i + 1) / frames.Length;
                double x = SecondsToX(slotStart);
                double w = SecondsToX(slotEnd) - x;
                if (w <= 0.5) continue;
                double iw = Math.Max(1, bmp.Size.Width);
                double ih = bmp.Size.Height;
                double destH = Math.Max(stripH, ih * (w / iw));
                double drawTop = stripY + (stripH - destH) / 2;
                ds.DrawImage(bmp, new Rect(x, drawTop, w, destH), new Rect(0, 0, iw, ih));
            }
        }
    }

    private void DrawKeyframeTicks(CanvasDrawingSession ds, float top, float bottom, float limitRight, Color color, float strokeWidth)
    {
        var kfs = _keyframes;
        if (kfs.Count == 0) return;
        double vStart = _viewport.ViewStart - 0.01;
        double vEnd = _viewport.ViewEnd + 0.01;
        int i = LowerBound(kfs, vStart);
        float lastX = float.NegativeInfinity;
        for (; i < kfs.Count; i++)
        {
            double kf = kfs[i];
            if (kf > vEnd) break;
            if (kf < 0 || kf > _duration) continue;
            float x = (float)Math.Round(SecondsToX(kf)) + 0.5f;
            if (x < PadX - 1 || x > limitRight + 1) continue;
            if (x - lastX < MinKeyframeTickSpacingPx) continue;
            lastX = x;
            ds.DrawLine(x, top, x, bottom, color, strokeWidth);
        }
    }

    private static int LowerBound(IReadOnlyList<double> sorted, double value)
    {
        int lo = 0, hi = sorted.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sorted[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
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
            if (s >= lane0End - 1e-6)
            {
                lane = 0;
                lane0End = Math.Max(lane0End, e);
            }
            else if (s >= lane1End - 1e-6)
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

    private void DrawSegments(CanvasDrawingSession ds, IReadOnlyList<SegmentRange> segs, float areaX, float areaY, float areaW, float areaH)
    {
        if (segs.Count == 0) return;
        var lanes = AssignLanes(segs, out bool overlap);
        float laneH = overlap ? Math.Max(4f, (areaH - 2f) / 2f) : areaH;
        float radius = Math.Min(_cornerRadius, laneH / 2f);
        CanvasTextFormat? labelFormat = null;
        try
        {
            for (int i = 0; i < segs.Count; i++)
            {
                var seg = segs[i];
                if (seg.End <= seg.Start) continue;
                double rawX1 = SecondsToX(seg.Start);
                double rawX2 = SecondsToX(seg.End);
                double x1 = Math.Max(areaX, rawX1);
                double x2 = Math.Min(areaX + areaW, rawX2);
                if (x2 - x1 < 0.5) continue;
                float laneY = areaY + lanes[i] * (laneH + 2f);
                float fx = (float)x1;
                float fw = (float)(x2 - x1);
                ds.FillRoundedRectangle(fx, laneY, fw, laneH, radius, radius,
                    seg.IsSelected ? _segmentSelectedFillColor : _segmentFillColor);
                ds.DrawRoundedRectangle(fx, laneY, fw, laneH, radius, radius,
                    _segmentOutlineColor, seg.IsSelected ? 2.2f : 1.2f);

                if (seg.IsSelected)
                {
                    // 选中片段两端手柄（仅在端点落在视口内时画，贴边收敛）
                    if (rawX1 >= areaX - 1.5 && rawX1 <= areaX + areaW)
                    {
                        float hx = (float)Math.Clamp(rawX1 - 1.5, areaX, areaX + areaW - 3);
                        ds.FillRoundedRectangle(hx, laneY, 3f, laneH, 1.5f, 1.5f, _knobRingColor);
                    }
                    if (rawX2 >= areaX - 1.5 && rawX2 <= areaX + areaW + 1.5)
                    {
                        float hx = (float)Math.Clamp(rawX2 - 1.5, areaX, areaX + areaW - 3);
                        ds.FillRoundedRectangle(hx, laneY, 3f, laneH, 1.5f, 1.5f, _knobRingColor);
                    }
                }

                // 序号标签：片段完整起点在视口内且可见宽度足够时绘制
                if (laneH >= 12f && rawX2 - rawX1 >= 20 && rawX1 >= areaX - 0.5 && rawX1 <= areaX + areaW - 18)
                {
                    labelFormat ??= new CanvasTextFormat
                    {
                        FontSize = 10f,
                        FontFamily = "Segoe UI",
                        VerticalAlignment = CanvasVerticalAlignment.Top,
                    };
                    ds.DrawText(seg.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        (float)rawX1 + 5f, laneY + 2f, _labelColor, labelFormat);
                }
            }
        }
        finally
        {
            labelFormat?.Dispose();
        }
    }

    private void DrawDraftMarker(CanvasDrawingSession ds, float areaX, float areaY, float areaW, float areaH)
    {
        if (double.IsNaN(_draftStart) || _draftStart < _viewport.ViewStart - 1e-6 || _draftStart > _viewport.ViewEnd + 1e-6) return;
        float x = (float)Math.Clamp(SecondsToX(_draftStart), areaX, areaX + areaW);
        using var dash = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
        ds.DrawLine(new Vector2(x, areaY), new Vector2(x, areaY + areaH), _draftColor, 2f, dash);
        ds.FillRoundedRectangle(x - 1f, areaY, 3f, areaH, 1.5f, 1.5f, _draftColor);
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

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (_duration <= 0) return;
        var pt = e.GetCurrentPoint(this);
        int delta = pt.Properties.MouseWheelDelta;
        if (delta == 0) return;
        bool ctrl = IsKeyDown(VirtualKey.Control);
        bool shift = IsKeyDown(VirtualKey.Shift);
        if (ctrl)
        {
            double anchor = XToSeconds(pt.Position.X);
            ZoomBy(delta > 0 ? WheelZoomFactor : 1.0 / WheelZoomFactor, anchor);
            e.Handled = true;
        }
        else if (shift && _viewport.IsZoomed)
        {
            PanBy(-delta / 120.0 * _viewport.Span * 0.15);
            e.Handled = true;
        }
    }

    private static bool IsKeyDown(VirtualKey key)
        => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    /// <summary>命中测试：只判断缩略图条（或普通时间轴轨道）区域内的片段色块，返回 Segments 下标，未命中 -1。</summary>
    private int HitTestSegment(Point p)
    {
        var segs = _segments;
        if (segs == null || segs.Count == 0 || _duration <= 0) return -1;
        double h = ActualHeight;
        bool hasStrip = HasStripVisual && h >= 44;
        float stripY = 2f;
        float stripH = hasStrip ? (float)Math.Min(44.0, h - 24.0) : 0f;
        float cy = hasStrip ? (float)h - 11f : (float)h * 0.5f + 2f;
        float top = hasStrip ? stripY : cy - 9f;
        float bottom = hasStrip ? stripY + stripH : cy + 9f;
        if (p.Y < top - 2 || p.Y > bottom + 2) return -1;
        if (p.X < PadX || p.X > ActualWidth - PadX) return -1;
        for (int i = segs.Count - 1; i >= 0; i--)
        {
            var s = segs[i];
            if (s.End <= s.Start) continue;
            double x1 = SecondsToX(s.Start);
            double x2 = SecondsToX(s.End);
            if (p.X >= x1 && p.X <= x2) return i;
        }
        return -1;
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

        // 点中片段色块先选中（随后照常 seek/播放）；点其他位置只 seek，不清选中
        int hit = HitTestSegment(pt.Position);
        if (hit >= 0)
        {
            SegmentClicked?.Invoke(hit);
        }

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
