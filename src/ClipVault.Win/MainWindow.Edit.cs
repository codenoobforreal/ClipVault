using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win;

/// <summary>
/// M4 剪辑台视图：面板 / 时间轴缩略图条 / 片段叠加显示与事件转发；
/// 裁剪点约束、片段规划与导出编排在 EditWorkspace / EditPlan。
/// </summary>
public sealed partial class MainWindow
{
    private readonly EditWorkspace _edit;
    private CancellationTokenSource? _thumbCts;
    private int _editGeneration;
    private bool _syncingEdit;
    private bool _thumbReady;

    /// <summary>最近一次剪辑导出结果。</summary>
    public MergeResult? LastMergeResult => _edit.LastMergeResult;

    /// <summary>释放窗口持有的可释放资源（缩略图取消源）；窗口关闭与显式释放共用，幂等。</summary>
    public void Dispose()
    {
        var cts = _thumbCts;
        _thumbCts = null;
        if (cts is null)
        {
            return;
        }
        try
        {
            cts.Cancel();
        }
        catch
        {
            // 已取消或已释放
        }
        // CTS 由 LoadThumbnailStripAsync 的 finally 释放；此处只发取消，避免工作线程仍在使用 Token 时被提前 Dispose
        GC.SuppressFinalize(this);
    }

    /// <summary>当前是否处于剪辑台。</summary>
    public bool IsEditing => _edit.IsEditing;

    // ---------------------------------------------------------------- 进入 / 退出剪辑台

    private void ToggleEditMode()
    {
        if (_edit.IsEditing)
        {
            ExitEditMode();
        }
        else
        {
            Observe(EnterEditModeAsync(), "enter edit");
        }
    }

    private void OnCtrlE()
    {
        if (IsTextInputFocused())
        {
            return;
        }
        if (PlayerRoot.Visibility == Visibility.Visible)
        {
            ToggleEditMode();
        }
    }

    private void OnCtrlShiftE()
    {
        if (PlayerRoot.Visibility == Visibility.Visible && _vm.IsEditing && _vm.KeyframesReady && !_vm.IsExporting)
        {
            Observe(_edit.ExportWithPickerAsync(), "export");
        }
    }

    private static bool PathEquals(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void OnEditExitClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ExitEditMode();
    }

