using ClipVault.Config;
using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.ViewModels;
using ClipVault.Win.Controls;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ClipVault.Win;

/// <summary>设置套用模块的对外面：设置订阅、设置对话框保存与自测经此套用界面/播放器/缓存，不直接触碰各控件与套用顺序。</summary>
internal interface ISettingsApplier
{
    bool ShowThumbnails { get; }
    bool ShowWaveform { get; }
    void ApplySettings(AppConfig updated);
    void OnSettingsChanged(AppConfig previous, AppConfig current);
    void ApplyThemeFromConfig();
    void SyncTimelineInteractionSettings();
    void ApplyEditDisplayFromConfig();
    void SyncDisplayFlagsFromConfig();
    void ApplyDisplayFlagsToUi();
    void SetEditDisplayFlags(bool showThumbnails, bool showWaveform, bool persist);
    void UpdateEditTimelineHeight();
}

/// <summary>设置套用模块：独占设置即时生效的套用链路（主题/时间轴交互/剪辑台显示标志）与显示标志状态。
/// 套用顺序与显示标志状态由模块持有；窗口能力（响应式布局触发）与 XAML 控件经构造注入，
/// 剪辑会话能力（等待视频判定/键帧刷新）由窗口在剪辑会话模块构造完成后经 BindEditSession 构造后绑定，
/// 打破两模块间的构造期循环，模块不回指窗口。</summary>
internal sealed class SettingsApplier : ISettingsApplier
{
    private readonly MainViewModel _vm;
    private readonly EditWorkspace _edit;
    private Func<bool> _isEditAwaitingVideo = () => false;
    private Action _refreshKeyframeText = () => { };
    private readonly TimelineVisualSession _visuals;
    private readonly TimelineCanvas _timeline;
    private readonly ToggleButton _thumbToggle;
    private readonly ToggleButton _waveToggle;
    private readonly Grid _root;
    private readonly TextBlock _timelineGestureHint;
    private readonly Func<MediaInfo?> _mediaInfo;
    private readonly Func<IPlaybackSourcePlayer?> _player;
    private readonly Action _applyResponsiveLayout;

    private bool _showThumbnails = true;
    private bool _showWaveform = true;

    internal SettingsApplier(
        MainViewModel vm,
        EditWorkspace edit,
        TimelineVisualSession visuals,
        TimelineCanvas timeline,
        ToggleButton thumbToggle,
        ToggleButton waveToggle,
        Grid root,
        TextBlock timelineGestureHint,
        Func<MediaInfo?> mediaInfo,
        Func<IPlaybackSourcePlayer?> player,
        Action applyResponsiveLayout)
    {
        _vm = vm;
        _edit = edit;
        _visuals = visuals;
        _timeline = timeline;
        _thumbToggle = thumbToggle;
        _waveToggle = waveToggle;
        _root = root;
        _timelineGestureHint = timelineGestureHint;
        _mediaInfo = mediaInfo;
        _player = player;
        _applyResponsiveLayout = applyResponsiveLayout;
    }

    /// <summary>缩略图显示标志只读转发：状态归本模块，窗口与模块委托经此读取。</summary>
    public bool ShowThumbnails => _showThumbnails;

    /// <summary>声波图显示标志只读转发：状态归本模块，窗口与模块委托经此读取。</summary>
    public bool ShowWaveform => _showWaveform;

    /// <summary>构造后绑定剪辑会话能力：窗口在剪辑会话模块构造完成后注入等待视频判定与键帧刷新，两模块间不形成构造期循环。</summary>
    internal void BindEditSession(Func<bool> isEditAwaitingVideo, Action refreshKeyframeText)
    {
        _isEditAwaitingVideo = isEditAwaitingVideo;
        _refreshKeyframeText = refreshKeyframeText;
    }

    public void ApplySettings(AppConfig updated)
    {
        bool saved = AppServices.Settings.Commit(updated);
        var cfg = AppServices.Settings.Current;
        _vm.ReportStatus(saved
            ? "设置已保存（界面主题/时间轴/键鼠/剪辑台显示/导出默认值立即生效；默认画质与工具路径下次启动生效）"
            : "设置已应用，但写入 config.json 失败（只读介质？）");
        DiagLog.Write(
            $"settings saved={saved}: window={cfg.KeyframeWindowSeconds}s threads={cfg.KeyframeThreads} " +
            $"cache={cfg.KeyframeCacheCapacity}/{cfg.KeyframeCacheTtlDays}d seek={cfg.SeekStepSeconds}s quality={cfg.DefaultQuality} " +
            $"thumbnails={cfg.ShowThumbnails} waveform={cfg.ShowWaveform} waveHeight={cfg.WaveformHeight} theme={cfg.ThemeMode} " +
            $"timecode={cfg.TimecodeDisplay} hwdec={cfg.HardwareDecode} scaling={cfg.VideoScaling}");
    }

