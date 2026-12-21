using System.Diagnostics;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.ViewModels;
using ClipVault.Win.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win;

/// <summary>播放控制模块的对外面：壳层其他模块与自测经此访问播放控制，不直接触碰播放器与播放栏控件。</summary>
internal interface IPlayerController
{
    IPlaybackSourcePlayer? Player { get; }
    Task<bool> EnsureReadyAsync();
    void SetPlayer(IPlaybackSourcePlayer player);
    void ClearPlayer();
    void ResetSystemFallback();
    void TogglePlayPause();
    void ResumePlayback();
    void ToggleMute();
    void StepVolume(int delta);
    void OnVolumeSliderChanged(int percent);
    void SyncVolumeUi();
    void HandleScrubStarted(double seconds);
    void HandleScrubPreview(double seconds);
    void HandleScrubCompleted(double seconds);
    void HandleWheelSeek(double target);
    void HandleRelativeSeek(double delta);
    void PauseForPlayerHidden();
    void SaveWatchProgressNow();
    void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null);
    void UpdateBadge();
    void OnFileLoadFailed(string message);
    bool TrySystemFallback(string reason, Action<string>? launcher = null, Action<Process>? started = null, string? pathOverride = null);
}

/// <summary>播放控制模块：独占 IPlaybackSourcePlayer 的创建与持有、播放栏/音量 UI 同步、seek 链路、
/// 音量/静音实时写入口与防抖落盘、播放进度保存、播放源状态机宿主与系统播放器兜底（ADR-0010）。
/// 窗口能力（句柄、关闭态、剪辑态、条目 id）与 XAML 控件经构造注入，模块不回指窗口。</summary>
internal sealed class PlayerController : IPlayerController
{
    /// <summary>播放栏控件集合：模块是这些控件的唯一写入方。</summary>
    internal sealed record PlayerControls(
        Control PlayPauseButton,
        Microsoft.UI.Xaml.Controls.Primitives.ToggleButton MuteButton,
        TextBlock MuteIcon,
        Slider VolumeSlider,
        TextBlock VolumeTextBlock,
        TextBlock PlaybackBadgeTextBlock);

    private readonly MainViewModel _vm;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<bool> _isClosing;
    private readonly Func<long?> _currentEntryId;
    private readonly Func<bool> _isEditing;
    private readonly Func<Task<IntPtr>> _ensureMainHwndAsync;
    private readonly Func<IntPtr, Task> _onChildWindowCreated;
    private readonly Action _onReposition;
    private readonly Func<double> _toolbarActualHeight;
    private readonly string _libmpvPath;
    private readonly Action<string> _setSelectedQualitySilently;
    private readonly Func<Action<string>?> _systemOpenLauncherOverride;
    private readonly PlayerControls _controls;
    private PlaybackSourceMachine _source = null!;
    private IPlaybackSourcePlayer? _player;
    private bool _syncingVolume;
    private int _volumeSaveGen;
    private bool _systemFallbackAttempted;

    /// <summary>关键帧窗口请求转发：由窗口接到剪辑会话的请求后回填（剪辑会话归 EditSessionController）。</summary>
    internal Action<double>? RequestKeyframeWindow { get; set; }

    internal IPlaybackSourceHost Host { get; }

    internal PlayerController(
        MainViewModel vm,
        DispatcherQueue dispatcher,
        Func<bool> isClosing,
        Func<long?> currentEntryId,
        Func<bool> isEditing,
        Func<Task<IntPtr>> ensureMainHwndAsync,
        Func<IntPtr, Task> onChildWindowCreated,
        Action onReposition,
        Func<double> toolbarActualHeight,
        string libmpvPath,
        Action<string> setSelectedQualitySilently,
        Func<Action<string>?> systemOpenLauncherOverride,
        PlayerControls controls)
    {
        Host = new PlaybackSourceHost(this);
        _vm = vm;
        _dispatcher = dispatcher;
        _isClosing = isClosing;
        _currentEntryId = currentEntryId;
        _isEditing = isEditing;
        _ensureMainHwndAsync = ensureMainHwndAsync;
        _onChildWindowCreated = onChildWindowCreated;
        _onReposition = onReposition;
        _toolbarActualHeight = toolbarActualHeight;
        _libmpvPath = libmpvPath;
        _setSelectedQualitySilently = setSelectedQualitySilently;
        _systemOpenLauncherOverride = systemOpenLauncherOverride;
        _controls = controls;
    }

