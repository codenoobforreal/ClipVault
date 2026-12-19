using System.Collections.ObjectModel;
using ClipVault.Editing;

namespace ClipVault.ViewModels;

public sealed record QualityOption(string Key, string Label);

/// <summary>剪辑台就地反馈的语义级别（壳层映射到 InfoBar 外观）。</summary>
public enum EditFeedbackSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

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
    private bool _keyframesReady;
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
    private EditFeedbackSeverity _editMessageSeverity;
    private bool _canUndo;
    private bool _canRedo;
    private string _undoLabel = "撤销 (Ctrl+Z)";
    private string _redoLabel = "重做 (Ctrl+Y)";
    private string _editModeText = "";
    private double _volumePercent = 100;
    private bool _isMuted;

    // ---- 监听音量（播放与剪辑共用） ----

    /// <summary>监听音量百分比（0–100）；仅影响应用内播放，不改变导出音轨。</summary>
    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            double clamped = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 100);
            if (Set(ref _volumePercent, clamped))
            {
                OnPropertyChanged(nameof(VolumeText));
                OnPropertyChanged(nameof(IsEffectivelyMuted));
                OnPropertyChanged(nameof(MuteTooltip));
            }
        }
    }

    public string VolumeText => $"{Math.Round(_volumePercent):0}%";

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (Set(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(IsEffectivelyMuted));
                OnPropertyChanged(nameof(MuteTooltip));
            }
        }
    }

    /// <summary>静音开关打开或音量拉到 0 都视为无声（用于静音按钮图标与提示）。</summary>
    public bool IsEffectivelyMuted => _isMuted || _volumePercent <= 0;

    public string MuteTooltip => IsEffectivelyMuted ? "取消静音 (M)" : "静音 (M)";

    public bool HasFile
    {
        get => _hasFile;
        set
        {
            if (Set(ref _hasFile, value)) OnPropertyChanged(nameof(ShowEmptyHint));
        }
    }

    public bool ShowEmptyHint => !_hasFile;

    /// <summary>全局反馈：常驻状态栏。外部请用 ReportStatus，setter 仅类内可用。</summary>
    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>启动环境提示（缺工具等），非空时在工具栏右侧以警示色展示。外部请用 ReportBlockingNotice。</summary>
    public string NoticeText
    {
        get => _noticeText;
        private set
        {
            if (Set(ref _noticeText, value)) OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrEmpty(_noticeText);

    /// <summary>就地反馈：画质档位/代理状态，紧贴画质下拉框。外部请用 ReportProxyStatus。</summary>
    public string ProxyStatusText
    {
        get => _proxyStatusText;
        private set => Set(ref _proxyStatusText, value);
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

    /// <summary>剪辑台关键帧列表是否已补齐到全量（补齐前禁用吸附/添加片段/导出）。</summary>
    public bool KeyframesReady
    {
        get => _keyframesReady;
        set => Set(ref _keyframesReady, value);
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

    /// <summary>当前状态提示：未选中 / 待定起点 / 已选中片段（按 I/O 会分别落入新建或调整语义）。</summary>
    public string EditModeText
    {
        get => _editModeText;
        set => Set(ref _editModeText, value);
    }

    /// <summary>就地反馈：剪辑台操作结果。transient=true 时 4 秒后自动清空。setter 仅类内可用。</summary>
    public string EditMessage
    {
        get => _editMessage;
        private set
        {
            if (Set(ref _editMessage, value)) OnPropertyChanged(nameof(HasEditMessage));
        }
    }

    public bool HasEditMessage => !string.IsNullOrEmpty(_editMessage);

    public EditFeedbackSeverity EditMessageSeverity
    {
        get => _editMessageSeverity;
        private set => Set(ref _editMessageSeverity, value);
    }

    /// <summary>是否可撤销上一步片段操作（多步快照栈，深度上限由 EditWorkspace 控制）。</summary>
    public bool CanUndo
    {
        get => _canUndo;
        set => Set(ref _canUndo, value);
    }

    /// <summary>是否可重做被撤销的操作（新的片段操作会清空重做栈）。</summary>
    public bool CanRedo
    {
        get => _canRedo;
        set => Set(ref _canRedo, value);
    }

    /// <summary>撤销按钮文案：显示下一步将撤销的操作描述；栈空时为快捷键提示。</summary>
    public string UndoLabel
    {
        get => _undoLabel;
        set => Set(ref _undoLabel, value);
    }

    /// <summary>重做按钮文案：显示下一步将重做的操作描述；栈空时为快捷键提示。</summary>
    public string RedoLabel
    {
        get => _redoLabel;
        set => Set(ref _redoLabel, value);
    }

    // ---- 反馈三通道（单一入口，避免同一消息写多处） ----
    // 就地：EditMessage / ExportStatusText / ProxyStatusText 紧贴其触发控件
    // 全局：StatusText 常驻状态栏
    // 阻断：NoticeText 仅用于环境级错误

    private int _editMessageGeneration;

    /// <summary>就地反馈：剪辑台操作结果。severity 决定 InfoBar 语义级别；transient=true 时 4 秒后自动清空。</summary>
    public void ReportEditFeedback(string text, bool transient = false, EditFeedbackSeverity severity = EditFeedbackSeverity.Info)
    {
        var gen = ++_editMessageGeneration;
        EditMessageSeverity = severity;
        EditMessage = text;
        if (transient && !string.IsNullOrEmpty(text))
        {
            _ = ClearEditMessageAfterAsync(gen, 4000);
        }
    }

    private async Task ClearEditMessageAfterAsync(int generation, int delayMs)
    {
        await Task.Delay(delayMs);
        if (generation != _editMessageGeneration) return;
        EditMessage = "";
    }

    /// <summary>就地反馈：导出结果（紧贴导出按钮/进度条）。</summary>
    public void ReportExportFeedback(string text) => ExportStatusText = text;

    /// <summary>就地反馈：画质档位/代理状态（紧贴画质下拉框）。</summary>
    public void ReportProxyStatus(string text) => ProxyStatusText = text;

    /// <summary>全局反馈：常驻状态栏。</summary>
    public void ReportStatus(string text) => StatusText = text;

    /// <summary>阻断反馈：仅在缺工具等启动环境错误时使用。</summary>
    public void ReportBlockingNotice(string text) => NoticeText = text;

    public string SegmentCountText
    {
        get => _editSegmentCountText;
        set => Set(ref _editSegmentCountText, value);
    }

    /// <summary>就地反馈：导出结果（紧贴导出按钮/进度条）。setter 仅类内可用。</summary>
    public string ExportStatusText
    {
        get => _exportStatusText;
        private set => Set(ref _exportStatusText, value);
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
        KeyframesReady = false;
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
