using System.Diagnostics;
using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.ViewModels;
using ClipVault.Win.Controls;
using ClipVault.Win.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win;

/// <summary>剪辑台会话模块的对外面：窗口事件、快捷键与自测经此驱动剪辑会话，不直接触碰会话状态与关键帧解析。</summary>
internal interface IEditSessionController
{
    bool IsEditAwaitingVideo { get; }
    KeyframeSession? KeyframeSession { get; }
    Task<bool> EnterEditModeAsync();
    void ExitEditMode();
    void TeardownEditSession();
    Task OpenEntryInEditorAsync(LibraryEntry entry);
    void SetStartForSelectedSegment();
    void StartNewSegmentFromPlayhead();
    void SetEndFromPlayhead();
    void RemoveSelectedSegment();
    void SplitAtPlayhead();
    void Undo();
    void Redo();
    void ClearSelection();
    void SortSegmentsByStartTime();
    void SelectAndRemoveSegment(ClipSegment? segment);
    void RefreshKeyframeText();
}

/// <summary>剪辑台会话模块：独占剪辑会话生命周期（进入/退出/拆卸）、关键帧解析会话与编辑命令层。
/// 会话状态、代际与关键帧会话由模块持有；窗口能力（页面导航、控件显隐、布局刷新）与 XAML 控件经构造注入，模块不回指窗口。</summary>
internal sealed class EditSessionController : IEditSessionController
{
    private readonly MainViewModel _vm;
    private readonly EditWorkspace _edit;
    private readonly TimelineVisualSession _visuals;
    private readonly PlaybackSourceMachine _source;
    private readonly MediaTools _tools;
    private readonly IPlayerController _player;
    private readonly IVideoOpener _opener;
    private readonly ShellNavigator _nav;
    private readonly DispatcherQueue _dispatcher;
    private readonly TimelineCanvas _timeline;
    private readonly Border _editPanel;
    private readonly Grid _timelineZoomBar;
    private readonly Func<bool> _isClosing;
    private readonly Func<bool> _isTextInputFocused;
    private readonly Func<bool> _isWaveformEnabled;
    private readonly Func<bool> _isThumbnailsEnabled;
    private readonly Func<MediaInfo?> _mediaInfo;
    private readonly Action _showPlayerSurface;
    private readonly Action _showLibrarySurface;
    private readonly Action _showLibraryView;
    private readonly Action _syncShellChrome;
    private readonly Action _repositionChild;
    private readonly Action _updateZoomUi;
    private readonly Action _updateEditTimelineHeight;
    private readonly Action _syncEditState;
    private readonly Action _syncDisplayFlagsFromConfig;
    private readonly Action _syncTimelineInteractionSettings;
    private readonly Action _applyResponsiveLayout;
    private readonly Func<Task> _refreshLibraryAsync;
    private readonly Action<Task, string> _observe;
    private readonly Action<string> _setLibraryDetailMessage;

    private int _editGeneration;
    private bool _editAwaitingVideo;
    private KeyframeSession? _keyframeSession;

