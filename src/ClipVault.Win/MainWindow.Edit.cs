using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ClipVault.Win;

/// <summary>
/// M4 剪辑台视图：WinUI 风格面板（片段卡片 / 键帽提示 / InfoBar 反馈与撤销删除）、
/// 时间轴缩略图条与视口区间条联动、缩放工具行与视口条、片段叠加与事件转发；
/// 裁剪点约束、片段规划与导出编排在 EditWorkspace / EditPlan，视口计算在 TimelineViewport。
/// </summary>
public sealed partial class MainWindow
{
    private const int StripRangeDebounceMs = 300;

    private readonly EditWorkspace _edit;
    private CancellationTokenSource? _thumbCts;
    private CancellationTokenSource? _stripRangeCts;
    private CancellationTokenSource? _waveCts;
    private int _editGeneration;
    private bool _editAwaitingVideo;
    private int _stripRequestVersion;
    private bool _syncingEdit;
    private bool _thumbReady;
    private bool _thumbFailed;
    private int _thumbFramesReady;
    private int _thumbLoadCount;
    private int _thumbFramesShown;
    private bool _showThumbnails = true;
    private bool _showWaveform = true;
    private bool _waveReady;
    private bool _waveHasAudio;
    private bool _waveFailed;
    private int _waveLoadCount;
    private bool _suppressZoomUi;
    private string _baseStripPath = "";

    // 片段卡片拖拽排序（自绘插入指示线，手柄独占拖动避免误拖）
    private const double SegmentDragAutoScrollEdge = 16;
    private const double SegmentDragAutoScrollStep = 16;
    private bool _draggingSegment;
    private ClipSegment? _dragSegment;
    private int _dragFromIndex;
    private int _dragSlot;
    private uint _dragPointerId;
    private FrameworkElement? _dragHandle;
    private Point _dragLastPoint;
    private DispatcherTimer? _segmentDragTimer;
    private ScrollViewer? _segmentScrollViewer;

    /// <summary>最近一次剪辑导出结果。</summary>
    public MergeResult? LastMergeResult => _edit.LastMergeResult;

    /// <summary>释放窗口持有的可释放资源（缩略图/声波取消源）；窗口关闭与显式释放共用，幂等。</summary>
    public void Dispose()
    {
        CancelStripRangeWork();
        CancelWaveformWork();
        var cts = _thumbCts;
        _thumbCts = null;
        // CTS 由异步加载方法的 finally 释放；此处只发取消，避免工作线程仍在使用 Token 时被提前 Dispose
        CancelQuietly(cts);
        GC.SuppressFinalize(this);
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try
        {
            cts.Cancel();
        }
        catch
        {
            // 已取消或已释放
        }
    }

    /// <summary>当前是否处于剪辑台。</summary>
    public bool IsEditing => _edit.IsEditing;

    // ---------------------------------------------------------------- 进入 / 退出剪辑台