    private void OnEditSetStartClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.SetCutStartFromPlayhead();
    }

    private void OnEditSetEndClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.SetCutEndFromPlayhead();
    }

    private void OnEditAddSegmentClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.AddSegmentFromFields();
    }

    private void OnEditRemoveSegmentClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.RemoveSelectedSegment();
    }

    private void OnEditClearSegmentsClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.ClearSegments();
    }

    private void OnEditExportClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Observe(_edit.ExportWithPickerAsync(), "export");
    }

    private void OnEditCancelExportClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.CancelExport();
    }

    private void OnEditSystemPlayerClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        OpenCurrentInSystemPlayer();
    }

    /// <summary>进入剪辑台（当前已加载原片）：显示面板、启动关键帧渐进解析（仅剪辑台内运行）并加载缩略图条。</summary>
    public Task<bool> EnterEditModeAsync()
    {
        if (_closing)
        {
            return Task.FromResult(false);
        }
        if (_player is not { IsInitialized: true } || _source.OriginalPath == null || !_vm.HasFile)
        {
            _vm.ReportStatus("请先打开视频再进入剪辑台");
            return Task.FromResult(false);
        }
        ShowPlayerView();
        _editGeneration++;
        int gen = _editGeneration;
        EditPanel.Visibility = Visibility.Visible;
        Timeline.Height = 68;
        _vm.EditSourceText = $"{Path.GetFileName(_source.OriginalPath)} · {MediaProbe.BuildSummary(_mediaInfo)}";
        _vm.KeyframesReady = false;
        _vm.Keyframes = Array.Empty<double>();
        _thumbReady = false;

        // 关键帧只在进入剪辑台后才开始解析：播放态不解析；退出剪辑即停止
        StopKeyframeSession();
        string path = _source.OriginalPath;
        KeyframeSession? session = null;
        if (_tools.FfprobePath.Length > 0)
        {
            var cfg = AppServices.Config;
            session = new KeyframeSession(
                _tools.FfprobePath,
                path,
                AppServices.Keyframes,
                windowRadiusSeconds: cfg.KeyframeWindowSeconds,
                threads: cfg.KeyframeThreads);
            _keyframeSession = session;
            session.Changed += list => _dispatcher.TryEnqueue(() => OnEditKeyframesChanged(session, list, gen));
            session.Start();
            session.RequestWindow(_player?.Position ?? 0);
        }
        IReadOnlyList<double> kfs = session?.Snapshot() ?? Array.Empty<double>();
        _vm.Keyframes = kfs;
        _edit.BeginSession(path, _source.Duration, kfs);
        if (session is null)
        {
            // 无 ffprobe：直接进入就绪（空列表），由校验给出提示
            _vm.KeyframesReady = true;
        }
        else if (session.IsComplete)
        {
            _vm.KeyframesReady = true;
            _edit.SetKeyframes(kfs);
        }
        UpdateEditKeyframeText();

        Observe(LoadThumbnailStripAsync(), "thumbnail strip");
        RepositionChild();
        DiagLog.Write($"edit enter: path={path} duration={_source.Duration:0.000} keyframes={kfs.Count} complete={session?.IsComplete}");
        return Task.FromResult(true);
    }

    /// <summary>后台关键帧补齐/窗口探测的增量结果（已切回 UI 线程）：刷新列表、规划与按钮可用态。</summary>
    private void OnEditKeyframesChanged(KeyframeSession session, IReadOnlyList<double> list, int gen)
    {
        if (_closing || gen != _editGeneration || !_edit.IsEditing || !ReferenceEquals(_keyframeSession, session))
        {
            return;
        }
        _vm.Keyframes = list;
        _edit.SetKeyframes(list);
        bool complete = session.IsComplete;
        if (complete && !_vm.KeyframesReady)
        {
            DiagLog.Write($"edit keyframes complete: count={list.Count}; path={session.FilePath}");
        }
        _vm.KeyframesReady = complete;
        UpdateEditKeyframeText();
    }

    /// <summary>停止并释放当前关键帧会话（取消后台扫描与窗口探针）；退出剪辑、换片、关闭窗口时调用。</summary>
    private void StopKeyframeSession()
    {
        _keyframeSession?.Dispose();
        _keyframeSession = null;
    }

    /// <summary>刷新剪辑台关键帧状态文案：补齐中 / 全量摘要 / 未获取 + 缩略图条状态。</summary>
    private void UpdateEditKeyframeText()
    {
        if (!_edit.IsEditing)
        {
            return;
        }
        var kfs = _vm.Keyframes;
        string kfPart;
        if (!_vm.KeyframesReady)
        {
            kfPart = $"关键帧 {kfs.Count} 个，补齐中…";
        }
        else if (kfs.Count > 0)
        {
            kfPart = $"关键帧 {kfs.Count} 个（{kfs[0]:0.000}s … {kfs[^1]:0.000}s）· 时长 {_source.Duration:0.000}s";
        }
        else
        {
            kfPart = "未获取到关键帧列表（检查 ffprobe），无法校验裁剪点";
        }
        string thumbPart = _thumbReady
            ? $" · 缩略图条 {ThumbnailService.StripFrames} 帧"
            : " · 缩略图条加载中…";
        _vm.EditKeyframeText = kfPart + thumbPart;
    }

    /// <summary>退出剪辑台：停止关键帧解析并取消导出 / 缩略图任务，隐藏面板并恢复普通播放时间轴。</summary>
    public void ExitEditMode()
    {
        if (!_edit.IsEditing)
        {
            return;
        }
        StopKeyframeSession();
        _vm.KeyframesReady = false;
        _thumbReady = false;
        try
        {
            _thumbCts?.Cancel();
        }
        catch
        {
            // 已取消或已释放
        }
        _thumbCts = null;
        _editGeneration++;
        _edit.EndSession();
        EditPanel.Visibility = Visibility.Collapsed;
        Timeline.Height = 40;
        Timeline.ClearStrip();
        RepositionChild();
    }

    /// <summary>从媒体库条目进入剪辑台：切到播放器视图、打开原片并进入剪辑模式。</summary>
    private async Task OpenEntryInEditorAsync(LibraryEntry entry)
    {
        if (!entry.IsOnline && !File.Exists(entry.FilePath))
        {
            LibraryView.Workspace.SetDetailMessage("原片处于丢失状态，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        ShowPlayerView();
        if (!await EnsureMpvAsync())
        {
            _vm.ReportStatus("播放器尚未就绪，无法进入剪辑台");
            return;
        }
        await OpenFileAsync(entry.FilePath);
        bool loaded = await WaitUntilAsync(
            () => _vm.HasFile && _player is not null && PathEquals(_player.CurrentPath, Path.GetFullPath(entry.FilePath)),
            15000, 30);
        if (!loaded)
        {
            _vm.ReportStatus("打开原片超时，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        _ = await EnterEditModeAsync();
    }

    // ---------------------------------------------------------------- 缩略图条（Win2D 位图）

    private async Task LoadThumbnailStripAsync()
    {
        if (_source.OriginalPath == null || _source.Fingerprint.Length == 0)
        {
            return;
        }
        string originalPath = _source.OriginalPath;
        string fp = _source.Fingerprint;
        double dur = _source.Duration;
        int gen = _editGeneration;
        try
        {
            _thumbCts?.Cancel();
        }
        catch
        {
            // 已取消或已释放
        }
        var cts = new CancellationTokenSource();
        _thumbCts = cts;
        var ct = cts.Token;
        try
        {
            string stripPath = await Task.Run(
                () => ThumbnailService.EnsureStripAsync(_tools.FfmpegPath, originalPath, fp, dur, ct: ct), ct);
            if (ct.IsCancellationRequested || !_edit.IsEditing || gen != _editGeneration)
            {
                return;
            }
            bool loaded = await Timeline.LoadStripAsync(stripPath);
            if (!loaded || ct.IsCancellationRequested || !_edit.IsEditing || gen != _editGeneration)
            {
                return;
            }
            _thumbReady = true;
            UpdateEditKeyframeText();
            DiagLog.Write($"edit thumbnails ready: {stripPath} ({new FileInfo(stripPath).Length} bytes)");
        }
        catch (OperationCanceledException)
        {
            // 退出或换片取消
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit thumbnail strip failed: " + ex.Message);
            if (_edit.IsEditing && gen == _editGeneration)
            {
                _vm.ReportEditFeedback("缩略图条生成失败：" + ex.Message);
            }
        }
        finally
        {
            // 工作线程仍持有 Token 时不得提前 Dispose；由本方法在任务结束后统一释放
            if (ReferenceEquals(_thumbCts, cts))
            {
                _thumbCts = null;
            }
            cts.Dispose();
        }
    }

    // ---------------------------------------------------------------- 系统播放器打开原片

    public bool OpenCurrentInSystemPlayer()
    {
        var path = _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.ReportEditFeedback("原片不存在，无法用系统播放器打开");
            return false;
        }
        if (!IsVideoPath(path))
        {
            _vm.ReportEditFeedback("仅支持用系统播放器打开视频文件：" + Path.GetFileName(path));
            return false;
        }
        LastSystemPlayerProcess = null;
        var err = SystemPlayer.Open(path, null, p => LastSystemPlayerProcess = p);
        if (err != null)
        {
            _vm.ReportEditFeedback("系统播放器打开失败：" + err);
            _vm.ReportStatus("系统播放器打开失败：" + err);
            return false;
        }
        string msg = $"已用系统默认播放器打开原片：{Path.GetFileName(path)}";
        _vm.ReportEditFeedback(msg);
        _vm.ReportStatus(msg);
        DiagLog.Write("edit open system player: " + path);
        return true;
    }

    // ---------------------------------------------------------------- 视图模型 → 剪辑台控件

    private void OnEditTextBoxChanged(object sender, TextChangedEventArgs e)
    {
        _ = e;
        if (_syncingEdit)
        {
            return;
        }
        var box = (TextBox)sender;
        if (ReferenceEquals(box, EditStartBox))
        {
            _vm.EditStartText = box.Text;
        }
        else if (ReferenceEquals(box, EditEndBox))
        {
            _vm.EditEndText = box.Text;
        }
    }

    private void OnSegmentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_syncingEdit)
        {
            return;
        }
        _vm.SelectedSegment = SegmentList.SelectedItem as ClipSegment;
    }

    private void SyncEditState()
    {
        if (EditPanel is null)
        {
            return;
        }
        EditSourceTextBlock.Text = _vm.EditSourceText;
        EditKeyframeTextBlock.Text = _vm.EditKeyframeText;
        PushEditText(EditStartBox, _vm.EditStartText);
        PushEditText(EditEndBox, _vm.EditEndText);
        EditMessageTextBlock.Text = _vm.EditMessage;
        EditMessageTextBlock.Visibility = Vis(_vm.HasEditMessage);
        SegmentCountTextBlock.Text = _vm.SegmentCountText;
        if (!ReferenceEquals(SegmentList.SelectedItem, _vm.SelectedSegment))
        {
            _syncingEdit = true;
            try
            {
                SegmentList.SelectedItem = _vm.SelectedSegment;
            }
            finally
            {
                _syncingEdit = false;
            }
        }
        bool hasSegments = _vm.HasSegments;
        bool kfReady = _vm.KeyframesReady;
        SetStartButton.IsEnabled = kfReady;
        SetEndButton.IsEnabled = kfReady;
        AddSegmentButton.IsEnabled = kfReady;
        RemoveSegmentButton.IsEnabled = hasSegments;
        ClearSegmentsButton.IsEnabled = hasSegments;
        bool exporting = _vm.IsExporting;
        ExportButton.IsEnabled = !exporting && kfReady;
        CancelExportButton.IsEnabled = exporting;
        ExportProgressBar.Value = _vm.ExportProgress;
        ExportProgressBar.Visibility = Vis(exporting);
        ExportProgressTextBlock.Text = _vm.ExportProgressText;
        ExportProgressTextBlock.Visibility = Vis(exporting);
        ExportStatusTextBlock.Text = _vm.ExportStatusText;
        ExportStatusTextBlock.Visibility = Vis(!string.IsNullOrEmpty(_vm.ExportStatusText));
    }

    private void PushEditText(TextBox box, string value)
    {
        if (box.Text == value)
        {
            return;
        }
        _syncingEdit = true;
        try
        {
            box.Text = value;
        }
        finally
        {
            _syncingEdit = false;
        }
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------- 剪辑工作台界面适配器

    /// <summary>剪辑工作台界面适配器：把导出路径选择与时间轴片段区间更新接到窗口控件。</summary>
    private sealed class EditWorkspaceUi : IEditWorkspaceUi
    {
        private readonly MainWindow _w;
        public EditWorkspaceUi(MainWindow window) => _w = window;

        public double? PlayheadSeconds => _w._player?.Position;

        public async Task<string?> PickExportPathAsync(string suggestedFileName)
        {
            if (_w.EditExportPathOverride is not null)
            {
                return await _w.EditExportPathOverride();
            }
            if (_w._mainHwnd == IntPtr.Zero)
            {
                return null;
            }
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _w._mainHwnd);
            picker.SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName);
            picker.DefaultFileExtension = ".mp4";
            picker.FileTypeChoices.Add("MP4 视频", new List<string> { ".mp4" });
            var file = await picker.PickSaveFileAsync();
            string path = file?.Path ?? "";
            return path.Length > 0 ? path : null;
        }

        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments)
            => _w.Timeline.Segments = segments;
    }
}