    /// <summary>播放源状态机在窗口构造期晚于本模块创建，创建后挂接（本模块经其宿主接口驱动状态机）。</summary>
    internal void AttachSource(PlaybackSourceMachine source) => _source = source;

    public IPlaybackSourcePlayer? Player => _player;

    public Task<bool> EnsureReadyAsync() => EnsureMpvAsync();

    public void SetPlayer(IPlaybackSourcePlayer player)
    {
        _player = player;
        _source.Player = player;
    }

    public void ClearPlayer()
    {
        _player = null;
        _source.Player = null;
    }

    public void ResetSystemFallback() => _systemFallbackAttempted = false;

    private async Task<bool> EnsureMpvAsync()
    {
        if (_player is not null)
            return true;
        IntPtr main = await _ensureMainHwndAsync();
        if (main == IntPtr.Zero)
            return false;
        for (int i = 0; i < 200 && _toolbarActualHeight() <= 0; i++)
        {
            // 固定等待：等 XAML 布局给出工具栏实际高度
            await Task.Delay(15);
        }
        if (_libmpvPath.Length == 0)
            return false;
        try
        {
            MpvNative.RegisterResolver(_libmpvPath);
            IntPtr child = Win32.CreateWindowExW(
                0, "STATIC", "ClipVaultMpvChild",
                Win32.WsChild | Win32.WsVisible | Win32.WsClipChildren | Win32.WsClipSiblings,
                0, 0, 16, 16, main, IntPtr.Zero, Win32.GetModuleHandleW(null), IntPtr.Zero);
            if (child == IntPtr.Zero)
                return false;
            _ = _onChildWindowCreated(child);
            var mpv = new MpvPlayer { HardwareDecodeEnabled = AppServices.Settings.Current.HardwareDecode };
            WirePlayerEvents(mpv);
            mpv.Initialize(child);
            mpv.SetHardwareDecode(AppServices.Settings.Current.HardwareDecode);
            mpv.SetPreviewScaling(AppServices.Settings.Current.VideoScaling);
            mpv.SetVolume((int)Math.Round(_vm.VolumePercent));
            mpv.SetMute(_vm.IsMuted);
            SetPlayer(mpv);
            _onReposition();
            // libmpv 嵌入模式会把自己的子窗口设为 WS_DISABLED，Windows 会把悬停在该区域的指针显示为忙碌转圈；
            // 子窗口在首个文件开始加载后才由 mpv 创建：不阻塞打开流程，后台等它出现后重新启用，
            // 让 mpv 自己处理指针（箭头 / 播放时自动隐藏）。mpv 已禁用输入绑定，且点击不会夺走焦点。
            DiagLog.Write($"win mpv initialized: clientApi={mpv.ApiVersionText}, hwnd=0x{child.ToInt64():X}");
            return true;
        }
        catch (Exception ex)
        {
            DiagLog.Write("win mpv init failed: " + ex);
            _vm.ReportStatus("播放器初始化失败：" + ex.Message);
            return false;
        }
    }

    private void WirePlayerEvents(MpvPlayer player)
    {
        void OnUi(Action action) => _dispatcher.TryEnqueue(() =>
        {
            if (_isClosing() || !ReferenceEquals(_player, player))
                return;
            action();
        });
        player.FileLoaded += _ => OnUi(_source.OnFileLoaded);
        player.FileLoadFailed += message => OnUi(() => OnFileLoadFailed(message));
        player.PositionChanged += seconds => OnUi(() =>
        {
            if (_vm.IsEnded && player.EofReached)
            {
                // 片尾停帧时保持进度条与时间显示在完整时长（mpv 最后一条 time-pos 常为 11.99）
                _vm.PositionSeconds = _source.Duration > 0 ? _source.Duration : seconds;
                RequestKeyframeWindow?.Invoke(_vm.PositionSeconds);
                return;
            }
            _vm.SetPosition(seconds);
            RequestKeyframeWindow?.Invoke(seconds);
        });
        player.DurationChanged += duration => OnUi(() =>
        {
            if (_source.UpdateDurationIfUnset(duration))
                _vm.DurationSeconds = duration;
        });
        player.PausedChanged += paused => OnUi(() => ApplyPlaybackUi(paused, player.EofReached));
        player.EofChanged += eof => OnUi(
            () => ApplyPlaybackUi(player.IsPaused, eof, eof && _source.Duration > 0 ? _source.Duration : null));
        player.HwdecChanged += _ => OnUi(UpdateBadge);
        player.VideoCodecChanged += _ => OnUi(UpdateBadge);
        player.DimensionsChanged += _ => OnUi(UpdateBadge);
    }