    internal EditSessionController(
        MainViewModel vm,
        EditWorkspace edit,
        TimelineVisualSession visuals,
        PlaybackSourceMachine source,
        MediaTools tools,
        IPlayerController player,
        IVideoOpener opener,
        ShellNavigator nav,
        DispatcherQueue dispatcher,
        TimelineCanvas timeline,
        Border editPanel,
        Grid timelineZoomBar,
        Func<bool> isClosing,
        Func<bool> isTextInputFocused,
        Func<bool> isWaveformEnabled,
        Func<bool> isThumbnailsEnabled,
        Func<MediaInfo?> mediaInfo,
        Action showPlayerSurface,
        Action showLibrarySurface,
        Action showLibraryView,
        Action syncShellChrome,
        Action repositionChild,
        Action updateZoomUi,
        Action updateEditTimelineHeight,
        Action syncEditState,
        Action syncDisplayFlagsFromConfig,
        Action syncTimelineInteractionSettings,
        Action applyResponsiveLayout,
        Func<Task> refreshLibraryAsync,
        Action<Task, string> observe,
        Action<string> setLibraryDetailMessage)
    {
        _vm = vm;
        _edit = edit;
        _visuals = visuals;
        _source = source;
        _tools = tools;
        _player = player;
        _opener = opener;
        _nav = nav;
        _dispatcher = dispatcher;
        _timeline = timeline;
        _editPanel = editPanel;
        _timelineZoomBar = timelineZoomBar;
        _isClosing = isClosing;
        _isTextInputFocused = isTextInputFocused;
        _isWaveformEnabled = isWaveformEnabled;
        _isThumbnailsEnabled = isThumbnailsEnabled;
        _mediaInfo = mediaInfo;
        _showPlayerSurface = showPlayerSurface;
        _showLibrarySurface = showLibrarySurface;
        _showLibraryView = showLibraryView;
        _syncShellChrome = syncShellChrome;
        _repositionChild = repositionChild;
        _updateZoomUi = updateZoomUi;
        _updateEditTimelineHeight = updateEditTimelineHeight;
        _syncEditState = syncEditState;
        _syncDisplayFlagsFromConfig = syncDisplayFlagsFromConfig;
        _syncTimelineInteractionSettings = syncTimelineInteractionSettings;
        _applyResponsiveLayout = applyResponsiveLayout;
        _refreshLibraryAsync = refreshLibraryAsync;
        _observe = observe;
        _setLibraryDetailMessage = setLibraryDetailMessage;
    }

    public bool IsEditAwaitingVideo => _editAwaitingVideo;

    public KeyframeSession? KeyframeSession => _keyframeSession;

    public Task<bool> EnterEditModeAsync()
    {
        if (_isClosing())
            return Task.FromResult(false);
        _nav.RequestEdit();
        _syncDisplayFlagsFromConfig();
        _syncTimelineInteractionSettings();
        _applyResponsiveLayout();
        if (_player.Player is not { IsInitialized: true } || _source.OriginalPath == null || !_vm.HasFile)
        {
            // 无视频也可进入剪辑台：显示空剪辑壳，视频从剪辑台内打开后再启动会话
            _showPlayerSurface();
            _syncShellChrome();
            (_editPanel.Visibility, _timelineZoomBar.Visibility) = (Visibility.Visible, Visibility.Visible);
            _editAwaitingVideo = true;
            _updateEditTimelineHeight();
            _timeline.ResetZoom();
            _updateZoomUi();
            _timeline.ShowKeyframes = true;
            _visuals.End();
            _timeline.WaveformPlaceholder = _isWaveformEnabled() ? "打开视频后生成声波图" : "";
            _repositionChild();
            _vm.EditSourceText = "尚未打开视频 · 点击「打开视频…」或拖入视频";
            (_vm.Keyframes, _vm.KeyframesReady) = (Array.Empty<double>(), false);
            _syncEditState();
            _vm.ReportStatus("已进入剪辑台：请点击「打开视频…」或拖入视频");
            return Task.FromResult(true);
        }
        _editAwaitingVideo = false;
        _showPlayerSurface();
        _syncShellChrome();
        _timeline.ShowKeyframes = true;
        _editGeneration++;
        int gen = _editGeneration;
        (_editPanel.Visibility, _timelineZoomBar.Visibility) = (Visibility.Visible, Visibility.Visible);
        _timeline.ResetZoom();
        _updateZoomUi();
        _vm.EditSourceText = $"{Path.GetFileName(_source.OriginalPath)} · {MediaProbe.BuildSummary(_mediaInfo())}";
        (_vm.KeyframesReady, _vm.Keyframes) = (false, Array.Empty<double>());
        _visuals.End();

        // 关键帧只在进入剪辑台后才开始解析：播放态不解析；退出剪辑即停止
        StopKeyframeSession();
        string path = _source.OriginalPath;
        KeyframeSession? session = null;
        if (_tools.FfprobePath.Length > 0)
        {
            var cfg = AppServices.Settings.Current;
            session = new KeyframeSession(
                _tools.FfprobePath, path, AppServices.Keyframes,
                windowRadiusSeconds: cfg.KeyframeWindowSeconds, threads: cfg.KeyframeThreads);
            _keyframeSession = session;
            session.Changed += list => _dispatcher.TryEnqueue(() => OnEditKeyframesChanged(session, list, gen));
            session.Start();
            session.RequestWindow(_player.Player?.Position ?? 0);
        }
        IReadOnlyList<double> kfs = session?.Snapshot() ?? Array.Empty<double>();
        _vm.Keyframes = kfs;
        _edit.BeginSession(path, _source.Duration, kfs);
        // 会话开始后 _edit.IsEditing 才为 true：此时再刷新一次缩放 UI，滑块与视口条才进入可用态。
        _updateZoomUi();
        _updateEditTimelineHeight();
        if (_source.Fingerprint.Length > 0)
            _visuals.Begin(new TimelineVisualInput(path, _source.Fingerprint, _source.Duration));
        if (session is null)
        {
            // 无 ffprobe：直接进入就绪（空列表），由校验给出提示
            _vm.KeyframesReady = true;
        }
        else if (session.IsComplete)
        {
            // 缓存命中时后台任务可能在快照与完成判定之间结束：完成判定后重新取快照，避免界面拿到空列表
            kfs = session.Snapshot();
            _vm.Keyframes = kfs;
            _vm.KeyframesReady = true;
            _edit.SetKeyframes(kfs, complete: true);
            RefreshKeyframeText();
        }
        RefreshKeyframeText();
        _repositionChild();
        DiagLog.Write(
            $"edit enter: path={path} duration={_source.Duration:0.000} keyframes={kfs.Count} complete={session?.IsComplete} " +
            $"thumbnails={_isThumbnailsEnabled()} waveform={_isWaveformEnabled()}");
        return Task.FromResult(true);
    }

