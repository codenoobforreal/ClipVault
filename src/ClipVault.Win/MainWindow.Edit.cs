using ClipVault.Config;
using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using ClipVault.Win.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ClipVault.Win;

public sealed partial class MainWindow
{
    private const double SegmentDragAutoScrollEdge = 16, SegmentDragAutoScrollStep = 16;

    private readonly EditWorkspace _edit;
    private readonly TimelineVisualSession _visuals;
    private int _editGeneration;
    private bool _editAwaitingVideo, _syncingEdit, _suppressZoomUi;
    private bool _showThumbnails = true, _showWaveform = true;
    private string _reportedStripError = "", _reportedWaveError = "";

    // 片段卡片拖拽排序（自绘插入指示线，手柄独占拖动避免误拖）
    private bool _draggingSegment;
    private ClipSegment? _dragSegment;
    private int _dragFromIndex, _dragSlot;
    private uint _dragPointerId;
    private FrameworkElement? _dragHandle;
    private Point _dragLastPoint;
    private DispatcherTimer? _segmentDragTimer;
    private ScrollViewer? _segmentScrollViewer;

    public MergeResult? LastMergeResult => _edit.LastMergeResult;

    public void Dispose()
    {
        _visuals.End();
        GC.SuppressFinalize(this);
    }

    public bool IsEditing => _edit.IsEditing;

    private void OnCtrlE()
    {
        if (IsTextInputFocused())
            return;
        if (_nav.Page == ShellPage.Player)
        {
            Observe(EnterEditModeAsync(), "enter edit");
            return;
        }
        if (_nav.Page == ShellPage.Library && LibraryView.Workspace.ViewModel.SelectedEntry is { } entry)
            Observe(OpenEntryInEditorAsync(entry), "edit selected");
    }

    private void OnCtrlShiftE()
    {
        if (PlayerRoot.Visibility == Visibility.Visible && _vm.IsEditing && _vm.KeyframesReady && !_vm.IsExporting)
            Observe(RunExportInteractiveAsync(), "export");
    }

    private void OnCtrlZ() => RunEditShortcut(() => _edit.Undo());
    private void OnCtrlY() => RunEditShortcut(() => _edit.Redo());

    private void RunEditShortcut(Action action)
    {
        if (IsTextInputFocused() || !_edit.IsEditing || _vm.IsExporting)
            return;
        action();
    }