    public void OnFileLoadFailed(string message)
    {
        if (_source.OnFileLoadFailed(message))
            return;
        _vm.HasFile = false;
        // libmpv 应用内播放失败：兜底用系统默认播放器打开原片（每次打开文件只尝试一次）
        if (!_systemFallbackAttempted && !_isClosing() && _source.OriginalPath != null)
        {
            _systemFallbackAttempted = true;
            _ = TrySystemFallback(message);
            return;
        }
        _vm.ReportStatus("加载失败：" + message);
    }

    public bool TrySystemFallback(string reason, Action<string>? launcher = null, Action<Process>? started = null, string? pathOverride = null)
    {
        var path = pathOverride ?? _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return RejectFallback($"应用内播放失败（{reason}），未找到原片，无法用系统播放器兜底");
        if (!VideoFormats.IsVideoPath(path))
            return RejectFallback($"应用内播放失败（{reason}），非视频文件不调用系统播放器兜底：{Path.GetFileName(path)}");
        var err = SystemPlayer.Open(path, launcher ?? _systemOpenLauncherOverride?.Invoke(), started);
        if (err != null)
        {
            _vm.ReportStatus($"应用内播放失败（{reason}），系统播放器兜底失败：{err}");
            DiagLog.Write($"system fallback failed: reason={reason} err={err}");
            return false;
        }
        _vm.ReportStatus($"应用内播放失败（{reason}），已用系统默认播放器打开：{Path.GetFileName(path)}");
        DiagLog.Write($"system player fallback: reason={reason} path={path}");
        return true;
    }

    private bool RejectFallback(string message)
    {
        _vm.ReportStatus(message);
        return false;
    }

    public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
    {
        _vm.ApplyPlaybackState(paused, ended, positionSeconds);
        UpdateBadge();
    }

    public void UpdateBadge()
    {
        if (_player is null || !_vm.HasFile)
        {
            _vm.PlaybackBadge = "";
            return;
        }
        var parts = new List<string> { _source.CurrentSourceLabel };
        long w = _player.VideoWidth, h = _player.VideoHeight;
        if (w > 0 && h > 0)
            parts.Add($"{w}×{h}");
        if (_player.VideoCodec.Length > 0)
            parts.Add(ShortCodecName(_player.VideoCodec));
        string hw = _player.HwdecCurrent;
        parts.Add(hw switch
        {
            "" => "解码信息…",
            "no" => "软件解码",
            _ => $"{hw.ToUpperInvariant()} 硬解",
        });
        if (_vm.IsEnded)
            parts.Add("已播放完毕");
        _vm.PlaybackBadge = string.Join(" · ", parts);
    }

    private static string ShortCodecName(string codec)
    {
        if (string.IsNullOrEmpty(codec))
            return "";
        int idx = codec.IndexOf(" / ", StringComparison.Ordinal);
        if (idx > 0)
            codec = codec[..idx];
        idx = codec.IndexOf(" (", StringComparison.Ordinal);
        if (idx > 0)
            codec = codec[..idx];
        return codec.Trim();
    }

    public void TogglePlayPause()
    {
        if (_player is null || !_vm.HasFile)
            return;
        if (_player.IsPaused)
        {
            // 片尾重播判定同时看 eof-reached、界面结束态与近似片尾位置，避免属性事件先后竞争导致“点了没反应”
            bool atEnd = _player.EofReached || _vm.IsEnded
                         || (_source.Duration > 0 && _player.Position >= _source.Duration - 0.05);
            if (atEnd)
                _player.SeekExact(0);
            _player.SetPaused(false);
            ApplyPlaybackUi(false, false, atEnd ? 0 : null);
        }
        else
        {
            _player.SetPaused(true);
            ApplyPlaybackUi(true, false);
            SaveWatchProgressNow();
        }
    }