    private void OnEditKeyframesChanged(KeyframeSession session, IReadOnlyList<double> list, int gen)
    {
        if (_isClosing() || gen != _editGeneration || !_edit.IsEditing || !ReferenceEquals(_keyframeSession, session))
            return;
        _vm.Keyframes = list;
        bool complete = session.IsComplete, wasReady = _vm.KeyframesReady;
        _vm.KeyframesReady = complete;
        _edit.SetKeyframes(list, complete);
        if (complete && !wasReady)
            DiagLog.Write($"edit keyframes complete: count={list.Count}; path={session.FilePath}");
        RefreshKeyframeText();
    }

    private void StopKeyframeSession()
    {
        _keyframeSession?.Dispose();
        _keyframeSession = null;
    }

    public void RefreshKeyframeText()
    {
        if (!_edit.IsEditing)
            return;
        var kfs = _vm.Keyframes;
        string kfPart = !_vm.KeyframesReady ? $"关键帧 {kfs.Count} 个，补齐中…"
            : kfs.Count > 0 ? $"关键帧 {kfs.Count} 个（{kfs[0]:0.000}s … {kfs[^1]:0.000}s）· 时长 {_source.Duration:0.000}s"
            : "未获取到关键帧列表（检查 ffprobe），无法校验裁剪点";
        var visual = _visuals.Snapshot;
        string thumbPart = visual.StripPhase switch
        {
            TimelineVisualStripPhase.Disabled => " · 缩略图已关闭",
            TimelineVisualStripPhase.Ready => $" · 缩略图条 {ThumbnailService.StripFrames} 帧",
            TimelineVisualStripPhase.Failed => " · 缩略图条生成失败",
            TimelineVisualStripPhase.Loading when visual.StripFramesReady > 0 => $" · 缩略图条 {visual.StripFramesReady}/{ThumbnailService.StripFrames} 帧…",
            _ => " · 缩略图条加载中…",
        };
        string wavePart = visual.WavePhase switch
        {
            TimelineVisualWavePhase.Disabled => " · 声波图已关闭",
            TimelineVisualWavePhase.Failed => " · 声波图生成失败",
            TimelineVisualWavePhase.Ready => " · 声波图已生成",
            TimelineVisualWavePhase.NoAudio => " · 无音频",
            _ => " · 声波图加载中…",
        };
        _vm.EditKeyframeText = kfPart + thumbPart + wavePart;
    }