    private void ToggleEditMode()
    {
        if (_edit.IsEditing || _editAwaitingVideo)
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

    /// <summary>Ctrl+Z：剪辑台内撤销上一步片段操作（与面板撤销按钮同一入口）。</summary>
    private void OnCtrlZ()
    {
        if (IsTextInputFocused() || !_edit.IsEditing || _vm.IsExporting)
        {
            return;
        }
        _edit.Undo();
    }

    /// <summary>Ctrl+Y：剪辑台内重做被撤销的片段操作（与面板重做按钮同一入口）。</summary>
    private void OnCtrlY()
    {
        if (IsTextInputFocused() || !_edit.IsEditing || _vm.IsExporting)
        {
            return;
        }
        _edit.Redo();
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
        if (!_vm.IsExporting)
        {
            _edit.SetStartForSelectedSegment();
        }
    }

    private void OnEditNewSegmentClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting)
        {
            _edit.StartNewSegmentFromPlayhead();
        }
    }

    /// <summary>剪辑台内打开视频：加载完成后自动进入（或重入）剪辑会话。</summary>
    private async void OnEditOpenVideoClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await PickAndOpenAsync();
    }

    private void OnEditSetEndClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting)
        {
            _edit.SetEndFromPlayhead();
        }
    }

    private void OnEditClearSelectionClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _edit.ClearSelection();
    }

    private void OnEditRemoveSegmentClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting)
        {
            _edit.RemoveSelectedSegment();
        }
    }

    private void OnSegmentDeleteClick(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (_vm.IsExporting)
        {
            return;
        }
        if (sender is FrameworkElement { Tag: ClipSegment seg })
        {
            _edit.SelectSegment(seg);
            _edit.RemoveSelectedSegment();
        }
    }

    private void OnEditSplitClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting)
        {
            _edit.SplitAtPlayhead();
        }
    }

    private void OnEditSortByStartClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting && _vm.IsEditing)
        {
            _edit.SortSegmentsByStartTime();
        }
    }

    // ---------------------------------------------------------------- 片段卡片拖拽排序（手柄 + 插入指示线）

    private void OnSegmentDragHandlePressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_edit.IsEditing || _vm.IsExporting || sender is not FrameworkElement { Tag: ClipSegment seg } handle)
        {
            return;
        }
        if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }
        int from = _vm.Segments.IndexOf(seg);
        if (from < 0)
        {
            return;
        }
        _dragSegment = seg;
        _dragFromIndex = from;
        _dragSlot = from;
        _dragPointerId = e.Pointer.PointerId;
        _dragHandle = handle;
        _draggingSegment = true;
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
        _ = sender;
        if (!_draggingSegment || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }
        _dragLastPoint = e.GetCurrentPoint(SegmentListHost).Position;
        UpdateSegmentDropIndicator(_dragLastPoint);
        e.Handled = true;
    }

    private void OnSegmentDragHandleReleased(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (!_draggingSegment || e.Pointer.PointerId != _dragPointerId)
        {
            return;
        }
        _dragLastPoint = e.GetCurrentPoint(SegmentListHost).Position;
        UpdateSegmentDropIndicator(_dragLastPoint);
        int from = _dragFromIndex;
        int slot = _dragSlot;
        var handle = _dragHandle;
        try
        {
            handle?.ReleasePointerCapture(e.Pointer);
        }
        catch
        {
            // 指针已释放时忽略
        }
        EndSegmentDrag();
        int to = slot > from ? slot - 1 : slot;
        if (to != from && to >= 0 && to < _vm.Segments.Count)
        {
            _edit.MoveSegmentAt(from, to);
        }
        e.Handled = true;
    }

    private void OnSegmentDragHandleCanceled(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (_draggingSegment && e.Pointer.PointerId == _dragPointerId)
        {
            EndSegmentDrag();
        }
    }

    private void OnSegmentDragHandleCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (_draggingSegment && e.Pointer.PointerId == _dragPointerId)
        {
            EndSegmentDrag();
        }
    }

    private void UpdateSegmentDropIndicator(Point pointInHost)
    {
        int count = _vm.Segments.Count;
        if (count == 0 || SegmentDropIndicator is null || SegmentListHost is null)
        {
            return;
        }
        var tops = new double[count];
        var bottoms = new double[count];
        var hasBox = new bool[count];
        for (int i = 0; i < count; i++)
        {
            if (SegmentList.ContainerFromIndex(i) is not FrameworkElement container || container.ActualHeight <= 0)
            {
                continue;
            }
            Point top = container.TransformToVisual(SegmentListHost).TransformPoint(new Point(0, 0));
            tops[i] = top.Y;
            bottoms[i] = top.Y + container.ActualHeight;
            hasBox[i] = true;
        }
        int slot = -1;
        for (int i = 0; i < count; i++)
        {
            if (!hasBox[i]) continue;
            if (pointInHost.Y < (tops[i] + bottoms[i]) * 0.5)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (!hasBox[i]) continue;
                slot = pointInHost.Y >= tops[i] ? i + 1 : i;
                break;
            }
        }
        if (slot < 0) slot = _dragFromIndex;
        _dragSlot = slot;
        double y;
        if (slot < count && hasBox[slot])
        {
            y = tops[slot];
        }
        else
        {
            int last = count - 1;
            while (last >= 0 && !hasBox[last]) last--;
            y = last >= 0 ? bottoms[last] : 0;
        }
        y = Math.Clamp(y - 1, 0, Math.Max(0, SegmentListHost.ActualHeight - 2));
        SegmentDropIndicator.Visibility = Visibility.Visible;
        if (SegmentDropIndicator.RenderTransform is TranslateTransform transform)
        {
            transform.Y = y;
        }
        // 放回原位或原位后一格不改变顺序：指示线淡显
        SegmentDropIndicator.Opacity = slot == _dragFromIndex || slot == _dragFromIndex + 1 ? 0.45 : 1.0;
    }

    private void EnsureSegmentDragTimer()
    {
        if (_segmentDragTimer is not null)
        {
            _segmentDragTimer.Start();
            return;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += OnSegmentDragAutoScrollTick;
        _segmentDragTimer = timer;
        timer.Start();
    }

    private void OnSegmentDragAutoScrollTick(object? sender, object e)
    {
        _ = sender;
        _ = e;
        if (!_draggingSegment) return;
        if (_segmentScrollViewer is null)
        {
            _segmentScrollViewer = FindVisualChild<ScrollViewer>(SegmentList);
        }
        var scroll = _segmentScrollViewer;
        if (scroll is null || scroll.ScrollableHeight <= 0) return;
        Point listTop = SegmentList.TransformToVisual(SegmentListHost).TransformPoint(new Point(0, 0));
        double top = listTop.Y;
        double bottom = listTop.Y + SegmentList.ActualHeight;
        double offset = scroll.VerticalOffset;
        double target = offset;
        if (_dragLastPoint.Y < top + SegmentDragAutoScrollEdge && offset > 0)
        {
            target = Math.Max(0, offset - SegmentDragAutoScrollStep);
        }
        else if (_dragLastPoint.Y > bottom - SegmentDragAutoScrollEdge && offset < scroll.ScrollableHeight)
        {
            target = Math.Min(scroll.ScrollableHeight, offset + SegmentDragAutoScrollStep);
        }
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
            if (child is T match) return match;
            T? nested = FindVisualChild<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void EndSegmentDrag()
    {
        _draggingSegment = false;
        _dragSegment = null;
        _dragHandle = null;
        _dragPointerId = 0;
        _segmentDragTimer?.Stop();
        if (SegmentDropIndicator is not null)
        {
            SegmentDropIndicator.Visibility = Visibility.Collapsed;
            SegmentDropIndicator.Opacity = 1.0;
        }
    }

    private void OnEditUndoClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting)
        {
            _edit.Undo();
        }
    }

    private void OnEditRedoClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting)
        {
            _edit.Redo();
        }
    }

    private void OnThumbnailToggleClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        SetEditDisplayFlags(ThumbToggle.IsChecked == true, _showWaveform, persist: true);
    }

    private void OnWaveformToggleClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        SetEditDisplayFlags(_showThumbnails, WaveToggle.IsChecked == true, persist: true);
    }

    /// <summary>从 AppServices.Config 同步剪辑台显示开关（缩略图/声波）到时间轴与控件，按需启停加载任务。</summary>
    private void ApplyEditDisplayFromConfig()
    {
        var cfg = AppServices.Config;
        SetEditDisplayFlags(cfg.ShowThumbnails, cfg.ShowWaveform, persist: false);
    }

    private void SyncDisplayFlagsFromConfig()
    {
        var cfg = AppServices.Config;
        _showThumbnails = cfg.ShowThumbnails;
        _showWaveform = cfg.ShowWaveform;
        Timeline.ShowThumbnails = _showThumbnails;
        Timeline.ShowWaveform = _showWaveform;
        if (ThumbToggle is not null) ThumbToggle.IsChecked = _showThumbnails;
        if (WaveToggle is not null) WaveToggle.IsChecked = _showWaveform;
    }

    private void SetEditDisplayFlags(bool showThumbnails, bool showWaveform, bool persist)
    {
        bool thumbChanged = _showThumbnails != showThumbnails;
        bool waveChanged = _showWaveform != showWaveform;
        _showThumbnails = showThumbnails;
        _showWaveform = showWaveform;
        if (persist)
        {
            var cfg = AppServices.Config;
            cfg.ShowThumbnails = showThumbnails;
            cfg.ShowWaveform = showWaveform;
            cfg.TrySave(AppPaths.ConfigPath);
        }
        if (Timeline is null) return;
        Timeline.ShowThumbnails = showThumbnails;
        Timeline.ShowWaveform = showWaveform;
        if (ThumbToggle is not null) ThumbToggle.IsChecked = showThumbnails;
        if (WaveToggle is not null) WaveToggle.IsChecked = showWaveform;
        UpdateEditTimelineHeight();
        if (_edit.IsEditing)
        {
            if (thumbChanged)
            {
                if (showThumbnails)
                {
                    _thumbReady = false;
                    _thumbFailed = false;
                    _thumbFramesReady = 0;
                    Observe(LoadThumbnailStripAsync(), "thumbnail strip");
                }
                else
                {
                    StopThumbnailWork();
                }
            }
            if (waveChanged)
            {
                if (showWaveform)
                {
                    _waveReady = false;
                    _waveFailed = false;
                    Observe(LoadWaveformAsync(), "waveform");
                }
                else
                {
                    StopWaveformWork();
                }
            }
            UpdateEditKeyframeText();
        }
        else if (_editAwaitingVideo)
        {
            if (thumbChanged && !showThumbnails) StopThumbnailWork();
            if (waveChanged && !showWaveform) StopWaveformWork();
        }
    }

    /// <summary>按当前缩略图/声波显示开关计算剪辑台时间轴高度（双带 96、单带 68、均关闭 48）。</summary>
    private void UpdateEditTimelineHeight()
    {
        if (Timeline is null || (!_edit.IsEditing && !_editAwaitingVideo)) return;
        int bands = (_showThumbnails ? 1 : 0) + (_showWaveform ? 1 : 0);
        Timeline.Height = bands == 2 ? 96 : bands == 1 ? 68 : 48;
    }

    private void StopThumbnailWork()
    {
        CancelStripRangeWork();
        var cts = _thumbCts;
        _thumbCts = null;
        CancelQuietly(cts);
        _thumbReady = false;
        _thumbFailed = false;
        _thumbFramesReady = 0;
        _baseStripPath = "";
        Timeline.ClearStrip();
    }

    private void StopWaveformWork()
    {
        CancelWaveformWork();
        _waveReady = false;
        _waveHasAudio = false;
        _waveFailed = false;
        Timeline.ClearWaveform();
    }

    private void CancelWaveformWork()
    {
        var cts = _waveCts;
        _waveCts = null;
        CancelQuietly(cts);
    }

    private void ResetEditVisualization()
    {
        _thumbReady = false;
        _thumbFailed = false;
        _thumbFramesReady = 0;
        _baseStripPath = "";
        CancelStripRangeWork();
        var thumbCts = _thumbCts;
        _thumbCts = null;
        CancelQuietly(thumbCts);
        _waveReady = false;
        _waveHasAudio = false;
        _waveFailed = false;
        CancelWaveformWork();
        Timeline.ClearStrip();
        Timeline.ClearWaveform();
    }

    private void OnEditClearSegmentsClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_vm.IsExporting && _vm.IsEditing)
        {
            Observe(ConfirmClearSegmentsAsync(), "clear segments");
        }
    }

    private async Task ConfirmClearSegmentsAsync()
    {
        if (!_edit.IsEditing || !_vm.HasSegments)
        {
            return;
        }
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
        {
            _edit.ClearSegments();
        }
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

    /// <summary>进入剪辑台（当前已加载原片）：显示面板与缩放工具行、重置视口、启动关键帧渐进解析并加载缩略图条。</summary>
    public Task<bool> EnterEditModeAsync()
    {
        if (_closing)
        {
            return Task.FromResult(false);
        }
        SyncDisplayFlagsFromConfig();
        if (_player is not { IsInitialized: true } || _source.OriginalPath == null || !_vm.HasFile)
        {
            // 无视频也可进入剪辑台：显示空剪辑壳，视频从剪辑台内打开后再启动会话
            ShowPlayerView();
            EditPanel.Visibility = Visibility.Visible;
            TimelineZoomBar.Visibility = Visibility.Visible;
            _editAwaitingVideo = true;
            UpdateEditTimelineHeight();
            Timeline.ResetZoom();
            UpdateZoomUi();
            Timeline.ShowKeyframes = true;
            Timeline.ClearStrip();
            Timeline.ClearWaveform();
            Timeline.WaveformPlaceholder = _showWaveform ? "打开视频后生成声波图" : "";
            RepositionChild();
            _vm.EditSourceText = "尚未打开视频 · 点击「打开视频…」或拖入视频";
            _vm.Keyframes = Array.Empty<double>();
            _vm.KeyframesReady = false;
            SyncEditState();
            _vm.ReportStatus("已进入剪辑台：请点击「打开视频…」或拖入视频");
            return Task.FromResult(true);
        }
        _editAwaitingVideo = false;
        ShowPlayerView();
        Timeline.ShowKeyframes = true;
        _editGeneration++;
        int gen = _editGeneration;
        EditPanel.Visibility = Visibility.Visible;
        TimelineZoomBar.Visibility = Visibility.Visible;
        Timeline.ResetZoom();
        UpdateZoomUi();
        _vm.EditSourceText = $"{Path.GetFileName(_source.OriginalPath)} · {MediaProbe.BuildSummary(_mediaInfo)}";
        _vm.KeyframesReady = false;
        _vm.Keyframes = Array.Empty<double>();
        ResetEditVisualization();
        Timeline.WaveformPlaceholder = _showWaveform ? "声波图加载中…" : "";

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
        UpdateEditTimelineHeight();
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

        if (_showThumbnails)
        {
            Observe(LoadThumbnailStripAsync(), "thumbnail strip");
        }
        if (_showWaveform)
        {
            Observe(LoadWaveformAsync(), "waveform");
        }
        UpdateEditKeyframeText();
        RepositionChild();
        DiagLog.Write($"edit enter: path={path} duration={_source.Duration:0.000} keyframes={kfs.Count} complete={session?.IsComplete} thumbnails={_showThumbnails} waveform={_showWaveform}");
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
        bool complete = session.IsComplete;
        bool wasReady = _vm.KeyframesReady;
        _vm.KeyframesReady = complete;
        _edit.SetKeyframes(list, complete);
        if (complete && !wasReady)
        {
            DiagLog.Write($"edit keyframes complete: count={list.Count}; path={session.FilePath}");
        }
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
        string thumbPart;
        if (!_showThumbnails)
        {
            thumbPart = " · 缩略图已关闭";
        }
        else if (_thumbReady)
        {
            thumbPart = $" · 缩略图条 {ThumbnailService.StripFrames} 帧";
        }
        else if (_thumbFailed)
        {
            thumbPart = " · 缩略图条生成失败";
        }
        else if (_thumbFramesReady > 0)
        {
            thumbPart = $" · 缩略图条 {_thumbFramesReady}/{ThumbnailService.StripFrames} 帧…";
        }
        else
        {
            thumbPart = " · 缩略图条加载中…";
        }
        string wavePart;
        if (!_showWaveform)
        {
            wavePart = " · 声波图已关闭";
        }
        else if (_waveFailed)
        {
            wavePart = " · 声波图生成失败";
        }
        else if (_waveReady)
        {
            wavePart = _waveHasAudio ? " · 声波图已生成" : " · 无音频";
        }
        else
        {
            wavePart = " · 声波图加载中…";
        }
        _vm.EditKeyframeText = kfPart + thumbPart + wavePart;
    }

    /// <summary>退出剪辑台：停止关键帧解析并取消导出 / 缩略图 / 视口条任务，隐藏面板与缩放行并恢复普通播放时间轴。</summary>
    public void ExitEditMode()
    {
        if (!_edit.IsEditing && !_editAwaitingVideo)
        {
            return;
        }
        _editAwaitingVideo = false;
        Timeline.ShowKeyframes = false;
        if (!_edit.IsEditing)
        {
            ResetEditVisualization();
            EditPanel.Visibility = Visibility.Collapsed;
            TimelineZoomBar.Visibility = Visibility.Collapsed;
            Timeline.Height = 40;
            Timeline.ResetZoom();
            UpdateZoomUi();
            RepositionChild();
            return;
        }
        StopKeyframeSession();
        _vm.KeyframesReady = false;
        ResetEditVisualization();
        _editGeneration++;
        _edit.EndSession();
        EditPanel.Visibility = Visibility.Collapsed;
        TimelineZoomBar.Visibility = Visibility.Collapsed;
        Timeline.Height = 40;
        Timeline.ResetZoom();
        UpdateZoomUi();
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

    // ---------------------------------------------------------------- 缩略图条（Win2D 位图）与视口区间条

    private async Task LoadThumbnailStripAsync()
    {
        if (!_showThumbnails || _source.OriginalPath == null || _source.Fingerprint.Length == 0)
        {
            return;
        }
        string originalPath = _source.OriginalPath;
        string fp = _source.Fingerprint;
        double dur = _source.Duration;
        int gen = _editGeneration;
        _thumbLoadCount++;
        _thumbFailed = false;
        _thumbFramesReady = 0;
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
                () => ThumbnailService.EnsureStripProgressiveAsync(
                    _tools.FfmpegPath,
                    originalPath,
                    fp,
                    dur,
                    async (index, framePath) =>
                    {
                        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        bool queued = _dispatcher.TryEnqueue(async () =>
                        {
                            try
                            {
                                if (ct.IsCancellationRequested || !_showThumbnails || !_edit.IsEditing || gen != _editGeneration)
                                {
                                    tcs.TrySetResult(false);
                                    return;
                                }
                                bool frameOk = await Timeline.LoadStripFrameAsync(index, ThumbnailService.StripFrames, framePath, 0, dur);
                                if (frameOk)
                                {
                                    _thumbFramesReady = Timeline.PartialStripFramesReady;
                                    _thumbFramesShown++;
                                    UpdateEditKeyframeText();
                                    DiagLog.Write($"edit thumbnail frame ready: {index + 1}/{ThumbnailService.StripFrames}");
                                }
                                tcs.TrySetResult(frameOk);
                            }
                            catch (Exception ex)
                            {
                                DiagLog.Write($"edit thumbnail frame {index + 1} apply failed: {ex.Message}");
                                tcs.TrySetResult(false);
                            }
                        });
                        if (!queued) tcs.TrySetResult(false);
                        await tcs.Task;
                    },
                    ct: ct), ct);
            if (ct.IsCancellationRequested || !_showThumbnails || !_edit.IsEditing || gen != _editGeneration)
            {
                return;
            }
            bool loaded = await Timeline.LoadStripAsync(stripPath, 0, dur);
            if (!loaded || ct.IsCancellationRequested || !_showThumbnails || !_edit.IsEditing || gen != _editGeneration)
            {
                return;
            }
            _baseStripPath = stripPath;
            _thumbReady = true;
            _thumbFramesReady = 0;
            UpdateEditKeyframeText();
            UpdateZoomUi();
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
                _thumbFailed = true;
                _thumbFramesReady = 0;
                UpdateEditKeyframeText();
                _vm.ReportEditFeedback("缩略图条生成失败：" + ex.Message, severity: EditFeedbackSeverity.Warning);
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

    /// <summary>异步生成并加载声波峰值（仅剪辑台内、显示开关打开时）：先显示占位文案，就绪后绘制波形；无音轨显示「无音频」。</summary>
    private async Task LoadWaveformAsync()
    {
        if (!_showWaveform || _source.OriginalPath == null || _source.Fingerprint.Length == 0)
        {
            return;
        }
        string originalPath = _source.OriginalPath;
        string fp = _source.Fingerprint;
        double dur = _source.Duration;
        int gen = _editGeneration;
        _waveLoadCount++;
        _waveReady = false;
        _waveHasAudio = false;
        _waveFailed = false;
        CancelWaveformWork();
        var cts = new CancellationTokenSource();
        _waveCts = cts;
        var ct = cts.Token;
        Timeline.Waveform = null;
        Timeline.WaveformPlaceholder = "声波图加载中…";
        UpdateEditKeyframeText();
        try
        {
            var data = await Task.Run(
                () => WaveformService.EnsureWaveformAsync(_tools.FfmpegPath, originalPath, fp, dur, ct: ct), ct);
            if (ct.IsCancellationRequested || !_showWaveform || !_edit.IsEditing || gen != _editGeneration)
            {
                return;
            }
            _waveReady = true;
            _waveHasAudio = data.HasAudio && data.HasPeaks;
            Timeline.Waveform = data.HasPeaks ? data : null;
            Timeline.WaveformPlaceholder = _waveHasAudio ? "" : "无音频";
            UpdateEditKeyframeText();
            DiagLog.Write($"edit waveform ready: peaks={data.Peaks.Length} rate={data.PeaksPerSecond} hasAudio={data.HasAudio}");
        }
        catch (OperationCanceledException)
        {
            // 退出剪辑、关闭显示或换片取消
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit waveform failed: " + ex.Message);
            if (_edit.IsEditing && gen == _editGeneration && _showWaveform)
            {
                _waveFailed = true;
                _waveReady = false;
                Timeline.Waveform = null;
                Timeline.WaveformPlaceholder = "声波图生成失败";
                UpdateEditKeyframeText();
                _vm.ReportEditFeedback("声波图生成失败：" + ex.Message, severity: EditFeedbackSeverity.Warning);
            }
        }
        finally
        {
            if (ReferenceEquals(_waveCts, cts))
            {
                _waveCts = null;
            }
            cts.Dispose();
        }
    }

    private void CancelStripRangeWork()
    {
        _stripRequestVersion++;
        var prev = _stripRangeCts;
        _stripRangeCts = null;
        try
        {
            prev?.Cancel();
        }
        catch
        {
            // 已取消或已释放
        }
    }

    /// <summary>视口缩放/平移变化：同步缩放工具行与视口条，并在放大停稳后按可视区间重抽高分辨率缩略图条。</summary>
    private void HandleTimelineZoomChanged()
    {
        if (_closing)
        {
            return;
        }
        UpdateZoomUi();
        if (!_edit.IsEditing || !_thumbReady)
        {
            return;
        }
        Observe(RefreshStripForViewportAsync(), "range strip");
    }

    /// <summary>放大停稳（防抖 300ms）后为可视区间生成/加载高分辨率缩略图条；恢复 1× 时切回整片条。</summary>
    private async Task RefreshStripForViewportAsync()
    {
        int version = ++_stripRequestVersion;
        var prev = _stripRangeCts;
        var cts = new CancellationTokenSource();
        _stripRangeCts = cts;
        try
        {
            prev?.Cancel();
        }
        catch
        {
            // 已取消或已释放
        }
        var ct = cts.Token;
        int gen = _editGeneration;
        try
        {
            await Task.Delay(StripRangeDebounceMs, ct);
            if (ct.IsCancellationRequested || version != _stripRequestVersion || !_edit.IsEditing || !_thumbReady || gen != _editGeneration || _source.OriginalPath == null)
            {
                return;
            }
            string originalPath = _source.OriginalPath;
            string fp = _source.Fingerprint;
            double dur = _source.Duration;
            if (dur <= 0) return;
            if (!Timeline.IsZoomed)
            {
                if (_baseStripPath.Length > 0 && !(Timeline.StripStart <= 0.001 && Timeline.StripEnd >= dur - 0.001 && Timeline.StripPath == _baseStripPath))
                {
                    await Timeline.LoadStripAsync(_baseStripPath, 0, dur);
                }
                return;
            }
            double viewStart = Timeline.ViewStart;
            double viewEnd = Timeline.ViewEnd;
            string rangePath = await Task.Run(
                () => ThumbnailService.EnsureRangeStripAsync(_tools.FfmpegPath, originalPath, fp, dur, viewStart, viewEnd, ct: ct), ct);
            if (ct.IsCancellationRequested || version != _stripRequestVersion || !_edit.IsEditing || !_thumbReady || gen != _editGeneration)
            {
                return;
            }
            await Timeline.LoadStripAsync(rangePath, viewStart, viewEnd);
            DiagLog.Write($"edit range strip ready: {viewStart:0.00}-{viewEnd:0.00}s path={rangePath}");
        }
        catch (OperationCanceledException)
        {
            // 视口再次变化或退出剪辑取消
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit range strip failed: " + ex.Message);
            // 回退整片条（保留视口映射，画质较低但可用）
            if (version == _stripRequestVersion && _edit.IsEditing && _baseStripPath.Length > 0)
            {
                try
                {
                    await Timeline.LoadStripAsync(_baseStripPath, 0, _source.Duration);
                }
                catch (Exception fallbackEx)
                {
                    DiagLog.Write("edit range strip fallback failed: " + fallbackEx.Message);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_stripRangeCts, cts))
            {
                _stripRangeCts = null;
            }
            cts.Dispose();
        }
    }

    // ---------------------------------------------------------------- 时间轴缩放工具行与视口条

    private void OnTimelineZoomInClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Timeline.ZoomIn();
    }

    private void OnTimelineZoomOutClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Timeline.ZoomOut();
    }

    private void OnTimelineFitClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Timeline.ResetZoom();
    }

    private void OnTimelineZoomSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressZoomUi)
        {
            return;
        }
        double maxZoom = Timeline.MaxZoom;
        if (maxZoom <= 1.0001)
        {
            return;
        }
        double t = Math.Clamp(e.NewValue, 0, 100);
        double zoom = Math.Pow(maxZoom, t / 100.0);
        double anchor = _player?.Position ?? 0;
        if (anchor < Timeline.ViewStart - 1e-6 || anchor > Timeline.ViewEnd + 1e-6)
        {
            anchor = (Timeline.ViewStart + Timeline.ViewEnd) * 0.5;
        }
        Timeline.SetZoom(zoom, anchor);
    }

    private void OnTimelineScrollBarChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _ = sender;
        if (_suppressZoomUi)
        {
            return;
        }
        if (!_edit.IsEditing || !Timeline.IsZoomed || _source.Duration <= 0)
        {
            return;
        }
        Timeline.PanToFraction(e.NewValue / _source.Duration);
    }

    private void HandleTimelineSegmentClicked(int index)
    {
        if (!_edit.IsEditing || _vm.IsExporting)
        {
            return;
        }
        if (index >= 0 && index < _vm.Segments.Count)
        {
            _edit.SelectSegment(_vm.Segments[index]);
        }
    }

    /// <summary>同步缩放工具行（对数滑块 / 倍率文字 / 视口条）与按钮可用态。</summary>
    private void UpdateZoomUi()
    {
        if (TimelineZoomBar is null || Timeline is null)
        {
            return;
        }
        _suppressZoomUi = true;
        try
        {
            bool editing = _edit.IsEditing;
            double maxZoom = Timeline.MaxZoom;
            bool canZoom = editing && maxZoom > 1.0001;
            double zoom = Math.Max(1.0, Timeline.Zoom);
            double sliderValue = canZoom ? Math.Log(zoom) / Math.Log(maxZoom) * 100.0 : 0;
            if (Math.Abs(TimelineZoomSlider.Value - sliderValue) > 0.01)
            {
                TimelineZoomSlider.Value = sliderValue;
            }
            TimelineZoomSlider.IsEnabled = canZoom;
            TimelineZoomTextBlock.Text = $"{zoom:0.0}×";
            double dur = _source.Duration > 0 ? _source.Duration : _vm.DurationSeconds;
            double viewport = dur > 0 ? Math.Clamp(Timeline.MinVisibleSpan / dur, 0.0001, 1) : 1;
            double maxStart = Math.Max(0, 1 - viewport);
            TimelineScrollBar.ViewportSize = viewport;
            TimelineScrollBar.Maximum = 1;
            double startFraction = dur > 0 ? Math.Clamp(Timeline.ViewStart / dur, 0, maxStart) : 0;
            if (Math.Abs(TimelineScrollBar.Value - startFraction) > 1e-6)
            {
                TimelineScrollBar.Value = startFraction;
            }
            TimelineScrollBar.IsEnabled = editing && Timeline.IsZoomed;
            TimelineZoomInButton.IsEnabled = editing && zoom < maxZoom - 1e-6;
            TimelineZoomOutButton.IsEnabled = editing && Timeline.IsZoomed;
            TimelineFitButton.IsEnabled = editing && Timeline.IsZoomed;
        }
        finally
        {
            _suppressZoomUi = false;
        }
    }

    // ---------------------------------------------------------------- 系统播放器打开原片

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

    // ---------------------------------------------------------------- 视图模型 → 剪辑台控件

    /// <summary>片段卡片左侧色条：按 ColorSlot 从主题 token 取刷子（与时间轴共用 10 色调色板）。</summary>
    private void OnSegmentColorBarLoaded(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (sender is Border border) ApplySegmentColorBar(border);
    }

    private void OnSegmentColorBarDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        _ = args;
        if (_vm is null) return;
        if (sender is Border border) ApplySegmentColorBar(border);
    }

    private static void ApplySegmentColorBar(Border border)
    {
        int slot = border.DataContext is ClipSegment seg
            ? seg.ColorSlot
            : border.Tag is int tag ? tag : 1;
        Brush? brush = ClipVault.Win.Views.SegmentColors.BrushForSlot(slot);
        if (brush is not null)
        {
            border.Background = brush;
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
        var selected = SegmentList.SelectedItem as ClipSegment;
        if (ReferenceEquals(selected, _vm.SelectedSegment))
        {
            return;
        }
        _edit.SelectSegment(selected);
    }

    private void SyncEditState()
    {
        if (EditPanel is null)
        {
            return;
        }
        EditSourceTextBlock.Text = _vm.EditSourceText;
        EditKeyframeTextBlock.Text = _vm.EditKeyframeText;
        EditStartTextBlock.Text = _vm.EditStartText;
        EditEndTextBlock.Text = _vm.EditEndText;
        EditModeTextBlock.Text = _vm.EditModeText;
        EditModeTextBlock.Visibility = Vis(!string.IsNullOrEmpty(_vm.EditModeText));
        SegmentCountTextBlock.Text = _vm.SegmentCountText;

        // InfoBar 反馈（严重级别 + 撤销删除按钮）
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
            {
                EditInfoBar.Message = _vm.EditMessage;
            }
        }
        if (EditUndoButton is not null)
        {
            string undoText = _vm.UndoLabel;
            if (!Equals(EditUndoButton.Content, undoText))
            {
                EditUndoButton.Content = undoText;
            }
            EditUndoButton.IsEnabled = _vm.IsEditing && !_vm.IsExporting && _vm.CanUndo;
            ToolTipService.SetToolTip(EditUndoButton, undoText + "（Ctrl+Z）");
        }
        if (EditRedoButton is not null)
        {
            string redoText = _vm.RedoLabel;
            if (!Equals(EditRedoButton.Content, redoText))
            {
                EditRedoButton.Content = redoText;
            }
            EditRedoButton.IsEnabled = _vm.IsEditing && !_vm.IsExporting && _vm.CanRedo;
            ToolTipService.SetToolTip(EditRedoButton, redoText + "（Ctrl+Y）");
        }
        if (ThumbToggle is not null) ThumbToggle.IsChecked = _showThumbnails;
        if (WaveToggle is not null) WaveToggle.IsChecked = _showWaveform;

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
        bool editing = _vm.IsEditing;
        bool hasSelection = _vm.SelectedSegment != null;
        bool hasSegments = _vm.HasSegments;
        bool kfReady = _vm.KeyframesReady;
        bool exporting = _vm.IsExporting;
        bool canEdit = editing && kfReady && !exporting;
        SetStartButton.IsEnabled = canEdit;
        SetEndButton.IsEnabled = canEdit;
        SplitSegmentButton.IsEnabled = canEdit && hasSegments;
        SortSegmentsButton.IsEnabled = editing && hasSegments && !exporting;
        ClearSelectionButton.IsEnabled = editing && !exporting;
        RemoveSegmentButton.IsEnabled = editing && hasSelection && !exporting;
        ClearSegmentsButton.IsEnabled = editing && hasSegments && !exporting;
        ExportButton.IsEnabled = editing && !exporting && kfReady;
        CancelExportButton.IsEnabled = exporting;
        ExportProgressBar.Value = _vm.ExportProgress;
        ExportProgressBar.Visibility = Vis(exporting);
        ExportProgressTextBlock.Text = _vm.ExportProgressText;
        ExportProgressTextBlock.Visibility = Vis(exporting);
        ExportStatusTextBlock.Text = _vm.ExportStatusText;
        ExportStatusTextBlock.Visibility = Vis(!string.IsNullOrEmpty(_vm.ExportStatusText));
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------- 剪辑工作台界面适配器

    /// <summary>剪辑工作台界面适配器：把导出路径选择与时间轴片段区间/待定起点更新接到窗口控件。</summary>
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

        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart)
        {
            _w.Timeline.Segments = segments;
            _w.Timeline.DraftStart = draftStart ?? double.NaN;
        }
    }
}