    public void ResumePlayback()
    {
        if (_player is null || !_vm.HasFile || !_player.IsPaused)
            return;
        bool atEnd = _player.EofReached || _vm.IsEnded
                     || (_source.Duration > 0 && _player.Position >= _source.Duration - 0.05);
        if (atEnd)
            _player.SeekExact(0);
        _player.SetPaused(false);
        ApplyPlaybackUi(false, false, atEnd ? 0 : null);
    }

    /// <summary>暂停/切回媒体库/关闭时把当前播放位置（秒）写回当前条目；仅原片已加载且已入库时写入。</summary>
    public void SaveWatchProgressNow()
    {
        long? entryId = _currentEntryId();
        var player = _player;
        if (entryId is not long id || player is null || !player.IsInitialized || string.IsNullOrEmpty(player.CurrentPath))
            return;
        try
        {
            double position = player.Position;
            if (double.IsNaN(position) || double.IsInfinity(position) || position <= 0)
                return;
            AppServices.Library.RecordWatchProgress(id, position);
        }
        catch (Exception ex)
        {
            DiagLog.Write("record watch progress failed: " + ex.Message);
        }
    }

    public void HandleRelativeSeek(double delta)
    {
        if (_player is null || !_vm.HasFile)
            return;
        double target = Math.Max(0, _player.Position + delta);
        if (_source.Duration > 0 && target > _source.Duration - 0.05)
            target = Math.Max(0, _source.Duration - 0.05);
        MarkSeekedAwayFromEnd(target);
        RequestKeyframeWindow?.Invoke(target);
        _player.SeekExact(target);
    }

    private void MarkSeekedAwayFromEnd(double target)
    {
        if (!_vm.IsEnded && !_player!.EofReached)
            return;
        if (_source.Duration > 0 && target >= _source.Duration - 0.02)
            return;
        ApplyPlaybackUi(_player!.IsPaused, false);
    }

    private bool CanScrub => !_isClosing() && _player != null && _vm.HasFile;

    public void HandleScrubStarted(double seconds)
    {
        if (!CanScrub)
            return;
        // 单击任意位置：精确 seek；播放页恢复播放，剪辑台保持暂停（暂停点进度条只 seek）
        MarkSeekedAwayFromEnd(seconds);
        RequestKeyframeWindow?.Invoke(seconds);
        _player!.SeekExact(seconds);
        if (!_isEditing() && (_player.IsPaused || _player.EofReached))
        {
            _player.SetPaused(false);
            ApplyPlaybackUi(false, _source.Duration > 0 && seconds >= _source.Duration - 0.02);
        }
    }

    public void HandleScrubPreview(double seconds)
    {
        if (!CanScrub)
            return;
        MarkSeekedAwayFromEnd(seconds);
        _player!.SeekKeyframe(seconds);
    }

    public void HandleScrubCompleted(double seconds)
    {
        if (!CanScrub)
            return;
        MarkSeekedAwayFromEnd(seconds);
        RequestKeyframeWindow?.Invoke(seconds);
        _player!.SeekExact(seconds);
    }

    public void HandleWheelSeek(double target)
    {
        if (_player is null || !_vm.HasFile)
            return;
        double duration = _source.Duration > 0 ? _source.Duration : _vm.DurationSeconds;
        target = Math.Clamp(target, 0, duration > 0 ? duration : target);
        MarkSeekedAwayFromEnd(target);
        RequestKeyframeWindow?.Invoke(target);
        _player.SeekExact(target);
        _vm.SetPosition(target);
    }

    /// <summary>切换视图时暂停播放并保存进度（播放器已释放则忽略）。</summary>
    public void PauseForPlayerHidden()
    {
        if (_player is { IsInitialized: true } && !string.IsNullOrEmpty(_player.CurrentPath))
        {
            try
            {
                _player.SetPaused(true);
                ApplyPlaybackUi(true, _player.EofReached);
            }
            catch
            {
                /* 切换视图时播放器已释放则忽略 */
            }
            SaveWatchProgressNow();
        }
    }

