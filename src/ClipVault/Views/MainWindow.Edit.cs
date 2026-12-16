using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;

namespace ClipVault.Views;

/// <summary>
/// M4 剪辑台视图：面板 / 时间轴 / 缩略图位图显示与事件转发；裁剪点约束、片段规划与导出编排在 EditWorkspace / EditPlan。
/// </summary>
public partial class MainWindow
{
    private readonly EditWorkspace _edit;
    private bool _systemFallbackAttempted;
    private CancellationTokenSource? _thumbCts;
    private Bitmap? _stripBitmap;
    private int _editGeneration;

    /// <summary>剪辑导出的 MP4 保存对话框扩展名（只读复用）。</summary>
    private static readonly string[] Mp4Patterns = ["*.mp4"];

    /// <summary>自测可替换剪辑导出路径选择器来源；生产为空时使用 Avalonia 原生保存文件选择器。</summary>
    private Func<Task<string?>>? EditExportPathOverride { get; set; }

    /// <summary>自测可替换系统播放器启动器，仅用于观察自动兜底是否触发。</summary>
    private Action<string>? SystemOpenLauncherOverride { get; set; }

    /// <summary>最近一次剪辑导出结果（自测观察用）。</summary>
    public MergeResult? LastMergeResult => _edit.LastMergeResult;

    /// <summary>当前是否处于剪辑台。</summary>
    public bool IsEditing => _edit.IsEditing;

