namespace ClipVault.Editing;

/// <summary>
/// 时间轴视口（缩放 / 平移）纯逻辑：整片适配 = 1×；最大放大到可视跨度约 <see cref="MinVisibleSpanSeconds"/> 秒
/// （片长不足该值时保持 1×）。缩放保持锚点时间在视口中的相对位置不变，视口始终落在 [0, Duration] 内。
/// </summary>
public sealed class TimelineViewport
{
    /// <summary>放大到最大时视口的最小跨度（秒）；长视频也不会无限放大到帧级。</summary>
    public const double MinVisibleSpanSeconds = 2.0;

    private double _duration;
    private double _zoom = 1.0;
    private double _viewStart;

    public double Duration
    {
        get => _duration;
        set
        {
            _duration = value > 0 && !double.IsNaN(value) ? value : 0;
            Clamp();
        }
    }

    /// <summary>缩放倍率：1 = 整片适配，上限为 Duration / MinVisibleSpanSeconds。</summary>
    public double Zoom => _zoom;

    public double MaxZoom => _duration <= MinVisibleSpanSeconds ? 1.0 : _duration / MinVisibleSpanSeconds;

    public bool IsZoomed => _zoom > 1.0 + 1e-6;

    /// <summary>当前可视跨度（秒）。</summary>
    public double Span => _duration <= 0 ? 0 : _duration / _zoom;

    public double ViewStart => _viewStart;

    public double ViewEnd => _duration <= 0 ? 0 : Math.Min(_duration, _viewStart + Span);

    public void Reset()
    {
        _zoom = 1.0;
        _viewStart = 0;
    }

    /// <summary>设置缩放倍率并保持 anchorSeconds 在视口中的相对位置；倍率收敛到 [1, MaxZoom]。</summary>
    public void SetZoom(double zoom, double anchorSeconds)
    {
        if (_duration <= 0)
        {
            Reset();
            return;
        }
        zoom = Math.Clamp(double.IsNaN(zoom) ? 1.0 : zoom, 1.0, MaxZoom);
        double anchor = Math.Clamp(double.IsNaN(anchorSeconds) ? 0 : anchorSeconds, 0, _duration);
        double oldSpan = Span;
        double rel = oldSpan > 0 ? Math.Clamp((anchor - _viewStart) / oldSpan, 0, 1) : 0;
        _zoom = zoom;
        double span = Span;
        _viewStart = anchor - rel * span;
        Clamp();
    }

    /// <summary>按倍率缩放（factor &gt; 1 放大，&lt; 1 缩小），anchorSeconds 为锚点时间。</summary>
    public void ZoomBy(double factor, double anchorSeconds)
    {
        if (double.IsNaN(factor) || factor <= 0) return;
        SetZoom(_zoom * factor, anchorSeconds);
    }

    public void PanTo(double viewStart)
    {
        _viewStart = double.IsNaN(viewStart) ? 0 : viewStart;
        Clamp();
    }

    public void PanBy(double deltaSeconds)
    {
        if (double.IsNaN(deltaSeconds)) return;
        _viewStart += deltaSeconds;
        Clamp();
    }

    /// <summary>按整片归一化位置平移（底部视口条拖动）：fraction 为视口起点占全片时长的比例。</summary>
    public void PanToFraction(double fraction)
    {
        if (_duration <= 0) return;
        double f = Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1);
        PanTo(f * _duration);
    }

    /// <summary>时间 → 视口内归一化位置（0 = 视口左缘，1 = 视口右缘；视口外可超出 [0,1]）。</summary>
    public double TimeToFraction(double seconds)
    {
        double span = Span;
        return span > 0 ? (seconds - _viewStart) / span : 0;
    }

    /// <summary>视口内归一化位置 → 时间（fraction 收敛到 [0,1]）。</summary>
    public double FractionToTime(double fraction)
    {
        double span = Span;
        if (span <= 0) return 0;
        return _viewStart + Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * span;
    }

    private void Clamp()
    {
        if (_duration <= 0)
        {
            _zoom = 1.0;
            _viewStart = 0;
            return;
        }
        _zoom = Math.Clamp(_zoom, 1.0, MaxZoom);
        double span = _duration / _zoom;
        _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, _duration - span));
    }
}