    /// <summary>退出剪辑台按钮/Esc：清理剪辑会话并回到进入前的来源页（媒体库或播放页）。</summary>
    public void ExitEditMode()
    {
        if (!_edit.IsEditing && !_editAwaitingVideo)
            return;
        bool wasEditPage = _nav.Page == ShellPage.Edit;
        TeardownEditSession();
        if (!wasEditPage)
        {
            _repositionChild();
            return;
        }
        _nav.ExitEdit();
        if (_nav.Page == ShellPage.Player)
        {
            _showPlayerSurface();
            _repositionChild();
        }
        else
        {
            _player.PauseForPlayerHidden();
            _showLibrarySurface();
            _observe(_refreshLibraryAsync(), "library refresh");
        }
        _syncShellChrome();
    }

    /// <summary>只清理剪辑会话与剪辑台控件（不改变页面、不导航）；供导航、换文件与打开播放页前调用。</summary>
    public void TeardownEditSession()
    {
        if (!_edit.IsEditing && !_editAwaitingVideo)
            return;
        _editAwaitingVideo = false;
        _timeline.ShowKeyframes = false;
        if (_edit.IsEditing)
        {
            StopKeyframeSession();
            _vm.KeyframesReady = false;
            _visuals.End();
            _editGeneration++;
            _edit.EndSession();
        }
        else
            _visuals.End();
        (_editPanel.Visibility, _timelineZoomBar.Visibility, _timeline.Height) = (Visibility.Collapsed, Visibility.Collapsed, 40);
        _timeline.ResetZoom();
        _updateZoomUi();
        _repositionChild();
    }

    public async Task OpenEntryInEditorAsync(LibraryEntry entry)
    {
        if (!entry.IsOnline && !File.Exists(entry.FilePath))
        {
            _setLibraryDetailMessage("原片处于丢失状态，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        if (_edit.IsEditing || _editAwaitingVideo)
            TeardownEditSession();
        _nav.OpenEntryInEdit();
        _showPlayerSurface();
        _syncShellChrome();
        if (!await _player.EnsureReadyAsync())
        {
            _vm.ReportStatus("播放器尚未就绪，无法进入剪辑台");
            _nav.GoLibrary();
            _showLibraryView();
            return;
        }
        await _opener.OpenFileAsync(entry.FilePath);
        bool loaded = await WaitUntilAsync(
            () => _vm.HasFile && _player.Player is not null && PathEquals(_player.Player!.CurrentPath, Path.GetFullPath(entry.FilePath)), 15000, 30);
        if (!loaded)
        {
            _vm.ReportStatus("打开原片超时，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        _ = await EnterEditModeAsync();
    }

    public void SetStartForSelectedSegment()
    {
        if (_vm.IsExporting)
            return;
        _edit.SetStartForSelectedSegment();
    }

    public void StartNewSegmentFromPlayhead()
    {
        if (_vm.IsExporting)
            return;
        _edit.StartNewSegmentFromPlayhead();
    }

    public void SetEndFromPlayhead()
    {
        if (_vm.IsExporting)
            return;
        _edit.SetEndFromPlayhead();
    }

    public void RemoveSelectedSegment()
    {
        if (_vm.IsExporting)
            return;
        _edit.RemoveSelectedSegment();
    }

    public void SplitAtPlayhead()
    {
        if (_vm.IsExporting)
            return;
        _edit.SplitAtPlayhead();
    }

    public void Undo()
    {
        if (_isTextInputFocused() || !_edit.IsEditing || _vm.IsExporting)
            return;
        _edit.Undo();
    }

    public void Redo()
    {
        if (_isTextInputFocused() || !_edit.IsEditing || _vm.IsExporting)
            return;
        _edit.Redo();
    }

    public void ClearSelection() => _edit.ClearSelection();

    public void SortSegmentsByStartTime()
    {
        if (!_vm.IsExporting && _vm.IsEditing)
            _edit.SortSegmentsByStartTime();
    }

    public void SelectAndRemoveSegment(ClipSegment? segment)
    {
        if (_vm.IsExporting)
            return;
        if (segment is not null)
        {
            _edit.SelectSegment(segment);
            _edit.RemoveSelectedSegment();
        }
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition())
                    return true;
            }
            catch
            {
                /* 忽略瞬时异常 */
            }
            await Task.Delay(pollMs);
        }
        try
        {
            return condition();
        }
        catch
        {
            return false;
        }
    }
}