    private void OnEditToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_edit.IsEditing) ExitEditMode();
        else _ = EnterEditModeAsync();
    }

    private void OnEditExitClick(object? sender, RoutedEventArgs e) => ExitEditMode();

    private void OnEditSetStartClick(object? sender, RoutedEventArgs e) => _edit.SetCutStartFromPlayhead();

    private void OnEditSetEndClick(object? sender, RoutedEventArgs e) => _edit.SetCutEndFromPlayhead();

    private void OnEditAddSegmentClick(object? sender, RoutedEventArgs e) => _edit.AddSegmentFromFields();

    private void OnEditRemoveSegmentClick(object? sender, RoutedEventArgs e) => _edit.RemoveSelectedSegment();

    private void OnEditClearSegmentsClick(object? sender, RoutedEventArgs e) => _edit.ClearSegments();

    private void OnEditExportClick(object? sender, RoutedEventArgs e) => _ = _edit.ExportWithPickerAsync();

    private void OnEditCancelExportClick(object? sender, RoutedEventArgs e) => _edit.CancelExport();

    private void OnEditSystemPlayerClick(object? sender, RoutedEventArgs e) => OpenCurrentInSystemPlayer();

    // ---------------------------------------------------------------- 进入 / 退出剪辑台

    /// <summary>从媒体库条目进入剪辑台：切到播放器视图、打开原片并进入剪辑模式。</summary>
    public async Task<bool> OpenEntryInEditorAsync(LibraryEntry entry)
    {
        if (!entry.IsOnline && !File.Exists(entry.FilePath))
        {
            LibraryView.Workspace.SetDetailMessage("原片处于丢失状态，无法进入剪辑台：" + entry.FilePath);
            return false;
        }
        ShowPlayerView();
        if (!await WaitUntilAsync(() => _player is { IsInitialized: true }, 5000))
        {
            _vm.ReportStatus("播放器尚未就绪，无法进入剪辑台");
            return false;
        }
        await OpenFileAsync(entry.FilePath);
        bool loaded = await WaitUntilAsync(
            () => _vm.HasFile && _player != null && PathEquals(_player.CurrentPath, Path.GetFullPath(entry.FilePath)),
            15000, 30);
        if (!loaded)
        {
            _vm.ReportStatus("打开原片超时，无法进入剪辑台：" + entry.FilePath);
            return false;
        }
        return await EnterEditModeAsync();
    }

    /// <summary>进入剪辑台（当前已加载原片）：准备关键帧与剪辑规划、显示面板并加载缩略图条。</summary>
    public async Task<bool> EnterEditModeAsync()
    {
        if (_closing) return false;
        if (_player == null || !_player.IsInitialized || _source.OriginalPath == null || !_vm.HasFile)
        {
            _vm.ReportStatus("请先打开视频再进入剪辑台");
            return false;
        }
        ShowPlayerView();
        _editGeneration++;
        EditPanel.IsVisible = true;
        Timeline.Height = 68;
        _vm.EditSourceText = $"{Path.GetFileName(_source.OriginalPath)} · {MediaProbe.BuildSummary(_mediaInfo)}";

        // 关键帧列表：已由打开文件流程异步加载则复用；否则现场获取一次
        IReadOnlyList<double> kfs = _vm.Keyframes;
        if (kfs.Count == 0 && _tools.FfprobePath.Length > 0)
        {
            try
            {
                kfs = await KeyframeService.GetKeyframesAsync(_tools.FfprobePath, _source.OriginalPath);
                if (!_closing) _vm.Keyframes = kfs;
            }
            catch (Exception ex)
            {
                DiagLog.Write("edit keyframes failed: " + ex.Message);
            }
        }

        _edit.BeginSession(_source.OriginalPath, _source.Duration, kfs);
        _vm.EditKeyframeText = kfs.Count > 0
            ? $"关键帧 {kfs.Count} 个（{kfs[0]:0.000}s … {kfs[^1]:0.000}s）· 时长 {_source.Duration:0.000}s · 缩略图条加载中…"
            : "未获取到关键帧列表（检查 ffprobe），无法校验裁剪点";

        _ = LoadThumbnailStripAsync();
        DiagLog.Write($"edit enter: path={_source.OriginalPath} duration={_source.Duration:0.000} keyframes={kfs.Count}");
        return true;
    }

    /// <summary>退出剪辑台：取消导出 / 缩略图任务，隐藏面板并恢复普通播放时间轴。</summary>
    public void ExitEditMode()
    {
        if (!_edit.IsEditing) return;
        try { _thumbCts?.Cancel(); } catch { /* 忽略 */ }
        _thumbCts?.Dispose();
        _thumbCts = null;
        _editGeneration++;
        _edit.EndSession();
        EditPanel.IsVisible = false;
        Timeline.Height = 40;
        Timeline.ThumbnailStrip = null;
        try { _stripBitmap?.Dispose(); } catch { /* 忽略 */ }
        _stripBitmap = null;
    }

    private static bool TryParseSeconds(string? text, out double seconds)
        => EditWorkspace.TryParseSeconds(text, out seconds);

    // ---------------------------------------------------------------- 缩略图条（位图显示）

    private async Task LoadThumbnailStripAsync()
    {
        if (_source.OriginalPath == null || _source.Fingerprint.Length == 0) return;
        string originalPath = _source.OriginalPath;
        string fp = _source.Fingerprint;
        double dur = _source.Duration;
        int gen = _editGeneration;
        _thumbCts?.Dispose();
        _thumbCts = new CancellationTokenSource();
        var ct = _thumbCts.Token;
        try
        {
            string stripPath = await Task.Run(
                () => ThumbnailService.EnsureStripAsync(_tools.FfmpegPath, originalPath, fp, dur, ct: ct), ct);
            if (ct.IsCancellationRequested || !_edit.IsEditing || gen != _editGeneration) return;
            var bmp = new Bitmap(stripPath);
            if (gen != _editGeneration || !_edit.IsEditing)
            {
                bmp.Dispose();
                return;
            }
            var old = Timeline.ThumbnailStrip;
            Timeline.ThumbnailStrip = bmp;
            if (_stripBitmap != null && !ReferenceEquals(_stripBitmap, bmp))
            {
                try { _stripBitmap.Dispose(); } catch { /* 忽略 */ }
            }
            _stripBitmap = bmp;
            if (!ReferenceEquals(old, bmp)) old?.Dispose();
            var kfs = _vm.Keyframes;
            _vm.EditKeyframeText = kfs.Count > 0
                ? $"关键帧 {kfs.Count} 个（{kfs[0]:0.000}s … {kfs[^1]:0.000}s）· 时长 {_source.Duration:0.000}s · 缩略图条 10 帧"
                : $"关键帧 0 个 · 时长 {_source.Duration:0.000}s · 缩略图条 10 帧";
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
                _vm.ReportEditFeedback("缩略图条生成失败：" + ex.Message);
        }
    }

    // ---------------------------------------------------------------- 系统播放器兜底

    /// <summary>「系统播放器打开原片」按钮：用 Shell 关联打开当前原片。</summary>
    public bool OpenCurrentInSystemPlayer()
    {
        var path = _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.ReportEditFeedback("原片不存在，无法用系统播放器打开");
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

    /// <summary>
    /// libmpv 应用内播放失败时的兜底：用系统默认播放器打开原片。返回是否成功启动。
    /// launcher/started 仅在自测中注入以观察进程边界；pathOverride 便于自测缺失路径分支。
    /// </summary>
    private bool TrySystemFallback(string reason, Action<string>? launcher = null, Action<Process>? started = null, string? pathOverride = null)
    {
        var path = pathOverride ?? _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.ReportStatus($"应用内播放失败（{reason}），未找到原片，无法用系统播放器兜底");
            return false;
        }
        var err = SystemPlayer.Open(path, launcher ?? SystemOpenLauncherOverride, started);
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

    /// <summary>剪辑工作台界面适配器：把导出路径选择与时间轴片段区间更新接到窗口控件。</summary>
    private sealed class EditWorkspaceUi : IEditWorkspaceUi
    {
        private readonly MainWindow _w;
        public EditWorkspaceUi(MainWindow window) => _w = window;

        public double? PlayheadSeconds => _w._player?.Position;

        public async Task<string?> PickExportPathAsync(string suggestedFileName)
        {
            if (_w.EditExportPathOverride != null) return await _w.EditExportPathOverride();
            var top = TopLevel.GetTopLevel(_w);
            if (top?.StorageProvider == null) return null;
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出剪辑结果",
                SuggestedFileName = suggestedFileName,
                DefaultExtension = "mp4",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("MP4 视频") { Patterns = Mp4Patterns },
                },
            });
            return file?.TryGetLocalPath();
        }

        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments)
            => _w.Timeline.Segments = segments;
    }
}
