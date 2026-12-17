namespace ClipVault.ViewModels;

public sealed record QualityOption(string Key, string Label);

public sealed class MainViewModel : ObservableObject
{
    private bool _hasFile;
    private string _statusText = "";
    private string _noticeText = "";
    private string _proxyStatusText = "";
    private string _playPauseLabel = "播放";
    private bool _isPaused = true;
    private string _playbackBadge = "";
    private string _mediaInfoText = "";
    private string _timeText = "--:-- / --:--";
    private double _positionSeconds;
    private double _durationSeconds;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();
    private IReadOnlyList<QualityOption> _qualityOptions = Array.Empty<QualityOption>();
    private QualityOption? _selectedQuality;

    public bool HasFile
    {
        get => _hasFile;
        set
        {
            if (Set(ref _hasFile, value)) OnPropertyChanged(nameof(ShowEmptyHint));
        }
    }

    public bool ShowEmptyHint => !_hasFile;

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    /// <summary>启动环境提示（缺工具等），非空时在工具栏右侧以警示色展示。</summary>
    public string NoticeText
    {
        get => _noticeText;
        set
        {
            if (Set(ref _noticeText, value)) OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrEmpty(_noticeText);

    public string ProxyStatusText
    {
        get => _proxyStatusText;
        set => Set(ref _proxyStatusText, value);
    }

    public string PlayPauseLabel
    {
        get => _playPauseLabel;
        set => Set(ref _playPauseLabel, value);
    }

    public bool IsPaused
    {
        get => _isPaused;
        set => Set(ref _isPaused, value);
    }

    /// <summary>当前播放源徽标：原片/代理 · 分辨率 · 编码 · 硬解。</summary>
    public string PlaybackBadge
    {
        get => _playbackBadge;
        set => Set(ref _playbackBadge, value);
    }

    /// <summary>原片技术参数摘要（来自 FFprobe）。</summary>
    public string MediaInfoText
    {
        get => _mediaInfoText;
        set => Set(ref _mediaInfoText, value);
    }

    public string TimeText
    {
        get => _timeText;
        private set => Set(ref _timeText, value);
    }

    public double PositionSeconds
    {
        get => _positionSeconds;
        set
        {
            if (double.IsNaN(value) || value < 0) value = 0;
            if (Set(ref _positionSeconds, value)) UpdateTimeText();
        }
    }

    public double DurationSeconds
    {
        get => _durationSeconds;
        set
        {
            if (double.IsNaN(value) || value < 0) value = 0;
            if (Set(ref _durationSeconds, value)) UpdateTimeText();
        }
    }

    public IReadOnlyList<double> Keyframes
    {
        get => _keyframes;
        set => Set(ref _keyframes, value);
    }

    public IReadOnlyList<QualityOption> QualityOptions
    {
        get => _qualityOptions;
        set => Set(ref _qualityOptions, value);
    }

    public QualityOption? SelectedQuality
    {
        get => _selectedQuality;
        set => Set(ref _selectedQuality, value);
    }

    public void SetPosition(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) return;
        if (_durationSeconds > 0 && seconds > _durationSeconds) seconds = _durationSeconds;
        PositionSeconds = seconds;
    }

    public void ResetForNewFile(double durationSeconds)
    {
        DurationSeconds = durationSeconds > 0 ? durationSeconds : 0;
        PositionSeconds = 0;
        Keyframes = Array.Empty<double>();
        PlaybackBadge = "";
        MediaInfoText = "";
        ProxyStatusText = "";
    }

    private void UpdateTimeText()
    {
        var pos = FormatTime(_positionSeconds);
        var dur = _durationSeconds > 0 ? FormatTime(_durationSeconds) : "--:--";
        TimeText = $"{pos} / {dur}";
    }

    public static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        return $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }
}