    /// <summary>设置 module 变更订阅点：按 DiffImmediate 清单集中套用界面/播放器/缓存；清单为空（仅下次启动生效字段或音量变化）时跳过。</summary>
    public void OnSettingsChanged(AppConfig previous, AppConfig current)
    {
        if (SettingsModule.DiffImmediate(previous, current).IsEmpty) return;
        AppServices.Keyframes.ApplySettings(current.KeyframeCacheCapacity, current.KeyframeCacheTtlDays);
        ApplyThemeFromConfig();
        SyncTimelineInteractionSettings();
        ApplyEditDisplayFromConfig();
        UpdateEditTimelineHeight();
        _applyResponsiveLayout();
        _vm.TimecodeDisplay = current.TimecodeDisplay;
        _vm.FrameRate = _mediaInfo()?.Video?.Fps ?? _vm.FrameRate;
        var player = _player();
        player?.SetPreviewScaling(current.VideoScaling);
        player?.SetHardwareDecode(current.HardwareDecode);
    }

    public void ApplyThemeFromConfig() => ThemeUtil.Apply(_root, AppServices.Settings.Current.ThemeMode);

    public void SyncTimelineInteractionSettings()
    {
        if (_timeline is null)
            return;
        var cfg = AppServices.Settings.Current;
        _timeline.WaveformHeight = cfg.WaveformHeight;
        _timeline.ShowKeyframeDensity = cfg.ShowKeyframeDensity;
        _timeline.WheelSensitivity = cfg.WheelSensitivity;
        _timeline.WheelInvert = cfg.WheelInvert;
        _timeline.WheelZoomModifier = cfg.WheelZoomModifierKey;
        _timeline.WheelFrameModifier = cfg.WheelFrameModifierKey;
        _timeline.WheelKeyframeModifier = cfg.WheelKeyframeModifierKey;
        _timeline.SegmentSelectModifier = cfg.SegmentModifierKey;
        double fps = _mediaInfo()?.Video?.Fps ?? 0;
        _timeline.FrameDurationSeconds = fps > 0 ? 1.0 / fps : 1.0 / 25.0;
        if (_timelineGestureHint is not null)
        {
            _timelineGestureHint.Text = $"{ModifierLabel(cfg.WheelZoomModifierKey)}+滚轮 缩放 · " +
                $"{ModifierLabel(cfg.WheelFrameModifierKey)}+滚轮 逐帧 · {ModifierLabel(cfg.WheelKeyframeModifierKey)}+滚轮 逐关键帧";
        }
    }

    internal static string ModifierLabel(string key) => key switch
    {
        "alt" => "Alt",
        "shift" => "Shift",
        _ => "Ctrl",
    };

    public void ApplyEditDisplayFromConfig()
        => SetEditDisplayFlags(AppServices.Settings.Current.ShowThumbnails, AppServices.Settings.Current.ShowWaveform, persist: false);

    public void SyncDisplayFlagsFromConfig()
    {
        var cfg = AppServices.Settings.Current;
        (_showThumbnails, _showWaveform) = (cfg.ShowThumbnails, cfg.ShowWaveform);
        ApplyDisplayFlagsToUi();
        _visuals.SetEnabled(_showThumbnails, _showWaveform);
    }

    public void ApplyDisplayFlagsToUi()
    {
        (_timeline.ShowThumbnails, _timeline.ShowWaveform) = (_showThumbnails, _showWaveform);
        if (_thumbToggle is not null)
            _thumbToggle.IsChecked = _showThumbnails;
        if (_waveToggle is not null)
            _waveToggle.IsChecked = _showWaveform;
    }

    public void SetEditDisplayFlags(bool showThumbnails, bool showWaveform, bool persist)
    {
        (_showThumbnails, _showWaveform) = (showThumbnails, showWaveform);
        if (_timeline is not null)
        {
            ApplyDisplayFlagsToUi();
            UpdateEditTimelineHeight();
        }
        _visuals.SetEnabled(showThumbnails, showWaveform);
        if (_timeline is not null)
        {
            if (_edit.IsEditing)
                _refreshKeyframeText();
            else if (_isEditAwaitingVideo())
                _timeline.WaveformPlaceholder = showWaveform ? "打开视频后生成声波图" : "";
        }
        if (persist)
            AppServices.Settings.SaveEditDisplayFlags(showThumbnails, showWaveform);
    }

    public void UpdateEditTimelineHeight()
    {
        if (_timeline is null || (!_edit.IsEditing && !_isEditAwaitingVideo()))
            return;
        _timeline.Height = TimelineLayout.ComputeHeight(
            _showThumbnails, _showWaveform, AppServices.Settings.Current.WaveformHeight);
    }
}
