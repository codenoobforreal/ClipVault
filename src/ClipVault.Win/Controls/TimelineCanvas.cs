using ClipVault.Config;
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

public sealed partial class TimelineCanvas : UserControl
{
    private const int PreviewIntervalMs = 70;
    private const double ZoomStepFactor = 1.5, WheelZoomFactor = 1.25;

    private readonly CanvasControl _canvas = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
    };
    private readonly TimelineViewport _viewport = new();
    private Color _trackColor, _hoverTrackColor, _progressColor, _keyframeColor;
    private Color _segmentSelectedOutlineColor, _stripBackColor, _playheadColor, _draftColor;
    private Color _labelColor, _waveformColor, _waveformLabelColor;
    private Color[] _segmentColors = Array.Empty<Color>();
    private float _cornerRadius = 4f;
    private double _duration, _position, _draftStart = double.NaN;
    private double _stripPartialStart, _stripPartialEnd, _stripStart, _stripEnd, _dragSeconds, _lastPreviewSeconds;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();
    private IReadOnlyList<SegmentRange>? _segments;
    private WaveformData? _waveform;
    private string _waveformPlaceholder = "";
    private bool _showKeyframes, _showThumbnails = true, _showWaveform, _dragging, _hover;
    private bool _showKeyframeDensity = true, _wheelInvert;
    private double _waveformHeight, _frameDurationSeconds = 1.0 / 25.0;
    private int _wheelSensitivity = 50;
    private string _wheelZoomModifier = "ctrl", _wheelFrameModifier = "alt", _wheelKeyframeModifier = "shift", _segmentSelectModifier = "ctrl";
    private CanvasBitmap? _strip;
    private CanvasBitmap?[]? _stripFrames;
    private int _stripFramesReady, _stripVersion;
    private uint _activePointerId;
    private long _lastPreviewTick;

    public TimelineCanvas()
    {
        // 透明背景保证空白区域也能命中指针事件（子画布可能不参与命中测试）
        Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _canvas.Draw += OnDraw;
        Content = _canvas;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        PointerEntered += (_, _) => SetField(ref _hover, true);
        PointerExited += (_, _) => SetField(ref _hover, false);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCanceled += (_, _) => SetField(ref _dragging, false);
        PointerCaptureLost += (_, _) => SetField(ref _dragging, false);
        PointerWheelChanged += OnPointerWheelChanged;
        KeyDown += OnKeyDown;
        ActualThemeChanged += (_, _) => LoadPalette();
        LoadPalette();
    }

    private void LoadPalette()
    {
        ResourceDictionary tokens = ResolveTokenDictionary();
        Color C(string key) => ColorOf(tokens, key);
        (_trackColor, _hoverTrackColor, _progressColor, _keyframeColor) =
            (C("TrackBrush"), C("Track.Hover"), C("AccentBrush"), C("Accent.Muted"));
        (_segmentSelectedOutlineColor, _stripBackColor, _playheadColor, _draftColor) =
            (C("Timeline.SegmentSelectedOutline"), C("Bg.Deep"), C("Timeline.Playhead"), C("Accent.Light"));
        (_labelColor, _waveformColor, _waveformLabelColor) = (C("Text.Primary"), C("Timeline.Waveform"), C("Text.Tertiary"));
        _segmentColors = [.. Enumerable.Range(1, SegmentPalette.ColorCount).Select(i => C($"Timeline.SegmentColor.{i}"))];
        _cornerRadius = tokens.TryGetValue("ControlCornerRadius", out object? corner) && corner is CornerRadius cr && cr.TopLeft > 0
            ? (float)cr.TopLeft : 4f;
        Invalidate();
    }

    private ResourceDictionary ResolveTokenDictionary()
    {
        string themeKey = ActualTheme == ElementTheme.Light ? "Light" : "Default";
        try
        {
            if (Application.Current?.Resources is { } app && PickThemeDictionary(app, themeKey) is { } themed)
                return themed;
        }
        catch
        {
            /* 应用资源尚未就绪时走独立字典回退 */
        }
        try
        {
            var fallback = new ResourceDictionary { Source = new Uri("ms-appx:///Theme/Tokens.xaml") };
            if (PickThemeDictionary(fallback, themeKey) is { } themed)
                return themed;
            return fallback;
        }
        catch
        {
            return new ResourceDictionary();
        }
    }

    private static ResourceDictionary? PickThemeDictionary(ResourceDictionary dictionary, string themeKey)
    {
        try
        {
            if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out object? themed) && themed is ResourceDictionary themedDictionary
                && themedDictionary.ContainsKey("TrackBrush"))
                return themedDictionary;
        }
        catch
        {
            /* 主题字典结构异常时回退直接查找 */
        }
        try
        {
            if (dictionary.ContainsKey("TrackBrush"))
                return dictionary;
        }
        catch
        {
            /* 字典尚未就绪 */
        }
        return null;
    }

    private bool SetField<T>(ref T field, T value, bool force = false)
    {
        if (!force && EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Invalidate();
        return true;
    }

    public double Duration
    {
        get => _duration;
        set
        {
            if (SetField(ref _duration, value))
                _viewport.Duration = value;
        }
    }

    public double Position { get => _position; set => SetField(ref _position, value); }
    public IReadOnlyList<double> Keyframes { get => _keyframes; set => SetField(ref _keyframes, value ?? Array.Empty<double>(), true); }
    public bool ShowKeyframes { get => _showKeyframes; set => SetField(ref _showKeyframes, value); }
    public IReadOnlyList<SegmentRange>? Segments { get => _segments; set => SetField(ref _segments, value, true); }

    public double DraftStart { get => _draftStart; set => SetDraftStart(value); }

    private void SetDraftStart(double value)
    {
        if ((double.IsNaN(_draftStart) && double.IsNaN(value)) || Math.Abs(_draftStart - value) < 1e-9)
            return;
        _draftStart = value;
        Invalidate();
    }

    public bool ShowThumbnails { get => _showThumbnails; set => SetField(ref _showThumbnails, value); }
    public bool ShowWaveform { get => _showWaveform; set => SetField(ref _showWaveform, value); }
    public bool ShowKeyframeDensity { get => _showKeyframeDensity; set => SetField(ref _showKeyframeDensity, value); }
    public double WaveformHeight { get => _waveformHeight; set => SetField(ref _waveformHeight, value); }
    public double FrameDurationSeconds { get => _frameDurationSeconds; set => SetField(ref _frameDurationSeconds, value > 0 && double.IsFinite(value) ? value : 1.0 / 25.0); }
    public int WheelSensitivity { get => _wheelSensitivity; set => SetField(ref _wheelSensitivity, Math.Clamp(value, AppConfig.MinWheelSensitivity, AppConfig.MaxWheelSensitivity)); }
    public bool WheelInvert { get => _wheelInvert; set => SetField(ref _wheelInvert, value); }
    public string WheelZoomModifier { get => _wheelZoomModifier; set => SetField(ref _wheelZoomModifier, value ?? ""); }
    public string WheelFrameModifier { get => _wheelFrameModifier; set => SetField(ref _wheelFrameModifier, value ?? ""); }
    public string WheelKeyframeModifier { get => _wheelKeyframeModifier; set => SetField(ref _wheelKeyframeModifier, value ?? ""); }
    public string SegmentSelectModifier { get => _segmentSelectModifier; set => SetField(ref _segmentSelectModifier, value ?? ""); }
    public WaveformData? Waveform { get => _waveform; set => SetField(ref _waveform, value, true); }
    public string WaveformPlaceholder { get => _waveformPlaceholder; set => SetField(ref _waveformPlaceholder, value ?? ""); }

    public void ClearWaveform()
    {
        (_waveform, _waveformPlaceholder) = (null, "");
        Invalidate();
    }

    public bool HasThumbnailStrip => _strip != null;
    public int PartialStripFramesReady => _stripFramesReady;
    public string StripPath { get; private set; } = "";
    public double StripStart => _stripStart;
    public double StripEnd => _stripEnd;
    public int StripPixelWidth => _strip is null ? 0 : (int)_strip.SizeInPixels.Width;
    public int StripPixelHeight => _strip is null ? 0 : (int)_strip.SizeInPixels.Height;
    public double Zoom => _viewport.Zoom;
    public double MaxZoom => _viewport.MaxZoom;
    public double MinVisibleSpan => _viewport.Span;
    public double ViewStart => _viewport.ViewStart;
    public double ViewEnd => _viewport.ViewEnd;
    public bool IsZoomed => _viewport.IsZoomed;

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubPreview;
    public event Action<double>? ScrubCompleted;
    public event Action<double>? SeekRequested;
    public event Action? ZoomChanged;
    public event Action<int>? SegmentClicked;

    private void SetView(Action change)
    {
        change();
        Invalidate();
        ZoomChanged?.Invoke();
    }

    public void SetZoom(double zoom, double anchorSeconds) => SetView(() => _viewport.SetZoom(zoom, anchorSeconds));
    public void ZoomBy(double factor, double anchorSeconds) => SetView(() => _viewport.ZoomBy(factor, anchorSeconds));
    public void ZoomIn() => ZoomBy(ZoomStepFactor, StepAnchor());
    public void ZoomOut() => ZoomBy(1.0 / ZoomStepFactor, StepAnchor());
    public void ResetZoom() => SetView(_viewport.Reset);
    public void PanToFraction(double fraction) => SetView(() => _viewport.PanToFraction(fraction));
    public void PanBy(double deltaSeconds) => SetView(() => _viewport.PanBy(deltaSeconds));

    private double StepAnchor() =>
        _position >= _viewport.ViewStart - 1e-6 && _position <= _viewport.ViewEnd + 1e-6
            ? _position
            : (_viewport.ViewStart + _viewport.ViewEnd) * 0.5;

    /// <summary>加载剪辑台缩略图条（Win2D 位图，固定 96 DPI 便于按像素尺寸绘制），覆盖 [stripStart, stripEnd]。</summary>
    public Task<bool> LoadStripAsync(string path) => LoadStripAsync(path, 0, _duration);

    public async Task<bool> LoadStripAsync(string path, double stripStart, double stripEnd)
    {
        int version = ++_stripVersion;
        if (await LoadBitmapAsync(path, version) is not { } bmp) return false;
        _strip?.Dispose();
        DisposePartialFrames();
        (_strip, _stripStart, _stripEnd, StripPath) = (bmp, stripStart, stripEnd, path);
        Invalidate();
        return true;
    }

    private async Task<CanvasBitmap?> LoadBitmapAsync(string path, int expectedVersion)
    {
        var bmp = await CanvasBitmap.LoadAsync(_canvas, path, 96f);
        if (expectedVersion == _stripVersion) return bmp;
        bmp.Dispose();
        return null;
    }

    /// <summary>渐进显示一帧到 totalFrames 中的 index 槽位；整条加载或 ClearStrip 后旧回调因版本号失效。</summary>
    public async Task<bool> LoadStripFrameAsync(int index, int totalFrames, string path, double stripStart, double stripEnd)
    {
        if (index < 0 || totalFrames <= 0 || index >= totalFrames) return false;
        int version = _stripVersion;
        if (await LoadBitmapAsync(path, version) is not { } bmp) return false;
        var frames = _stripFrames;
        if (frames is null || frames.Length != totalFrames)
        {
            DisposePartialFrames();
            _stripFrames = frames = new CanvasBitmap?[totalFrames];
        }
        if (frames[index] is { } old) old.Dispose();
        else _stripFramesReady++;
        (frames[index], _stripPartialStart, _stripPartialEnd) = (bmp, stripStart, stripEnd);
        Invalidate();
        return true;
    }

    private void DisposePartialFrames()
    {
        if (_stripFrames is { } frames)
        {
            foreach (var frame in frames)
                frame?.Dispose();
        }
        (_stripFrames, _stripFramesReady) = (null, 0);
    }

    public void ClearStrip()
    {
        _stripVersion++;
        _strip?.Dispose();
        DisposePartialFrames();
        (_strip, _stripStart, _stripEnd, StripPath) = (null, 0, 0, "");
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
            /* 已离树或设备已释放时忽略 */
        }
        ClearStrip();
    }

    private static Color ColorOf(ResourceDictionary tokens, string key) =>
        tokens.TryGetValue(key, out object? value) && value is SolidColorBrush { Color: var c } brush
            ? Color.FromArgb((byte)Math.Round(c.A * brush.Opacity), c.R, c.G, c.B)
            : default;

    private TimelineLayoutResult ComputeLayout() =>
        TimelineLayout.Compute(new TimelineLayoutInput
        {
            Width = ActualWidth,
            Height = ActualHeight,
            View = TimelineViewSnapshot.From(_viewport),
            Strip = new TimelineStripSnapshot(
                _strip != null,
                _strip == null && _stripFrames != null && _stripFramesReady > 0,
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
            WaveformHeight = _waveformHeight,
            ShowKeyframeDensity = _showKeyframeDensity,
        });

    private double XToSeconds(double x) => ComputeLayout().XToSeconds(x);

    private void Invalidate()
    {
        if (_canvas.IsLoaded)
            _canvas.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        var layout = ComputeLayout();
        if (layout.IsEmpty) return;
        var strip = _strip;
        var partialFrames = strip == null ? _stripFrames : null;
        float trackX = (float)layout.TrackX, trackW = (float)layout.TrackWidth,
            trackH = (float)layout.TrackHeight, cy = (float)layout.TrackY;
        float trackRadius = trackH / 2;
        if (!layout.HasDuration)
        {
            ds.FillRoundedRectangle(trackX, cy - trackH / 2, trackW, trackH, trackRadius, trackRadius, _trackColor);
            return;
        }

        if (layout.ShowStrip)
        {
            float stripX = (float)layout.StripX, stripY = (float)layout.StripY,
                stripW = (float)layout.StripWidth, stripH = (float)layout.StripHeight;
            var stripRect = new Rect(stripX, stripY, stripW, stripH);
            ds.FillRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _stripBackColor);
            if (layout.ShowFullStrip && strip != null)
            {
                double iw = strip.Size.Width, ih = strip.Size.Height;
                double fullX = layout.SecondsToX(layout.StripStart), fullW = layout.SecondsToX(layout.StripEnd) - fullX;
                if (fullW > 1 && fullX < stripX + stripW && fullX + fullW > stripX)
                {
                    double destH = Math.Max(stripH, ih * (fullW / Math.Max(1, iw))), drawTop = stripY + (stripH - destH) / 2;
                    using var layer = ds.CreateLayer(1f, stripRect);
                    ds.DrawImage(strip, new Rect(fullX, drawTop, fullW, destH), new Rect(0, 0, iw, ih));
                }
            }
            else if (layout.ShowPartialStrip && partialFrames != null)
                DrawPartialStrip(ds, layout, partialFrames);
            ds.DrawRoundedRectangle(stripX, stripY, stripW, stripH, _cornerRadius, _cornerRadius, _trackColor, 1f);
        }
        // 声波带与缩略图带保持干净：片段只画在下方进度+片段轨道内
        if (layout.ShowWaveform) DrawWaveformBand(ds, layout);

        float trackTop = (float)layout.TrackTop;
        ds.FillRoundedRectangle(trackX, trackTop, trackW, trackH, trackRadius, trackRadius,
            _hover || _dragging ? _hoverTrackColor : _trackColor);
        using (var trackLayer = ds.CreateLayer(1f, new Rect(trackX, trackTop, trackW, trackH)))
            DrawSegments(ds, layout);
        DrawDraftMarker(ds, layout);
        if (_showKeyframes)
            DrawKeyframeDensity(ds, layout, cy, trackH);

        // 播放头：贯穿缩略图/声波/进度轨的竖线（不再画圆形旋钮）；视口外不画
        double sec = _dragging ? _dragSeconds : Math.Clamp(_position, 0, _duration);
        if (sec >= _viewport.ViewStart - 1e-6 && sec <= _viewport.ViewEnd + 1e-6)
        {
            float px = (float)layout.SecondsToX(sec), fillW = Math.Clamp(px - trackX, 0, trackW);
            if (fillW > 0.5f)
            {
                using var progressLayer = ds.CreateLayer(1f, new Rect(trackX, trackTop, trackW, trackH));
                ds.FillRoundedRectangle(trackX, trackTop, fillW, trackH, trackRadius, trackRadius,
                    Color.FromArgb(42, _progressColor.R, _progressColor.G, _progressColor.B));
            }
            ds.DrawLine(px, 1.5f, px, (float)layout.Height - 2.5f, _playheadColor, 2f);
        }
    }

    private static void DrawPartialStrip(CanvasDrawingSession ds, TimelineLayoutResult layout, CanvasBitmap?[] frames)
    {
        double partialStart = layout.PartialStripStart, partialEnd = layout.PartialStripEnd;
        double span = partialEnd - partialStart;
        if (span <= 0 || frames.Length == 0) return;
        double fullX = layout.SecondsToX(partialStart), fullW = layout.SecondsToX(partialEnd) - fullX;
        float stripX = (float)layout.StripX, stripY = (float)layout.StripY,
            stripW = (float)layout.StripWidth, stripH = (float)layout.StripHeight;
        var stripRect = new Rect(stripX, stripY, stripW, stripH);
        if (fullW <= 1 || fullX >= stripRect.X + stripRect.Width || fullX + fullW <= stripRect.X)
            return;
        using var layer = ds.CreateLayer(1f, stripRect);
        for (int i = 0; i < frames.Length; i++)
        {
            if (frames[i] is not { } bmp) continue;
            double x = layout.SecondsToX(partialStart + span * i / frames.Length),
                w = layout.SecondsToX(partialStart + span * (i + 1) / frames.Length) - x;
            if (w <= 0.5) continue;
            double iw = Math.Max(1, bmp.Size.Width), ih = bmp.Size.Height;
            double destH = Math.Max(stripH, ih * (w / iw)), drawTop = stripY + (stripH - destH) / 2;
            ds.DrawImage(bmp, new Rect(x, drawTop, w, destH), new Rect(0, 0, iw, ih));
        }
    }

    /// <summary>关键帧不再画成贯穿进度条的长线：在媒体带与进度轨之间的窄间隙画低透明度密度条，仅在播放头附近画吸附提示点。</summary>
    private void DrawKeyframeDensity(CanvasDrawingSession ds, TimelineLayoutResult layout, float cy, float trackH)
    {
        float gapBottom = (float)layout.TrackTop - 1f;
        double mediaBottom = layout.ShowStrip
            ? (layout.ShowWaveform ? layout.WaveformY + layout.WaveformHeight : layout.StripY + layout.StripHeight)
            : layout.ShowWaveform ? layout.WaveformY + layout.WaveformHeight : 0;
        float maxH = layout.ShowStrip || layout.ShowWaveform
            ? Math.Max(1f, gapBottom - (float)mediaBottom - 0.5f)
            : 4f;
        float bandTop = gapBottom - maxH;
        if (_showKeyframeDensity && layout.KeyframeDensity.Count > 0)
        {
            for (int i = 0; i < layout.KeyframeDensity.Count; i++)
            {
                float intensity = layout.KeyframeDensity[i];
                if (intensity <= 0f) continue;
                float x = (float)layout.PadX + i * (float)TimelineLayout.KeyframeDensityBucketWidth;
                float w = Math.Min((float)TimelineLayout.KeyframeDensityBucketWidth, (float)layout.PadX + (float)layout.UsableWidth - x);
                if (w <= 0.2f) continue;
                byte alpha = (byte)Math.Clamp(36 + 110 * intensity, 0, 255);
                Color barColor = Color.FromArgb(alpha, _keyframeColor.R, _keyframeColor.G, _keyframeColor.B);
                float h = 1f + intensity * Math.Max(0.5f, maxH - 1f);
                ds.FillRoundedRectangle(x, gapBottom - h, Math.Max(1f, w - 0.6f), h, 0.8f, 0.8f, barColor);
            }
        }
        double current = _dragging ? _dragSeconds : Math.Clamp(_position, 0, _duration);
        float currentX = (float)layout.SecondsToX(current);
        const float snapWindowPx = 18f;
        foreach (double kf in _keyframes)
        {
            float kx = (float)layout.SecondsToX(kf);
            if (Math.Abs(kx - currentX) > snapWindowPx) continue;
            ds.FillCircle(kx, bandTop + 1f, 1.2f, _segmentSelectedOutlineColor);
        }
    }

    private void DrawSegments(CanvasDrawingSession ds, TimelineLayoutResult layout)
    {
        if (layout.Segments.Count == 0) return;
        using var labelFormat = new CanvasTextFormat
        {
            FontSize = 10f,
            FontFamily = "Segoe UI",
            VerticalAlignment = CanvasVerticalAlignment.Top,
        };
        foreach (TimelineSegmentBox box in layout.Segments
            .OrderBy(b => b.IsSelected)
            .ThenBy(b => b.GenerationIndex)
            .ThenBy(b => b.SegmentIndex))
        {
            if (!box.Visible) continue;
            float fx = (float)box.BoxX, fy = (float)box.BoxY, fw = (float)box.BoxWidth, fh = (float)box.BoxHeight;
            float radius = Math.Min(_cornerRadius, fh / 2f);
            Color color = SegmentColorOf(box.ColorSlot);
            Color fill = Color.FromArgb((byte)(box.IsSelected ? 240 : 190), color.R, color.G, color.B);
            ds.FillRoundedRectangle(fx, fy, fw, fh, radius, radius, fill);
            ds.DrawRoundedRectangle(fx, fy, fw, fh, radius, radius,
                box.IsSelected ? _segmentSelectedOutlineColor : color, box.IsSelected ? 2f : 1f);
            if (box.IsSelected && box.StartHandleX is double startX)
                ds.FillRoundedRectangle((float)startX, fy, 3f, fh, 1.5f, 1.5f, _segmentSelectedOutlineColor);
            if (box.IsSelected && box.EndHandleX is double endX)
                ds.FillRoundedRectangle((float)endX, fy, 3f, fh, 1.5f, 1.5f, _segmentSelectedOutlineColor);
            if (box.ShowLabel)
                ds.DrawText(box.LabelIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    (float)box.LabelX, (float)box.LabelY, _labelColor, labelFormat);
        }
    }

    private Color SegmentColorOf(int slot) => _segmentColors.Length == 0
        ? _progressColor
        : _segmentColors[((slot - 1) % _segmentColors.Length + _segmentColors.Length) % _segmentColors.Length];

    private void DrawWaveformBand(CanvasDrawingSession ds, TimelineLayoutResult layout)
    {
        float x = (float)layout.WaveformX, y = (float)layout.WaveformY,
            w = (float)layout.WaveformWidth, h = (float)layout.WaveformHeight;
        ds.FillRoundedRectangle(x, y, w, h, _cornerRadius, _cornerRadius, _stripBackColor);
        if (_waveform is { HasPeaks: true, PeaksPerSecond: > 0 } wave)
        {
            float mid = y + h / 2f, maxAmp = Math.Max(1f, h / 2f - 1f);
            byte[] peaks = wave.Peaks;
            double duration = wave.DurationSeconds > 0 ? wave.DurationSeconds : layout.XToSeconds(x + w);
            int columns = (int)Math.Ceiling(w);
            using (ds.CreateLayer(1f, new Rect(x, y, w, h)))
                for (int px = 0; px < columns; px++)
                {
                    float sx = x + px + 0.5f;
                    double t = layout.XToSeconds(sx);
                    if (t < 0 || t > duration) continue;
                    double fidx = t * wave.PeaksPerSecond;
                    int i0 = Math.Max(0, (int)Math.Floor(fidx));
                    if (i0 >= peaks.Length) continue;
                    double frac = fidx - i0;
                    float half = (float)((peaks[i0] * (1 - frac) + peaks[Math.Min(peaks.Length - 1, i0 + 1)] * frac) / 255.0 * maxAmp);
                    if (half < 0.7f) half = peaks[i0] > 0 ? 0.7f : 0f;
                    if (half > 0f)
                        ds.DrawLine(sx, mid - half, sx, mid + half, _waveformColor, 1f);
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
        float x = (float)draftX, areaY = (float)layout.DraftAreaY, areaH = (float)layout.DraftAreaHeight;
        using var dash = new CanvasStrokeStyle { DashStyle = CanvasDashStyle.Dash };
        ds.DrawLine(new Vector2(x, areaY), new Vector2(x, areaY + areaH), _draftColor, 2f, dash);
        ds.FillRoundedRectangle(x - 1f, areaY, 3f, areaH, 1.5f, 1.5f, _draftColor);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_duration <= 0) return;
        double current = _dragging ? _dragSeconds : Math.Clamp(_position, 0, _duration);
        double? target = e.Key switch
        {
            VirtualKey.Left => Math.Max(0, current - 1),
            VirtualKey.Right => Math.Min(_duration, current + 1),
            VirtualKey.Home => 0,
            VirtualKey.End => _duration,
            _ => null
        };
        if (target is not double t) return;
        _dragSeconds = t;
        ScrubCompleted?.Invoke(t);
        Invalidate();
        e.Handled = true;
    }

    /// <summary>滚动策略（默认键位）：滚轮=平移时间轴，Ctrl+滚轮=缩放，Alt+滚轮=逐帧，Shift+滚轮=逐关键帧；灵敏度与反向可配置。</summary>
    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_duration <= 0) return;
        var pt = e.GetCurrentPoint(this);
        int delta = pt.Properties.MouseWheelDelta;
        if (delta == 0) return;
        int steps = delta / 120;
        if (steps == 0) steps = delta > 0 ? 1 : -1;
        if (_wheelInvert) steps = -steps;
        double sensitivity = Math.Clamp(_wheelSensitivity, AppConfig.MinWheelSensitivity, AppConfig.MaxWheelSensitivity) / (double)AppConfig.DefaultWheelSensitivity;
        double current = _dragging ? _dragSeconds : Math.Clamp(_position, 0, _duration);
        if (ModifierDown(_wheelZoomModifier))
        {
            ZoomBy(Math.Pow(WheelZoomFactor, steps * sensitivity), XToSeconds(pt.Position.X));
        }
        else if (ModifierDown(_wheelFrameModifier))
        {
            double step = _frameDurationSeconds > 0 ? _frameDurationSeconds : 1.0 / 25.0;
            SeekRequested?.Invoke(Math.Clamp(current + steps * step, 0, _duration));
        }
        else if (ModifierDown(_wheelKeyframeModifier))
        {
            double target = StepKeyframe(current, steps);
            if (!double.IsNaN(target))
                SeekRequested?.Invoke(target);
        }
        else
        {
            if (!_viewport.IsZoomed)
                return;
            PanBy(-steps * sensitivity * _viewport.Span * 0.08);
        }
        e.Handled = true;
    }

    private static double StepKeyframe(IReadOnlyList<double> keyframes, double current, int direction)
    {
        if (direction > 0)
        {
            foreach (double k in keyframes)
                if (k > current + 1e-4) return k;
        }
        else
        {
            for (int i = keyframes.Count - 1; i >= 0; i--)
                if (keyframes[i] < current - 1e-4) return keyframes[i];
        }
        return double.NaN;
    }

    private double StepKeyframe(double current, int direction) => StepKeyframe(_keyframes, current, direction);

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static bool ModifierDown(string? modifier) => (modifier ?? "").Trim().ToLowerInvariant() switch
    {
        "ctrl" => IsKeyDown(VirtualKey.Control),
        "alt" => IsKeyDown(VirtualKey.Menu),
        "shift" => IsKeyDown(VirtualKey.Shift),
        _ => false,
    };

    private int HitTestSegment(Point p) => ComputeLayout().HitSegment(p.X, p.Y);

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_duration <= 0) return;
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;

        // 点中片段色块先选中（随后照常 seek/播放）；按住片段操作修饰键时只 seek、不改变选中
        int hit = HitTestSegment(pt.Position);
        if (hit >= 0 && !ModifierDown(_segmentSelectModifier)) SegmentClicked?.Invoke(hit);

        double sec = XToSeconds(pt.Position.X);
        (_dragging, _activePointerId, _dragSeconds, _lastPreviewSeconds, _lastPreviewTick) =
            (true, e.Pointer.PointerId, sec, sec, Environment.TickCount64);
        _ = CapturePointer(e.Pointer);
        ScrubStarted?.Invoke(_dragSeconds);
        Invalidate();
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _activePointerId) return;
        var pt = e.GetCurrentPoint(this);
        double prev = _dragSeconds;
        _dragSeconds = XToSeconds(pt.Position.X);
        if (Math.Abs(_dragSeconds - prev) < 1e-6) return;

        Invalidate();
        long now = Environment.TickCount64;
        if (now - _lastPreviewTick >= PreviewIntervalMs && Math.Abs(_dragSeconds - _lastPreviewSeconds) >= 0.01)
        {
            (_lastPreviewTick, _lastPreviewSeconds) = (now, _dragSeconds);
            ScrubPreview?.Invoke(_dragSeconds);
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _activePointerId) return;
        var pt = e.GetCurrentPoint(this);
        (_dragSeconds, _dragging) = (XToSeconds(pt.Position.X), false);
        ReleasePointerCapture(e.Pointer);
        ScrubCompleted?.Invoke(_dragSeconds);
        Invalidate();
        e.Handled = true;
    }
}
