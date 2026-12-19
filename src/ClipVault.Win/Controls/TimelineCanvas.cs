using ClipVault.Editing;
using ClipVault.Media;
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
    private const int PreviewIntervalMs = 70;
    private const double ZoomStepFactor = 1.5;
    private const double WheelZoomFactor = 1.25;

    private readonly CanvasControl _canvas;
    private readonly TimelineViewport _viewport = new();
    private Color _trackColor;
    private Color _hoverTrackColor;
    private Color _progressColor;
    private Color _keyframeColor;
    private Color _knobColor;
    private Color _knobRingColor;
    private Color[] _segmentColors = Array.Empty<Color>();
    private Color _segmentSelectedOutlineColor;
    private Color _stripBackColor;
    private Color _stripKeyframeColor;
    private Color _playheadColor;
    private Color _draftColor;
    private Color _labelColor;
    private Color _waveformColor;
    private Color _waveformLabelColor;
    private float _cornerRadius = 4f;

    private double _duration;
    private double _position;
    private double _draftStart = double.NaN;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();
    private bool _showKeyframes;
    private IReadOnlyList<SegmentRange>? _segments;
    private bool _showThumbnails = true;
    private bool _showWaveform;
    private WaveformData? _waveform;
    private string _waveformPlaceholder = "";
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
        var segmentColors = new Color[SegmentPalette.ColorCount];
        for (int i = 0; i < segmentColors.Length; i++)
        {
            segmentColors[i] = ColorOf(tokens, $"Timeline.SegmentColor.{i + 1}");
        }
        _segmentColors = segmentColors;
        _segmentSelectedOutlineColor = ColorOf(tokens, "Timeline.SegmentSelectedOutline");
        _stripBackColor = ColorOf(tokens, "Bg.Deep");
        _stripKeyframeColor = ColorOf(tokens, "Timeline.StripKeyframe");
        _playheadColor = ColorOf(tokens, "Timeline.Playhead");
        _draftColor = ColorOf(tokens, "Accent.Light");
        _labelColor = ColorOf(tokens, "Text.Primary");
        _waveformColor = ColorOf(tokens, "Timeline.Waveform");
        _waveformLabelColor = ColorOf(tokens, "Text.Tertiary");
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

    /// <summary>是否显示缩略图条（关闭后布局不保留缩略图带区）。</summary>
    public bool ShowThumbnails
    {
        get => _showThumbnails;
        set
        {
            if (_showThumbnails == value) return;
            _showThumbnails = value;
            Invalidate();
        }
    }

    /// <summary>是否显示声波带（与缩略图条独立开关）。</summary>
    public bool ShowWaveform
    {
        get => _showWaveform;
        set
        {
            if (_showWaveform == value) return;
            _showWaveform = value;
            Invalidate();
        }
    }

    /// <summary>声波峰值数据；为 null 时按 <see cref="WaveformPlaceholder"/> 绘制占位文案。</summary>
    public WaveformData? Waveform
    {
        get => _waveform;
        set
        {
            _waveform = value;
            Invalidate();
        }
    }

    /// <summary>声波带占位文案（无数据时显示，如「声波图加载中…」「无音频」）。</summary>
    public string WaveformPlaceholder
    {
        get => _waveformPlaceholder;
        set
        {
            string next = value ?? "";
            if (_waveformPlaceholder == next) return;
            _waveformPlaceholder = next;
            Invalidate();
        }
    }

    /// <summary>清空声波数据与占位文案（退出剪辑台/换片时调用）。</summary>
    public void ClearWaveform()
    {
        _waveform = null;
        _waveformPlaceholder = "";
        Invalidate();
    }

    /// <summary>整片缩略图条是否已完整加载（缓存条或全部帧拼好）；渐进生成过程中为 false。</summary>
    public bool HasThumbnailStrip => _strip != null;

    /// <summary>渐进生成过程中已显示的帧数（0..10）；完整条加载后清零。</summary>
    public int PartialStripFramesReady => _stripFramesReady;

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

    /// <summary>把控件当前状态收成时间轴布局输入；绘制与命中都经同一 Core module 计算。</summary>
    private TimelineLayoutResult ComputeLayout()
    {
        bool hasFullStrip = _strip != null;
        bool hasPartialFrames = !hasFullStrip && _stripFrames != null && _stripFramesReady > 0;
        return TimelineLayout.Compute(new TimelineLayoutInput
        {
            Width = ActualWidth,
            Height = ActualHeight,
            View = TimelineViewSnapshot.From(_viewport),
            Strip = new TimelineStripSnapshot(
                hasFullStrip,
                hasPartialFrames,
                _stripStart,
                _stripEnd,
                _stripPartialStart,
                _stripPartialEnd),
            Segments = _segments,
            Keyframes = _keyframes,
            ShowKeyframes = _showKeyframes,
            DraftStart = _draftStart,
            ShowThumbnails = _showThumbnails,
            ShowWaveform = _showWaveform,
        });
    }

    private double XToSeconds(double x) => ComputeLayout().XToSeconds(x);

    private void Invalidate()
    {
        if (_canvas.IsLoaded)
        {
            _canvas.Invalidate();
        }
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        _ = sender;
        var ds = args.DrawingSession;
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        var layout = ComputeLayout();
        if (layout.IsEmpty) return;

        var strip = _strip;
        var partialFrames = strip == null ? _stripFrames : null;
        float trackH = (float)layout.TrackHeight;
        float trackX = (float)layout.TrackX;
        float trackW = (float)layout.TrackWidth;
        float cy = (float)layout.TrackY;

        if (!layout.HasDuration)
        {
            float radius = trackH / 2;
            ds.FillRoundedRectangle(trackX, cy - trackH / 2, trackW, trackH, radius, radius, _trackColor);
            return;
        }

        bool hasBands = layout.ShowStrip || layout.ShowWaveform;
        if (layout.ShowStrip)
        {
            // 缩略图条背景 + 图像（按时间映射到视口，只绘制落在缩略图条区域内的部分）
            float stripX = (float)layout.StripX;
            float stripY = (float)layout.StripY;
            float stripW = (float)layout.StripWidth;
            float stripH = (float)layout.StripHeight;
            var stripRect = new Rect(stripX, stripY, stripW, stripH);
            ds.FillRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _stripBackColor);
            if (layout.ShowFullStrip && strip != null)
            {
                double iw = strip.Size.Width;
                double ih = strip.Size.Height;
                double fullX = layout.SecondsToX(layout.StripStart);
                double fullW = layout.SecondsToX(layout.StripEnd) - fullX;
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
            else if (layout.ShowPartialStrip && partialFrames != null)
            {
                DrawPartialStrip(ds, layout, partialFrames);
            }
            ds.DrawRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _trackColor, 1f);
        }

        if (layout.ShowWaveform)
        {
            DrawWaveformBand(ds, layout);
        }

        if (hasBands)
        {
            // 片段区间叠加到媒体带区（缩略图带 + 声波带）：单轨直接重叠，选中置顶，按色位着色
            DrawSegments(ds, layout);
            DrawDraftMarker(ds, layout);

            // 关键帧刻度（仅剪辑台，叠在媒体带区底部）：布局只保留可视范围并按像素间距抽稀
            if (_showKeyframes)
            {
                float bandBottom = (float)(layout.SegmentAreaY + layout.SegmentAreaHeight);
                DrawKeyframeTicks(ds, layout, bandBottom - 6f, bandBottom, _stripKeyframeColor, 1f);
            }
        }

        float trackRadius = trackH / 2;
        ds.FillRoundedRectangle(trackX, cy - trackH / 2, trackW, trackH, trackRadius, trackRadius,
            _hover || _dragging ? _hoverTrackColor : _trackColor);

        if (!hasBands)
        {
            DrawSegments(ds, layout);
            DrawDraftMarker(ds, layout);
            if (_showKeyframes)
            {
                DrawKeyframeTicks(ds, layout, cy - 11f, cy + 9f, _keyframeColor, 1.2f);
            }
        }

        // 播放头：在视口外时不画旋钮/贯穿线，避免暗示边缘位置；进度填充只画到播放头（视口内）
        double sec = _dragging ? _dragSeconds : Math.Clamp(_position, 0, _duration);
        if (sec >= _viewport.ViewStart - 1e-6 && sec <= _viewport.ViewEnd + 1e-6)
        {
            float px = (float)layout.SecondsToX(sec);
            float fillW = px - trackX;
            if (fillW > 0.5f)
            {
                ds.FillRoundedRectangle(trackX, cy - trackH / 2, fillW, trackH, trackRadius, trackRadius, _progressColor);
            }
            if (hasBands)
            {
                float bandTop = (float)layout.SegmentAreaY;
                float bandHeight = (float)layout.SegmentAreaHeight;
                ds.DrawLine(px, bandTop, px, bandTop + bandHeight, _playheadColor, 1.2f);
            }
            ds.FillCircle(px, cy, 9f, _knobRingColor);
            ds.FillCircle(px, cy, 6f, _knobColor);
        }
    }

    /// <summary>绘制渐进到达的缩略图帧：每帧绘制在自己均匀时间槽内，未就绪的槽位保留背景色。</summary>
    private static void DrawPartialStrip(CanvasDrawingSession ds, TimelineLayoutResult layout, CanvasBitmap?[] frames)
    {
        double partialStart = layout.PartialStripStart;
        double partialEnd = layout.PartialStripEnd;
        double span = partialEnd - partialStart;
        if (span <= 0 || frames.Length == 0) return;
        double fullX = layout.SecondsToX(partialStart);
        double fullW = layout.SecondsToX(partialEnd) - fullX;
        float stripX = (float)layout.StripX;
        float stripY = (float)layout.StripY;
        float stripW = (float)layout.StripWidth;
        float stripH = (float)layout.StripHeight;
        var stripRect = new Rect(stripX, stripY, stripW, stripH);
        if (fullW <= 1 || fullX >= stripRect.X + stripRect.Width || fullX + fullW <= stripRect.X) return;
        using (ds.CreateLayer(1f, stripRect))
        {
            for (int i = 0; i < frames.Length; i++)
            {
                var bmp = frames[i];
                if (bmp == null) continue;
                double slotStart = partialStart + span * i / frames.Length;
                double slotEnd = partialStart + span * (i + 1) / frames.Length;
                double x = layout.SecondsToX(slotStart);
                double w = layout.SecondsToX(slotEnd) - x;
                if (w <= 0.5) continue;
                double iw = Math.Max(1, bmp.Size.Width);
                double ih = bmp.Size.Height;
                double destH = Math.Max(stripH, ih * (w / iw));
                double drawTop = stripY + (stripH - destH) / 2;
                ds.DrawImage(bmp, new Rect(x, drawTop, w, destH), new Rect(0, 0, iw, ih));
            }
        }
    }

    private static void DrawKeyframeTicks(CanvasDrawingSession ds, TimelineLayoutResult layout, float top, float bottom, Color color, float strokeWidth)
    {
        foreach (float x in layout.KeyframeTicks)
        {
            ds.DrawLine(x, top, x, bottom, color, strokeWidth);
        }
    }

    private void DrawSegments(CanvasDrawingSession ds, TimelineLayoutResult layout)
    {
        CanvasTextFormat? labelFormat = null;
        try
        {
            // 单轨直接重叠：未选中按生成序号升序叠放，选中片段置顶
            foreach (TimelineSegmentBox box in layout.Segments
                         .OrderBy(b => b.IsSelected)
                         .ThenBy(b => b.GenerationIndex)
                         .ThenBy(b => b.SegmentIndex))
            {
                if (!box.Visible) continue;
                float fx = (float)box.BoxX;
                float fy = (float)box.BoxY;
                float fw = (float)box.BoxWidth;
                float fh = (float)box.BoxHeight;
                float radius = Math.Min(_cornerRadius, fh / 2f);
                Color color = SegmentColorOf(box.ColorSlot);
                byte fillAlpha = (byte)(box.IsSelected ? 104 : 56);
                Color fill = Color.FromArgb(fillAlpha, color.R, color.G, color.B);
                Color outline = box.IsSelected ? _segmentSelectedOutlineColor : color;
                ds.FillRoundedRectangle(fx, fy, fw, fh, radius, radius, fill);
                ds.DrawRoundedRectangle(fx, fy, fw, fh, radius, radius, outline, box.IsSelected ? 2.2f : 1.4f);

                if (box.IsSelected)
                {
                    // 选中片段两端手柄（仅在端点落在视口内时画，贴边收敛）
                    if (box.StartHandleX is double startX)
                    {
                        ds.FillRoundedRectangle((float)startX, fy, 3f, fh, 1.5f, 1.5f, _segmentSelectedOutlineColor);
                    }
                    if (box.EndHandleX is double endX)
                    {
                        ds.FillRoundedRectangle((float)endX, fy, 3f, fh, 1.5f, 1.5f, _segmentSelectedOutlineColor);
                    }
                }

                // 序号标签：片段完整起点在视口内且可见宽度足够时绘制
                if (box.ShowLabel)
                {
                    labelFormat ??= new CanvasTextFormat
                    {
                        FontSize = 10f,
                        FontFamily = "Segoe UI",
                        VerticalAlignment = CanvasVerticalAlignment.Top,
                    };
                    ds.DrawText(box.LabelIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        (float)box.LabelX, (float)box.LabelY, _labelColor, labelFormat);
                }
            }
        }
        finally
        {
            labelFormat?.Dispose();
        }
    }

    private Color SegmentColorOf(int slot)
    {
        if (_segmentColors.Length == 0) return _knobRingColor;
        int idx = ((slot - 1) % _segmentColors.Length + _segmentColors.Length) % _segmentColors.Length;
        return _segmentColors[idx];
    }

    /// <summary>绘制声波带：按时间把峰值映射到像素列画竖线；无数据时绘制占位文案。</summary>
    private void DrawWaveformBand(CanvasDrawingSession ds, TimelineLayoutResult layout)
    {
        float x = (float)layout.WaveformX;
        float y = (float)layout.WaveformY;
        float w = (float)layout.WaveformWidth;
        float h = (float)layout.WaveformHeight;
        ds.FillRoundedRectangle(x, y, w, h, _cornerRadius, _cornerRadius, _stripBackColor);
        WaveformData? wave = _waveform;
        if (wave is { HasPeaks: true } && wave.PeaksPerSecond > 0)
        {
            float mid = y + h / 2f;
            float maxAmp = Math.Max(1f, h / 2f - 1f);
            byte[] peaks = wave.Peaks;
            double duration = wave.DurationSeconds > 0 ? wave.DurationSeconds : layout.XToSeconds(x + w);
            int columns = (int)Math.Ceiling(w);
            using (ds.CreateLayer(1f, new Rect(x, y, w, h)))
            {
                for (int px = 0; px < columns; px++)
                {
                    float sx = x + px + 0.5f;
                    double t = layout.XToSeconds(sx);
                    if (t < 0 || t > duration) continue;
                    double fidx = t * wave.PeaksPerSecond;
                    int i0 = (int)Math.Floor(fidx);
                    if (i0 < 0) i0 = 0;
                    if (i0 >= peaks.Length) continue;
                    int i1 = Math.Min(peaks.Length - 1, i0 + 1);
                    double frac = fidx - i0;
                    double amp = (peaks[i0] * (1 - frac) + peaks[i1] * frac) / 255.0;
                    float half = (float)(amp * maxAmp);
                    if (half < 0.7f) half = peaks[i0] > 0 ? 0.7f : 0f;
                    if (half > 0f)
                    {
                        ds.DrawLine(sx, mid - half, sx, mid + half, _waveformColor, 1f);
                    }
                }
            }
        }
        else if (_waveformPlaceholder.Length > 0)
        {
            using var format = new CanvasTextFormat
            {
                FontSize = 11f,
                FontFamily = "Segoe UI",
                HorizontalAlignment = CanvasHorizontalAlignment.Center,
                VerticalAlignment = CanvasVerticalAlignment.Center,
            };
            ds.DrawText(_waveformPlaceholder, new Rect(x, y, w, h), _waveformLabelColor, format);
        }
        ds.DrawRoundedRectangle(x, y, w, h, _cornerRadius, _cornerRadius, _trackColor, 1f);
    }

    private void DrawDraftMarker(CanvasDrawingSession ds, TimelineLayoutResult layout)
    {
        if (layout.DraftMarkerX is not double draftX) return;
        float x = (float)draftX;
        float areaY = (float)layout.DraftAreaY;
        float areaH = (float)layout.DraftAreaHeight;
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

    /// <summary>命中测试：与绘制共用布局结果的片段 lane 框，返回 Segments 下标，未命中 -1。</summary>
    private int HitTestSegment(Point p)
    {
        return ComputeLayout().HitSegment(p.X, p.Y);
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