    public void ToggleMute() => SetMuted(!_vm.IsMuted);

    public void StepVolume(int delta)
    {
        int current = (int)Math.Round(_vm.VolumePercent);
        int next = Math.Clamp(current + delta, 0, 100);
        if (next == current)
            return;
        SetVolumePercent(next, persist: true);
    }

    private void SetMuted(bool muted)
    {
        _vm.IsMuted = muted;
        _player?.SetMute(muted);
        SyncVolumeUi();
        PersistVolumeSoon();
        DiagLog.Write($"volume mute={muted}");
    }

    private void SetVolumePercent(int percent, bool persist)
    {
        percent = Math.Clamp(percent, 0, 100);
        _vm.VolumePercent = percent;
        _player?.SetVolume(percent);
        SyncVolumeUi();
        if (persist)
            PersistVolumeSoon();
        DiagLog.Write($"volume percent={percent}");
    }

    /// <summary>音量滑块变更：同步期（界面回写）不触发，避免回环。</summary>
    public void OnVolumeSliderChanged(int percent)
    {
        if (!_syncingVolume)
            SetVolumePercent(percent, persist: true);
    }

    public void SyncVolumeUi()
    {
        if (_controls.VolumeSlider is null || _syncingVolume)
            return;
        _syncingVolume = true;
        try
        {
            double v = Math.Round(_vm.VolumePercent);
            if (Math.Abs(_controls.VolumeSlider.Value - v) > 0.01)
                _controls.VolumeSlider.Value = v;
            _controls.VolumeTextBlock.Text = _vm.VolumeText;
            bool muted = _vm.IsEffectivelyMuted;
            if (_controls.MuteButton.IsChecked != muted)
                _controls.MuteButton.IsChecked = muted;
            string glyph = muted ? "\uE74F" : "\uE767";
            if (_controls.MuteIcon.Text != glyph)
                _controls.MuteIcon.Text = glyph;
            ToolTipService.SetToolTip(_controls.MuteButton, _vm.MuteTooltip);
            AutomationProperties.SetName(_controls.MuteButton, _vm.MuteTooltip);
        }
        finally
        {
            _syncingVolume = false;
        }
    }

    /// <summary>音量/静音变更防抖 400ms 后写入 config.json（滑块拖动过程中不反复写盘）。</summary>
    private void PersistVolumeSoon() => _ = PersistVolumeAfterAsync(++_volumeSaveGen);

    private async Task PersistVolumeAfterAsync(int generation)
    {
        try
        {
            await Task.Delay(400);
        }
        catch
        {
            /* 忽略 */
        }
        if (generation != _volumeSaveGen || _isClosing())
            return;
        int percent = (int)Math.Round(_vm.VolumePercent);
        bool muted = _vm.IsMuted;
        bool saved = AppServices.Settings.SetPlaybackVolume(percent, muted);
        DiagLog.Write($"volume saved={saved} percent={percent} muted={muted}");
    }

    private sealed class PlaybackSourceHost : IPlaybackSourceHost
    {
        private readonly PlayerController _c;
        public PlaybackSourceHost(PlayerController controller) => _c = controller;
        public bool IsClosing => _c._isClosing();
        public bool HasFile => _c._vm.HasFile;
        public string SelectedQualityKey => _c._vm.SelectedQuality?.Key ?? PlaybackSourceMachine.SourceKey;
        public void PostToUi(Action action) => _c._dispatcher.TryEnqueue(() => action());
        public void SetSelectedQualitySilently(string key) => _c._setSelectedQualitySilently(key);
        public void SetProxyStatus(string text) => _c._vm.ReportProxyStatus(text);
        public void SetStatus(string text) => _c._vm.ReportStatus(text);
        public void SetHasFile(bool hasFile) => _c._vm.HasFile = hasFile;
        public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
            => _c.ApplyPlaybackUi(paused, ended, positionSeconds);
        public void RefreshPlaybackBadge() => _c.UpdateBadge();
        public void Log(string message) => DiagLog.Write(message);
    }
}