    private void RunIfIdle(Action action)
    {
        if (!_vm.IsExporting)
            action();
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void OnEditExitClick(object sender, RoutedEventArgs e) => ExitEditMode();
    private void OnEditSetStartClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.SetStartForSelectedSegment());
    private void OnEditNewSegmentClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.StartNewSegmentFromPlayhead());
    private void OnEditOpenVideoClick(object sender, RoutedEventArgs e) => _ = _videoOpener.PickAndOpenAsync();
    private void OnEditSetEndClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.SetEndFromPlayhead());
    private void OnEditClearSelectionClick(object sender, RoutedEventArgs e) => _edit.ClearSelection();
    private void OnEditRemoveSegmentClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.RemoveSelectedSegment());

    private void OnSegmentDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsExporting)
            return;
        if (sender is FrameworkElement { Tag: ClipSegment seg })
        {
            _edit.SelectSegment(seg);
            _edit.RemoveSelectedSegment();
        }
    }

    private void OnEditSplitClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.SplitAtPlayhead());
    private void OnEditSortByStartClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsExporting && _vm.IsEditing)
            _edit.SortSegmentsByStartTime();
    }

    private void OnSegmentDragHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_edit.IsEditing || _vm.IsExporting || sender is not FrameworkElement { Tag: ClipSegment seg } handle)
            return;
        if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
            return;
        int from = _vm.Segments.IndexOf(seg);
        if (from < 0)
            return;
        (_dragSegment, _dragFromIndex, _dragSlot, _dragPointerId, _dragHandle, _draggingSegment) =
            (seg, from, from, e.Pointer.PointerId, handle, true);
        if (!handle.CapturePointer(e.Pointer))
        {
            EndSegmentDrag();
            return;
        }
        _dragLastPoint = e.GetCurrentPoint(SegmentListHost).Position;
        UpdateSegmentDropIndicator(_dragLastPoint);
        EnsureSegmentDragTimer();
        e.Handled = true;
    }

    private void OnSegmentDragHandleMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSegment || e.Pointer.PointerId != _dragPointerId)
            return;
        _dragLastPoint = e.GetCurrentPoint(SegmentListHost).Position;
        UpdateSegmentDropIndicator(_dragLastPoint);
        e.Handled = true;
    }

    private void OnSegmentDragHandleReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSegment || e.Pointer.PointerId != _dragPointerId)
            return;
        _dragLastPoint = e.GetCurrentPoint(SegmentListHost).Position;
        UpdateSegmentDropIndicator(_dragLastPoint);
        int from = _dragFromIndex, slot = _dragSlot;
        var handle = _dragHandle;
        try
        {
            handle?.ReleasePointerCapture(e.Pointer);
        }
        catch
        {
            /* 指针已释放时忽略 */
        }
        EndSegmentDrag();
        int to = slot > from ? slot - 1 : slot;
        if (to != from && to >= 0 && to < _vm.Segments.Count)
            _edit.MoveSegmentAt(from, to);
        e.Handled = true;
    }

    private void OnSegmentDragHandleCanceled(object sender, PointerRoutedEventArgs e) => CancelSegmentDragIfCurrent(e);
    private void OnSegmentDragHandleCaptureLost(object sender, PointerRoutedEventArgs e) => CancelSegmentDragIfCurrent(e);

    private void CancelSegmentDragIfCurrent(PointerRoutedEventArgs e)
    {
        if (_draggingSegment && e.Pointer.PointerId == _dragPointerId)
            EndSegmentDrag();
    }

    private void UpdateSegmentDropIndicator(Point pointInHost)
    {
        int count = _vm.Segments.Count;
        if (count == 0 || SegmentDropIndicator is null || SegmentListHost is null)
            return;
        var tops = new double[count];
        var bottoms = new double[count];
        var hasBox = new bool[count];
        for (int i = 0; i < count; i++)
        {
            if (SegmentList.ContainerFromIndex(i) is not FrameworkElement container || container.ActualHeight <= 0)
                continue;
            double boxTop = container.TransformToVisual(SegmentListHost).TransformPoint(new Point(0, 0)).Y;
            (tops[i], bottoms[i], hasBox[i]) = (boxTop, boxTop + container.ActualHeight, true);
        }
        int slot = -1;
        for (int i = 0; i < count && slot < 0; i++)
        {
            if (hasBox[i] && pointInHost.Y < (tops[i] + bottoms[i]) * 0.5)
                slot = i;
        }
        for (int i = count - 1; i >= 0 && slot < 0; i--)
        {
            if (hasBox[i])
                slot = pointInHost.Y >= tops[i] ? i + 1 : i;
        }
        if (slot < 0)
            slot = _dragFromIndex;
        _dragSlot = slot;
        double y;
        if (slot < count && hasBox[slot])
            y = tops[slot];
        else
        {
            int last = count - 1;
            while (last >= 0 && !hasBox[last])
                last--;
            y = last >= 0 ? bottoms[last] : 0;
        }
        y = Math.Clamp(y - 1, 0, Math.Max(0, SegmentListHost.ActualHeight - 2));
        SegmentDropIndicator.Visibility = Visibility.Visible;
        if (SegmentDropIndicator.RenderTransform is TranslateTransform transform)
            transform.Y = y;
        // 放回原位或原位后一格不改变顺序：指示线淡显
        SegmentDropIndicator.Opacity = slot == _dragFromIndex || slot == _dragFromIndex + 1 ? 0.45 : 1.0;
    }

    private void EnsureSegmentDragTimer()
    {
        if (_segmentDragTimer is null)
        {
            _segmentDragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _segmentDragTimer.Tick += OnSegmentDragAutoScrollTick;
        }
        _segmentDragTimer.Start();
    }

    private void OnSegmentDragAutoScrollTick(object? sender, object e)
    {
        if (!_draggingSegment)
            return;
        _segmentScrollViewer ??= FindVisualChild<ScrollViewer>(SegmentList);
        var scroll = _segmentScrollViewer;
        if (scroll is null || scroll.ScrollableHeight <= 0)
            return;
        Point listTop = SegmentList.TransformToVisual(SegmentListHost).TransformPoint(new Point(0, 0));
        double top = listTop.Y, bottom = listTop.Y + SegmentList.ActualHeight, offset = scroll.VerticalOffset, target = offset;
        if (_dragLastPoint.Y < top + SegmentDragAutoScrollEdge && offset > 0)
            target = Math.Max(0, offset - SegmentDragAutoScrollStep);
        else if (_dragLastPoint.Y > bottom - SegmentDragAutoScrollEdge && offset < scroll.ScrollableHeight)
            target = Math.Min(scroll.ScrollableHeight, offset + SegmentDragAutoScrollStep);
        if (Math.Abs(target - offset) > 0.01)
        {
            scroll.ChangeView(null, target, null, disableAnimation: true);
            UpdateSegmentDropIndicator(_dragLastPoint);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;
            if (FindVisualChild<T>(child) is { } nested)
                return nested;
        }
        return null;
    }

    private void EndSegmentDrag()
    {
        (_draggingSegment, _dragSegment, _dragHandle, _dragPointerId) = (false, null, null, 0);
        _segmentDragTimer?.Stop();
        if (SegmentDropIndicator is not null)
            (SegmentDropIndicator.Visibility, SegmentDropIndicator.Opacity) = (Visibility.Collapsed, 1.0);
    }

    private void OnEditUndoClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.Undo());
    private void OnEditRedoClick(object sender, RoutedEventArgs e) => RunIfIdle(() => _edit.Redo());
    private void OnThumbnailToggleClick(object sender, RoutedEventArgs e)
        => SetEditDisplayFlags(ThumbToggle.IsChecked == true, _showWaveform, persist: true);
    private void OnWaveformToggleClick(object sender, RoutedEventArgs e)
        => SetEditDisplayFlags(_showThumbnails, WaveToggle.IsChecked == true, persist: true);

    private void ApplyEditDisplayFromConfig()
        => SetEditDisplayFlags(AppServices.Settings.Current.ShowThumbnails, AppServices.Settings.Current.ShowWaveform, persist: false);

    private void SyncDisplayFlagsFromConfig()
    {
        var cfg = AppServices.Settings.Current;
        (_showThumbnails, _showWaveform) = (cfg.ShowThumbnails, cfg.ShowWaveform);
        ApplyDisplayFlagsToUi();
        _visuals.SetEnabled(_showThumbnails, _showWaveform);
    }

    private void ApplyDisplayFlagsToUi()
    {
        (Timeline.ShowThumbnails, Timeline.ShowWaveform) = (_showThumbnails, _showWaveform);
        if (ThumbToggle is not null)
            ThumbToggle.IsChecked = _showThumbnails;
        if (WaveToggle is not null)
            WaveToggle.IsChecked = _showWaveform;
    }

    private void SetEditDisplayFlags(bool showThumbnails, bool showWaveform, bool persist)
    {
        (_showThumbnails, _showWaveform) = (showThumbnails, showWaveform);
        if (Timeline is not null)
        {
            ApplyDisplayFlagsToUi();
            UpdateEditTimelineHeight();
        }
        _visuals.SetEnabled(showThumbnails, showWaveform);
        if (Timeline is not null)
        {
            if (_edit.IsEditing)
                UpdateEditKeyframeText();
            else if (_editAwaitingVideo)
                Timeline.WaveformPlaceholder = showWaveform ? "打开视频后生成声波图" : "";
        }
        if (persist)
            AppServices.Settings.SaveEditDisplayFlags(showThumbnails, showWaveform);
    }

    private void UpdateEditTimelineHeight()
    {
        if (Timeline is null || (!_edit.IsEditing && !_editAwaitingVideo))
            return;
        Timeline.Height = TimelineLayout.ComputeHeight(
            _showThumbnails, _showWaveform, AppServices.Settings.Current.WaveformHeight);
    }

    internal void ApplyVisualState(TimelineVisualSnapshot state)
    {
        if (Timeline is null) return;
        Timeline.WaveformPlaceholder = state.WavePhase switch
        {
            TimelineVisualWavePhase.Loading => "声波图加载中…",
            TimelineVisualWavePhase.NoAudio => "无音频",
            TimelineVisualWavePhase.Failed => "声波图生成失败",
            _ => "",
        };
        if (state.StripError.Length == 0)
            _reportedStripError = "";
        else if (state.StripError != _reportedStripError)
        {
            _reportedStripError = state.StripError;
            if (_edit.IsEditing)
                _vm.ReportEditFeedback("缩略图条生成失败：" + state.StripError, severity: EditFeedbackSeverity.Warning);
        }
        if (state.WaveError.Length == 0)
            _reportedWaveError = "";
        else if (state.WaveError != _reportedWaveError)
        {
            _reportedWaveError = state.WaveError;
            if (_edit.IsEditing)
                _vm.ReportEditFeedback("声波图生成失败：" + state.WaveError, severity: EditFeedbackSeverity.Warning);
        }
        if (_edit.IsEditing)
            UpdateEditKeyframeText();
    }

    private void OnEditClearSegmentsClick(object sender, RoutedEventArgs e)
    {
        if (!_vm.IsExporting && _vm.IsEditing)
            Observe(ConfirmClearSegmentsAsync(), "clear segments");
    }

    private async Task ConfirmClearSegmentsAsync()
    {
        if (!_edit.IsEditing || !_vm.HasSegments)
            return;
        if (_vm.Segments.Count <= 1 || Root.XamlRoot is null)
        {
            _edit.ClearSegments();
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "清空全部片段？",
            Content = $"将删除全部 {_vm.Segments.Count} 个片段（可撤销，Ctrl+Z 可恢复）。",
            PrimaryButtonText = "清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && _edit.IsEditing)
            _edit.ClearSegments();
    }

    private void OnEditExportClick(object sender, RoutedEventArgs e) => Observe(RunExportInteractiveAsync(), "export");

    /// <summary>交互式导出：按设置决定是否先弹无损导出选项对话框；文件夹模式直达输出目录并按覆盖策略处理。</summary>
    private async Task RunExportInteractiveAsync()
    {
        if (_mainHwnd == IntPtr.Zero)
            return;
        var settings = AppServices.Settings;
        var options = settings.CurrentExportOptions;
        if (!_vm.HasSegments)
        {
            await _edit.ExportWithPickerAsync(options);
            return;
        }
        if (settings.Current.ShowExportDialog)
        {
            var result = await Views.ExportOptionsDialog.ShowAsync(_mainHwnd, options);
            if (result is null)
                return;
            options = result.Options.Clone().Normalize();
            AppServices.Settings.SaveExportDefaults(options, result.SkipDialogFuture);
        }
        string? outputPath = await ResolveExportOutputPathAsync(options);
        if (string.IsNullOrEmpty(outputPath))
            return;
        var exported = await _edit.ExportToPathAsync(outputPath, options: options);
        if (exported != null)
        {
            await HandleExportCompletedAsync(exported, options);
            if (options.RevealAfter)
                await RevealExportAsync(exported.OutputPath);
        }
    }

    /// <summary>导出完成后记录剪辑活动；合并结果且开启自动入库时入库并继承来源元数据。</summary>
    private async Task HandleExportCompletedAsync(MergeResult exported, ExportOptions options)
    {
        string sourcePath = _source.OriginalPath ?? _edit.Plan.OriginalPath ?? "";
        long? sourceEntryId = _currentEntryId ?? AppServices.Library.FindEntryIdByPath(sourcePath);
        string modeLabel = exported.Mode == "single-cut" ? "无损裁剪" : "无损合并";
        try
        {
            AppServices.Library.RecordActivity(
                LibraryStore.ActivityExport,
                sourceEntryId,
                $"导出{modeLabel}：{Path.GetFileName(exported.OutputPath)}（{exported.SegmentCount} 段）");
            if (sourceEntryId is long editedId)
                AppServices.Library.TouchLastEdited(editedId);
        }
        catch (Exception ex)
        {
            DiagLog.Write("record export activity failed: " + ex.Message);
        }
        if (!options.ShouldAutoIngest(exported))
            return;
        var service = new ExportIngestService(AppServices.Library, _intake);
        var outcome = await service.IngestMergedOutputAsync(exported.OutputPath, sourceEntryId, sourcePath);
        if (!outcome.AutoIngested)
        {
            _vm.ReportStatus($"导出完成；自动入库失败：{outcome.Message}");
            return;
        }
        try
        {
            await LibraryView.Workspace.RefreshFromStoreAsync();
        }
        catch (Exception ex)
        {
            DiagLog.Write("auto-ingest library refresh failed: " + ex.Message);
        }
        _vm.ReportStatus($"导出完成（{modeLabel}）并已自动入库：{Path.GetFileName(exported.OutputPath)}；{outcome.Message}");
    }

    private async Task<string?> ResolveExportOutputPathAsync(ExportOptions options)
    {
        string source = _source.OriginalPath ?? _edit.Plan.OriginalPath ?? "";
        double duration = _edit.Plan.Duration > 0 ? _edit.Plan.Duration : _source.Duration;
        int effective = ExportPlanner.BuildEffectiveSegments(_edit.Plan.Segments, duration, options.CutMode).Count;
        var target = ExportTarget.Resolve(source, options, effective, DateTime.Now);
        Directory.CreateDirectory(target.Directory);
        if (!target.NeedsOverwriteConfirm)
            return target.Path;
        bool overwrite = await ConfirmDialog.ShowAsync(_mainHwnd, $"输出文件已存在：\n{target.Path}\n是否覆盖？", "覆盖");
        return overwrite ? target.Path : null;
    }

    private static async Task RevealExportAsync(string outputPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(outputPath);
            if (string.IsNullOrEmpty(dir))
                return;
            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(dir);
            await Windows.System.Launcher.LaunchFolderAsync(folder);
        }
        catch (Exception ex)
        {
            DiagLog.Write("reveal export failed: " + ex.Message);
        }
    }

    /// <summary>响应式三档：紧凑 &lt;1080（收起说明、收窄剪辑面板与播放条）、标准 1080–1439、宽屏 ≥1440（展开徽标/说明/宽面板）。</summary>
    private void ApplyResponsiveLayout()
    {
        if (Root is null || EditPanel is null)
            return;
        double width = Root.ActualWidth > 0 ? Root.ActualWidth : 1200;
        bool compact = width < 1080, wide = width >= 1440, tightBar = width < 1200;
        EditPanel.Width = compact ? 288 : wide ? 400 : 344;
        if (SegmentList is not null)
            SegmentList.MaxHeight = compact ? 180 : wide ? 400 : 280;
        if (EditShortcutHintTextBlock is not null)
            EditShortcutHintTextBlock.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (EditHeaderSubtitleTextBlock is not null)
            EditHeaderSubtitleTextBlock.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (EditSourceTextBlock is not null)
            EditSourceTextBlock.MaxLines = compact ? 1 : 2;
        if (ToolbarQualityLabel is not null)
            ToolbarQualityLabel.Visibility = tightBar ? Visibility.Collapsed : Visibility.Visible;
        if (QualityBox is not null)
            QualityBox.Width = compact ? 150 : wide ? 210 : 176;
        if (ProxyStatusTextBlock is not null)
            ProxyStatusTextBlock.MaxWidth = compact ? 80 : wide ? 240 : 140;
        if (NoticeTextBlock is not null)
            NoticeTextBlock.MaxWidth = compact ? 180 : wide ? 480 : 360;
        if (Toolbar is not null)
            Toolbar.Padding = compact ? new Thickness(12, 6, 12, 6) : new Thickness(16, 8, 16, 8);
        if (PlaybackBar is not null)
            PlaybackBar.Padding = compact ? new Thickness(12, 4, 12, 8) : new Thickness(16, 6, 16, 10);
        if (TimelineZoomSlider is not null)
            TimelineZoomSlider.Width = compact ? 96 : 140;
        if (TimelineGestureHintTextBlock is not null)
            TimelineGestureHintTextBlock.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (MediaInfoTextBlock is not null)
            MediaInfoTextBlock.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (PlaybackBadgeTextBlock is not null)
            PlaybackBadgeTextBlock.Visibility = Vis(wide && _nav.Page != ShellPage.Library);
        if (VolumeTextBlock is not null)
            VolumeTextBlock.Visibility = Vis(!compact);
        if (VolumeSlider is not null)
            VolumeSlider.Width = compact ? 86 : 110;
        RepositionChild();
        _dispatcher.TryEnqueue(RepositionChild);
    }

    private void OnExportOptionsClick(object sender, RoutedEventArgs e) => Observe(ShowExportOptionsOnlyAsync(), "export options");

    private async Task ShowExportOptionsOnlyAsync()
    {
        if (_mainHwnd == IntPtr.Zero)
            return;
        var result = await Views.ExportOptionsDialog.ShowAsync(_mainHwnd, AppServices.Settings.CurrentExportOptions);
        if (result is null)
            return;
        AppServices.Settings.SaveExportDefaults(result.Options, result.SkipDialogFuture);
        _vm.ReportStatus(result.SkipDialogFuture
            ? "导出默认设置已保存；以后不再显示导出对话框（可在设置中重新开启）"
            : "导出默认设置已保存（每次导出仍会弹出导出选项对话框）");
    }
    private void OnEditCancelExportClick(object sender, RoutedEventArgs e) => _edit.CancelExport();
    private void OnEditSystemPlayerClick(object sender, RoutedEventArgs e) => OpenCurrentInSystemPlayer();

    public Task<bool> EnterEditModeAsync()
    {
        if (_closing)
            return Task.FromResult(false);
        _nav.RequestEdit();
        SyncDisplayFlagsFromConfig();
        SyncTimelineInteractionSettings();
        ApplyResponsiveLayout();
        if (_player is not { IsInitialized: true } || _source.OriginalPath == null || !_vm.HasFile)
        {
            // 无视频也可进入剪辑台：显示空剪辑壳，视频从剪辑台内打开后再启动会话
            ShowPlayerSurface();
            SyncShellChrome();
            (EditPanel.Visibility, TimelineZoomBar.Visibility) = (Visibility.Visible, Visibility.Visible);
            _editAwaitingVideo = true;
            UpdateEditTimelineHeight();
            Timeline.ResetZoom();
            UpdateZoomUi();
            Timeline.ShowKeyframes = true;
            _visuals.End();
            Timeline.WaveformPlaceholder = _showWaveform ? "打开视频后生成声波图" : "";
            RepositionChild();
            _vm.EditSourceText = "尚未打开视频 · 点击「打开视频…」或拖入视频";
            (_vm.Keyframes, _vm.KeyframesReady) = (Array.Empty<double>(), false);
            SyncEditState();
            _vm.ReportStatus("已进入剪辑台：请点击「打开视频…」或拖入视频");
            return Task.FromResult(true);
        }
        _editAwaitingVideo = false;
        ShowPlayerSurface();
        SyncShellChrome();
        Timeline.ShowKeyframes = true;
        _editGeneration++;
        int gen = _editGeneration;
        (EditPanel.Visibility, TimelineZoomBar.Visibility) = (Visibility.Visible, Visibility.Visible);
        Timeline.ResetZoom();
        UpdateZoomUi();
        _vm.EditSourceText = $"{Path.GetFileName(_source.OriginalPath)} · {MediaProbe.BuildSummary(_mediaInfo)}";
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
            session.RequestWindow(_player?.Position ?? 0);
        }
        IReadOnlyList<double> kfs = session?.Snapshot() ?? Array.Empty<double>();
        _vm.Keyframes = kfs;
        _edit.BeginSession(path, _source.Duration, kfs);
        // 会话开始后 _edit.IsEditing 才为 true：此时再刷新一次缩放 UI，滑块与视口条才进入可用态。
        UpdateZoomUi();
        UpdateEditTimelineHeight();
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
            UpdateEditKeyframeText();
        }
        UpdateEditKeyframeText();
        RepositionChild();
        DiagLog.Write(
            $"edit enter: path={path} duration={_source.Duration:0.000} keyframes={kfs.Count} complete={session?.IsComplete} " +
            $"thumbnails={_showThumbnails} waveform={_showWaveform}");
        return Task.FromResult(true);
    }

    private void OnEditKeyframesChanged(KeyframeSession session, IReadOnlyList<double> list, int gen)
    {
        if (_closing || gen != _editGeneration || !_edit.IsEditing || !ReferenceEquals(_keyframeSession, session))
            return;
        _vm.Keyframes = list;
        bool complete = session.IsComplete, wasReady = _vm.KeyframesReady;
        _vm.KeyframesReady = complete;
        _edit.SetKeyframes(list, complete);
        if (complete && !wasReady)
            DiagLog.Write($"edit keyframes complete: count={list.Count}; path={session.FilePath}");
        UpdateEditKeyframeText();
    }

    private void StopKeyframeSession()
    {
        _keyframeSession?.Dispose();
        _keyframeSession = null;
    }

    private void UpdateEditKeyframeText()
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
            RepositionChild();
            return;
        }
        _nav.ExitEdit();
        if (_nav.Page == ShellPage.Player)
        {
            ShowPlayerSurface();
            RepositionChild();
        }
        else
        {
            _playerController.PauseForPlayerHidden();
            ShowLibrarySurface();
            Observe(RefreshLibraryAsync(), "library refresh");
        }
        SyncShellChrome();
    }

    /// <summary>只清理剪辑会话与剪辑台控件（不改变页面、不导航）；供导航、换文件与打开播放页前调用。</summary>
    private void TeardownEditSession()
    {
        if (!_edit.IsEditing && !_editAwaitingVideo)
            return;
        _editAwaitingVideo = false;
        Timeline.ShowKeyframes = false;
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
        (EditPanel.Visibility, TimelineZoomBar.Visibility, Timeline.Height) = (Visibility.Collapsed, Visibility.Collapsed, 40);
        Timeline.ResetZoom();
        UpdateZoomUi();
        RepositionChild();
    }

    private async Task OpenEntryInEditorAsync(LibraryEntry entry)
    {
        if (!entry.IsOnline && !File.Exists(entry.FilePath))
        {
            LibraryView.Workspace.SetDetailMessage("原片处于丢失状态，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        if (_edit.IsEditing || _editAwaitingVideo)
            TeardownEditSession();
        _nav.OpenEntryInEdit();
        ShowPlayerSurface();
        SyncShellChrome();
        if (!await _playerController.EnsureReadyAsync())
        {
            _vm.ReportStatus("播放器尚未就绪，无法进入剪辑台");
            _nav.GoLibrary();
            ShowLibraryView();
            return;
        }
        await _videoOpener.OpenFileAsync(entry.FilePath);
        bool loaded = await WaitUntilAsync(
            () => _vm.HasFile && _player is not null && PathEquals(_player.CurrentPath, Path.GetFullPath(entry.FilePath)), 15000, 30);
        if (!loaded)
        {
            _vm.ReportStatus("打开原片超时，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        _ = await EnterEditModeAsync();
    }

    private void HandleTimelineZoomChanged()
    {
        if (_closing)
            return;
        UpdateZoomUi();
        if (!_edit.IsEditing)
            return;
        Observe(_visuals.NotifyViewportChangedAsync(Timeline.ViewStart, Timeline.ViewEnd, Timeline.IsZoomed), "range strip");
    }

    private void OnTimelineZoomInClick(object sender, RoutedEventArgs e) => Timeline.ZoomIn();
    private void OnTimelineZoomOutClick(object sender, RoutedEventArgs e) => Timeline.ZoomOut();
    private void OnTimelineFitClick(object sender, RoutedEventArgs e) => Timeline.ResetZoom();

    private void OnTimelineZoomSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressZoomUi)
            return;
        double maxZoom = Timeline.MaxZoom;
        if (maxZoom <= 1.0001)
            return;
        double t = Math.Clamp(e.NewValue, 0, 100), zoom = Math.Pow(maxZoom, t / 100.0), anchor = _player?.Position ?? 0;
        if (anchor < Timeline.ViewStart - 1e-6 || anchor > Timeline.ViewEnd + 1e-6)
            anchor = (Timeline.ViewStart + Timeline.ViewEnd) * 0.5;
        Timeline.SetZoom(zoom, anchor);
    }

    private void OnTimelineScrollBarChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressZoomUi || !_edit.IsEditing || !Timeline.IsZoomed || _source.Duration <= 0)
            return;
        Timeline.PanToFraction(e.NewValue / _source.Duration);
    }

    private void HandleTimelineSegmentClicked(int index)
    {
        if (!_edit.IsEditing || _vm.IsExporting)
            return;
        if (index >= 0 && index < _vm.Segments.Count)
            _edit.SelectSegment(_vm.Segments[index]);
    }

    private void UpdateZoomUi()
    {
        if (TimelineZoomBar is null || Timeline is null)
            return;
        _suppressZoomUi = true;
        try
        {
            bool editing = _edit.IsEditing;
            double maxZoom = Timeline.MaxZoom, zoom = Math.Max(1.0, Timeline.Zoom);
            bool canZoom = editing && maxZoom > 1.0001;
            double sliderValue = canZoom ? Math.Log(zoom) / Math.Log(maxZoom) * 100.0 : 0;
            if (Math.Abs(TimelineZoomSlider.Value - sliderValue) > 0.01)
                TimelineZoomSlider.Value = sliderValue;
            (TimelineZoomSlider.IsEnabled, TimelineZoomTextBlock.Text) = (canZoom, $"{zoom:0.0}×");
            double dur = _source.Duration > 0 ? _source.Duration : _vm.DurationSeconds;
            double viewport = dur > 0 ? Math.Clamp(Timeline.MinVisibleSpan / dur, 0.0001, 1) : 1;
            double maxStart = Math.Max(0, 1 - viewport);
            (TimelineScrollBar.ViewportSize, TimelineScrollBar.Maximum) = (viewport, 1);
            double startFraction = dur > 0 ? Math.Clamp(Timeline.ViewStart / dur, 0, maxStart) : 0;
            if (Math.Abs(TimelineScrollBar.Value - startFraction) > 1e-6)
                TimelineScrollBar.Value = startFraction;
            (TimelineScrollBar.IsEnabled, TimelineZoomInButton.IsEnabled, TimelineZoomOutButton.IsEnabled, TimelineFitButton.IsEnabled) =
                (editing && Timeline.IsZoomed, editing && zoom < maxZoom - 1e-6, editing && Timeline.IsZoomed, editing && Timeline.IsZoomed);
        }
        finally
        {
            _suppressZoomUi = false;
        }
    }

    public bool OpenCurrentInSystemPlayer()
    {
        var path = _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.ReportEditFeedback("原片不存在，无法用系统播放器打开", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        if (!IsVideoPath(path))
        {
            _vm.ReportEditFeedback("仅支持用系统播放器打开视频文件：" + Path.GetFileName(path), severity: EditFeedbackSeverity.Warning);
            return false;
        }
        LastSystemPlayerProcess = null;
        // 自测可注入 launcher 回调：只验证按钮路径与反馈，不触发 ShellExecute（避免外部播放器首次运行弹窗）
        var err = SystemPlayer.Open(path, SystemOpenLauncherOverride, p => LastSystemPlayerProcess = p);
        if (err != null)
        {
            _vm.ReportEditFeedback("系统播放器打开失败：" + err, severity: EditFeedbackSeverity.Error);
            _vm.ReportStatus("系统播放器打开失败：" + err);
            return false;
        }
        string msg = $"已用系统默认播放器打开原片：{Path.GetFileName(path)}";
        _vm.ReportEditFeedback(msg, severity: EditFeedbackSeverity.Success);
        _vm.ReportStatus(msg);
        DiagLog.Write("edit open system player: " + path);
        return true;
    }

    private void OnSegmentColorBarLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Border border)
            ApplySegmentColorBar(border);
    }

    private void OnSegmentColorBarDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (_vm is not null && sender is Border border)
            ApplySegmentColorBar(border);
    }

    private static void ApplySegmentColorBar(Border border)
    {
        int slot = border.DataContext is ClipSegment seg ? seg.ColorSlot : border.Tag is int tag ? tag : 1;
        if (ClipVault.Win.Views.SegmentColors.BrushForSlot(slot) is { } brush)
            border.Background = brush;
    }

    private void OnSegmentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingEdit)
            return;
        var selected = SegmentList.SelectedItem as ClipSegment;
        if (ReferenceEquals(selected, _vm.SelectedSegment))
            return;
        _edit.SelectSegment(selected);
    }

    private void SyncEditState()
    {
        if (EditPanel is null)
            return;
        (EditSourceTextBlock.Text, EditKeyframeTextBlock.Text, EditStartTextBlock.Text, EditEndTextBlock.Text, SegmentCountTextBlock.Text) =
            (_vm.EditSourceText, _vm.EditKeyframeText, _vm.EditStartText, _vm.EditEndText, _vm.SegmentCountText);
        (EditModeTextBlock.Text, EditModeTextBlock.Visibility) = (_vm.EditModeText, Vis(!string.IsNullOrEmpty(_vm.EditModeText)));

        EditInfoBar.IsOpen = _vm.HasEditMessage;
        if (_vm.HasEditMessage)
        {
            EditInfoBar.Severity = _vm.EditMessageSeverity switch
            {
                EditFeedbackSeverity.Success => InfoBarSeverity.Success,
                EditFeedbackSeverity.Warning => InfoBarSeverity.Warning,
                EditFeedbackSeverity.Error => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational,
            };
            if (EditInfoBar.Message != _vm.EditMessage)
                EditInfoBar.Message = _vm.EditMessage;
        }
        SyncHistoryButton(EditUndoButton, _vm.UndoLabel, _vm.IsEditing && !_vm.IsExporting && _vm.CanUndo, "（Ctrl+Z）");
        SyncHistoryButton(EditRedoButton, _vm.RedoLabel, _vm.IsEditing && !_vm.IsExporting && _vm.CanRedo, "（Ctrl+Y）");
        if (ThumbToggle is not null)
            ThumbToggle.IsChecked = _showThumbnails;
        if (WaveToggle is not null)
            WaveToggle.IsChecked = _showWaveform;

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
        bool editing = _vm.IsEditing, hasSelection = _vm.SelectedSegment != null, hasSegments = _vm.HasSegments;
        bool kfReady = _vm.KeyframesReady, exporting = _vm.IsExporting, canEdit = editing && kfReady && !exporting;
        (SetStartButton.IsEnabled, SetEndButton.IsEnabled, SplitSegmentButton.IsEnabled) = (canEdit, canEdit, canEdit && hasSegments);
        (SortSegmentsButton.IsEnabled, ClearSelectionButton.IsEnabled, RemoveSegmentButton.IsEnabled, ClearSegmentsButton.IsEnabled) =
            (editing && hasSegments && !exporting, editing && !exporting, editing && hasSelection && !exporting, editing && hasSegments && !exporting);
        (ExportButton.IsEnabled, CancelExportButton.IsEnabled) = (editing && !exporting && kfReady, exporting);
        (ExportProgressBar.Value, ExportProgressBar.Visibility, ExportProgressTextBlock.Text, ExportProgressTextBlock.Visibility) =
            (_vm.ExportProgress, Vis(exporting), _vm.ExportProgressText, Vis(exporting));
        (ExportStatusTextBlock.Text, ExportStatusTextBlock.Visibility) = (_vm.ExportStatusText, Vis(!string.IsNullOrEmpty(_vm.ExportStatusText)));
    }

    private static void SyncHistoryButton(Button? button, string label, bool enabled, string shortcut)
    {
        if (button is null)
            return;
        if (!Equals(button.Content, label))
            button.Content = label;
        button.IsEnabled = enabled;
        ToolTipService.SetToolTip(button, label + shortcut);
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private sealed class TimelineVisualHostAdapter : ITimelineVisualHost
    {
        private readonly MainWindow _w;

        public TimelineVisualHostAdapter(MainWindow window) => _w = window;

        public async Task<bool> LoadStripAsync(string path, double stripStart, double stripEnd)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool queued = _w._dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    tcs.TrySetResult(await _w.Timeline.LoadStripAsync(path, stripStart, stripEnd));
                }
                catch (Exception ex)
                {
                    DiagLog.Write("timeline strip load failed: " + ex.Message);
                    tcs.TrySetResult(false);
                }
            });
            if (!queued) return false;
            return await tcs.Task;
        }

        public async Task<bool> LoadStripFrameAsync(int index, int totalFrames, string path, double stripStart, double stripEnd)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool queued = _w._dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    bool ok = await _w.Timeline.LoadStripFrameAsync(index, totalFrames, path, stripStart, stripEnd);
                    if (ok) DiagLog.Write($"edit thumbnail frame ready: {index + 1}/{totalFrames}");
                    tcs.TrySetResult(ok);
                }
                catch (Exception ex)
                {
                    DiagLog.Write($"edit thumbnail frame {index + 1} apply failed: {ex.Message}");
                    tcs.TrySetResult(false);
                }
            });
            if (!queued) return false;
            return await tcs.Task;
        }

        public void ClearStrip() => RunOnUi(() => _w.Timeline.ClearStrip());

        public Task SetWaveformAsync(WaveformData? waveform)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool queued = _w._dispatcher.TryEnqueue(() =>
            {
                _w.Timeline.Waveform = waveform;
                tcs.TrySetResult(true);
            });
            if (!queued) tcs.TrySetResult(false);
            return tcs.Task;
        }

        public void ClearWaveform() => RunOnUi(() => _w.Timeline.ClearWaveform());

        public void ApplyState(TimelineVisualSnapshot state) => RunOnUi(() => _w.ApplyVisualState(state));

        private void RunOnUi(Action action)
        {
            if (_w._dispatcher.HasThreadAccess) action();
            else _w._dispatcher.TryEnqueue(() => action());
        }
    }

    private sealed class EditWorkspaceUi : IEditWorkspaceUi
    {
        private readonly MainWindow _w;
        public EditWorkspaceUi(MainWindow window) => _w = window;
        public double? PlayheadSeconds => _w._player?.Position;

        public async Task<string?> PickExportPathAsync(string suggestedFileName, string extension)
        {
            if (_w.EditExportPathOverride is not null)
                return await _w.EditExportPathOverride();
            if (_w._mainHwnd == IntPtr.Zero)
                return null;
            string ext = string.IsNullOrWhiteSpace(extension) ? ".mp4" : extension;
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _w._mainHwnd);
            picker.SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedFileName);
            picker.DefaultFileExtension = ext;
            picker.FileTypeChoices.Add($"{ext.TrimStart('.').ToUpperInvariant()} 视频", [ext]);
            return (await picker.PickSaveFileAsync())?.Path is { Length: > 0 } path ? path : null;
        }

        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart)
        {
            _w.Timeline.Segments = segments;
            _w.Timeline.DraftStart = draftStart ?? double.NaN;
        }
    }
}
