namespace ClipVault.Editing;

/// <summary>时间轴视口（缩放 / 平移）纯逻辑：整片适配 = 1×；最大放大到可视跨度约 <see cref="MinVisibleSpanSeconds"/> 秒（片长不足该值时保持 1×）。缩放保持锚点时间在视口中的相对位置不变，视口始终落在 [0, Duration] 内。</summary>
public sealed class TimelineViewport
{
    public const double MinVisibleSpanSeconds = 2.0;
    private double _duration, _zoom = 1.0, _viewStart;

    public double Duration
    {
        get => _duration;
        set
        {
            _duration = value > 0 && !double.IsNaN(value) ? value : 0;
            Clamp();
        }
    }
    public double Zoom => _zoom;
    public double MaxZoom => _duration <= MinVisibleSpanSeconds ? 1.0 : _duration / MinVisibleSpanSeconds;
    public bool IsZoomed => _zoom > 1.0 + 1e-6;
    public double Span => _duration <= 0 ? 0 : _duration / _zoom;
    public double ViewStart => _viewStart;
    public double ViewEnd => _duration <= 0 ? 0 : Math.Min(_duration, _viewStart + Span);
    public void Reset() => (_zoom, _viewStart) = (1.0, 0);

    public void SetZoom(double zoom, double anchorSeconds)
    {
        if (_duration <= 0)
        {
            Reset();
            return;
        }
        zoom = Math.Clamp(double.IsNaN(zoom) ? 1.0 : zoom, 1.0, MaxZoom);
        double anchor = Math.Clamp(double.IsNaN(anchorSeconds) ? 0 : anchorSeconds, 0, _duration);
        double rel = Span > 0 ? Math.Clamp((anchor - _viewStart) / Span, 0, 1) : 0;
        _zoom = zoom;
        _viewStart = anchor - rel * Span;
        Clamp();
    }
    public void ZoomBy(double factor, double anchorSeconds)
    {
        if (!double.IsNaN(factor) && factor > 0) SetZoom(_zoom * factor, anchorSeconds);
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
    public void PanToFraction(double fraction)
    {
        if (_duration > 0) PanTo(Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * _duration);
    }
    public double TimeToFraction(double seconds) => Span > 0 ? (seconds - _viewStart) / Span : 0;
    public double FractionToTime(double fraction)
    {
        double span = Span;
        return span <= 0 ? 0 : _viewStart + Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * span;
    }
    private void Clamp()
    {
        if (_duration <= 0)
        {
            (_zoom, _viewStart) = (1.0, 0);
            return;
        }
        _zoom = Math.Clamp(_zoom, 1.0, MaxZoom);
        _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, _duration - _duration / _zoom));
    }
}
