using System.Collections.ObjectModel;
using ClipVault.Editing;

namespace ClipVault.ViewModels;

public sealed record QualityOption(string Key, string Label);

public sealed class MainViewModel : ObservableObject
{
    private bool _hasFile;
    private string _statusText = "";
    private string _noticeText = "";
    private string _proxyStatusText = "";
    private bool _isPaused = true;
    private bool _isEnded;
    private string _playbackBadge = "";
    private string _mediaInfoText = "";
    private string _timeText = "--:-- / --:--";
    private double _positionSeconds;
    private double _durationSeconds;
    private IReadOnlyList<double> _keyframes = Array.Empty<double>();
    private IReadOnlyList<QualityOption> _qualityOptions = Array.Empty<QualityOption>();
    private QualityOption? _selectedQuality;

    // ---- 剪辑台（M4） ----
    private bool _isEditing;
    private string _editButtonLabel = "剪辑";
    private string _editStartText = "0.000";
    private string _editEndText = "";
    private string _editMessage = "";
    private string _editSourceText = "";
    private string _editKeyframeText = "";
    private string _editSegmentCountText = "片段 0 个";
    private string _exportStatusText = "";
    private string _exportProgressText = "";
    private double _exportProgress;
    private bool _isExporting;
    private ClipSegment? _selectedSegment;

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

    /// <summary>播控按钮文案：由 IsPaused / IsEnded 派生，不允许外部直接赋值。</summary>
    public string PlayPauseLabel => IsEnded ? "重播" : (IsPaused ? "播放" : "暂停");

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (Set(ref _isPaused, value)) OnPropertyChanged(nameof(PlayPauseLabel));
        }
    }

    /// <summary>是否已播放到片尾并停在末帧（此时播放按钮显示「重播」）。</summary>
    public bool IsEnded
    {
        get => _isEnded;
        set
        {
            if (Set(ref _isEnded, value)) OnPropertyChanged(nameof(PlayPauseLabel));
        }
    }

    /// <summary>
    /// 播控 UI 状态的唯一入口。用一次调用写入暂停/结束/位置，派生文案由属性计算得到，
    /// 避免多个事件先后到达时按钮文案与播放器状态分叉（M0 与片尾两次修复的根因）。
    /// </summary>
    public void ApplyPlaybackState(bool paused, bool ended, double? positionSeconds = null)
    {
        IsEnded = ended;
        IsPaused = paused;
        if (positionSeconds.HasValue) PositionSeconds = positionSeconds.Value;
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

    // ---------------------------------------------------------------- 剪辑台（M4）

    /// <summary>当前剪辑台规划的片段列表（按导出顺序）。</summary>
    public ObservableCollection<ClipSegment> Segments { get; } = new();

    public bool HasSegments => Segments.Count > 0;

    public ClipSegment? SelectedSegment
    {
        get => _selectedSegment;
        set => Set(ref _selectedSegment, value);
    }

    public bool IsEditing
    {
        get => _isEditing;
        set => Set(ref _isEditing, value);
    }

    public string EditButtonLabel
    {
        get => _editButtonLabel;
        set => Set(ref _editButtonLabel, value);
    }

    public string EditSourceText
    {
        get => _editSourceText;
        set => Set(ref _editSourceText, value);
    }

    public string EditKeyframeText
    {
        get => _editKeyframeText;
        set => Set(ref _editKeyframeText, value);
    }

    public string EditStartText
    {
        get => _editStartText;
        set => Set(ref _editStartText, value);
    }

    public string EditEndText
    {
        get => _editEndText;
        set => Set(ref _editEndText, value);
    }

    public string EditMessage
    {
        get => _editMessage;
        set
        {
            if (Set(ref _editMessage, value)) OnPropertyChanged(nameof(HasEditMessage));
        }
    }

    public bool HasEditMessage => !string.IsNullOrEmpty(_editMessage);

    public string SegmentCountText
    {
        get => _editSegmentCountText;
        set => Set(ref _editSegmentCountText, value);
    }

    public string ExportStatusText
    {
        get => _exportStatusText;
        set => Set(ref _exportStatusText, value);
    }

    public string ExportProgressText
    {
        get => _exportProgressText;
        set => Set(ref _exportProgressText, value);
    }

    public double ExportProgress
    {
        get => _exportProgress;
        set => Set(ref _exportProgress, Math.Clamp(value, 0, 1));
    }

    public bool IsExporting
    {
        get => _isExporting;
        set => Set(ref _isExporting, value);
    }

    public void NotifySegmentsChanged()
    {
        OnPropertyChanged(nameof(HasSegments));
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
        ApplyPlaybackState(IsPaused, false, 0);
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
