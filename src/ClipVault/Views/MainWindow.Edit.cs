using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClipVault.Editing;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault.Views;

/// <summary>
/// M4 剪辑台：内嵌播放器（复用 libmpv / 代理预览）+ 关键帧时间轴缩略图条 +
/// 无损裁剪/合并（多段流水线，参数一致 concat copy，不一致重编码合并）+ 系统播放器兜底。
/// </summary>
public partial class MainWindow
{
    private bool _editing;
    private bool _systemFallbackAttempted;
    private CancellationTokenSource? _exportCts;
    private CancellationTokenSource? _thumbCts;
    private Bitmap? _stripBitmap;
    private int _editGeneration;

    /// <summary>自测可替换剪辑导出路径选择器来源；生产为空时使用 Avalonia 原生保存文件选择器。</summary>
    public Func<Task<string?>>? EditExportPathOverride { get; set; }

    /// <summary>自测可替换系统播放器启动器，仅用于观察自动兜底是否触发。</summary>
    public Action<string>? SystemOpenLauncherOverride { get; set; }

    /// <summary>最近一次剪辑导出结果（自测观察用）。</summary>
    public MergeResult? LastMergeResult { get; private set; }

    /// <summary>当前是否处于剪辑台。</summary>
    public bool IsEditing => _editing;

    private void OnEditToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_editing) ExitEditMode();
        else _ = EnterEditModeAsync();
    }

    private void OnEditExitClick(object? sender, RoutedEventArgs e) => ExitEditMode();

    private void OnEditSetStartClick(object? sender, RoutedEventArgs e) => SetCutStartFromPlayhead();

    private void OnEditSetEndClick(object? sender, RoutedEventArgs e) => SetCutEndFromPlayhead();

    private void OnEditAddSegmentClick(object? sender, RoutedEventArgs e) => AddSegmentFromFields();

    private void OnEditRemoveSegmentClick(object? sender, RoutedEventArgs e) => RemoveSelectedSegment();

    private void OnEditClearSegmentsClick(object? sender, RoutedEventArgs e) => ClearSegments();

    private void OnEditExportClick(object? sender, RoutedEventArgs e) => _ = ExportWithPickerAsync();

    private void OnEditCancelExportClick(object? sender, RoutedEventArgs e) => CancelExport();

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
            _vm.StatusText = "播放器尚未就绪，无法进入剪辑台";
            return false;
        }
        await OpenFileAsync(entry.FilePath);
        bool loaded = await WaitUntilAsync(
            () => _vm.HasFile && _player != null && PathEquals(_player.CurrentPath, Path.GetFullPath(entry.FilePath)),
            15000, 30);
        if (!loaded)
        {
            _vm.StatusText = "打开原片超时，无法进入剪辑台：" + entry.FilePath;
            return false;
        }
        return await EnterEditModeAsync();
    }

    /// <summary>进入剪辑台（当前已加载原片）：加载关键帧、生成/复用缩略图条、初始化裁剪点。</summary>
    public async Task<bool> EnterEditModeAsync()
    {
        if (_closing) return false;
        if (_player == null || !_player.IsInitialized || _source.OriginalPath == null || !_vm.HasFile)
        {
            _vm.StatusText = "请先打开视频再进入剪辑台";
            return false;
        }
        ShowPlayerView();
        _editing = true;
        _editGeneration++;
        _vm.IsEditing = true;
        _vm.EditButtonLabel = "退出剪辑";
        EditPanel.IsVisible = true;
        Timeline.Height = 68;
        _vm.ExportStatusText = "";
        _vm.ExportProgressText = "";
        _vm.ExportProgress = 0;
        _vm.IsExporting = false;
        LastMergeResult = null;

        _vm.EditSourceText = $"{Path.GetFileName(_source.OriginalPath)} · {MediaProbe.BuildSummary(_mediaInfo)}";

        // 关键帧列表：已由打开文件流程异步加载则复用；否则现场获取一次
        IReadOnlyList<double> kfs = _vm.Keyframes;
        if (kfs.Count == 0 && _tools.FfprobePath.Length > 0)
        {
            try
            {
                kfs = await KeyframeService.GetKeyframesAsync(_tools.FfprobePath, _source.OriginalPath);
                if (_editing) _vm.Keyframes = kfs;
            }
            catch (Exception ex)
            {
                DiagLog.Write("edit keyframes failed: " + ex.Message);
            }
        }
        _vm.EditKeyframeText = kfs.Count > 0
            ? $"关键帧 {kfs.Count} 个（{kfs[0]:0.000}s … {kfs[^1]:0.000}s）· 时长 {_source.Duration:0.000}s · 缩略图条加载中…"
            : "未获取到关键帧列表（检查 ffprobe），无法校验裁剪点";

        double start = kfs.Count > 0 ? Math.Max(0, kfs[0]) : 0;
        double end = _source.Duration > 0 ? _source.Duration : kfs.Count > 0 ? kfs[^1] : 0;
        _vm.EditStartText = FormatEditSeconds(start);
        _vm.EditEndText = FormatEditSeconds(end);

        ClearSegmentsInternal();
        _vm.EditMessage = "用「起点/终点 = 播放头」吸附关键帧，再点击「添加片段」；多段按顺序裁剪并合并。";
        UpdateSegmentsUi();

        _ = LoadThumbnailStripAsync();
        DiagLog.Write($"edit enter: path={_source.OriginalPath} duration={_source.Duration:0.000} keyframes={kfs.Count}");
        return true;
    }

    /// <summary>退出剪辑台：取消导出/缩略图任务，恢复普通播放时间轴。</summary>
    public void ExitEditMode()
    {
        if (!_editing) return;
        CancelExport();
        try { _thumbCts?.Cancel(); } catch { /* 忽略 */ }
        _thumbCts?.Dispose();
        _thumbCts = null;
        _editGeneration++;
        _editing = false;
        _vm.IsEditing = false;
        _vm.EditButtonLabel = "剪辑";
        EditPanel.IsVisible = false;
        Timeline.Height = 40;
        Timeline.Segments = null;
        Timeline.ThumbnailStrip = null;
        try { _stripBitmap?.Dispose(); } catch { /* 忽略 */ }
        _stripBitmap = null;
        ClearSegmentsInternal();
        UpdateSegmentsUi();
        _vm.EditMessage = "";
        _vm.ExportStatusText = "";
        _vm.ExportProgressText = "";
        _vm.ExportProgress = 0;
        _vm.IsExporting = false;
    }

    private static string FormatEditSeconds(double seconds)
        => double.IsNaN(seconds) || seconds < 0 ? "0.000" : seconds.ToString("0.000", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- 缩略图条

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
                () => ThumbnailService.EnsureStripAsync(_tools.FfmpegPath, originalPath, fp, dur, ct), ct);
            if (ct.IsCancellationRequested || !_editing || gen != _editGeneration) return;
            var bmp = new Bitmap(stripPath);
            if (gen != _editGeneration || !_editing)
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
            if (_editing && gen == _editGeneration)
                _vm.EditMessage = "缩略图条生成失败：" + ex.Message;
        }
    }

    // ---------------------------------------------------------------- 裁剪点与片段

    private static bool TryParseSeconds(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimEnd('s', 'S', '秒').Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
               || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds);
    }

    /// <summary>起点 = 当前播放头位置，吸附到最近关键帧。</summary>
    public double? SetCutStartFromPlayhead()
    {
        if (!_editing || _player == null || !_vm.HasFile)
        {
            _vm.EditMessage = "请先进入剪辑台并打开原片";
            return null;
        }
        double raw = _player.Position;
        if (double.IsNaN(raw) || raw < 0) raw = 0;
        var kfs = _vm.Keyframes;
        if (kfs.Count == 0)
        {
            _vm.EditMessage = "未取得关键帧列表，无法吸附起点";
            return null;
        }
        var snap = KeyframeSnap.SnapNearest(raw, kfs, _source.Duration, isEnd: false);
        _vm.EditStartText = FormatEditSeconds(snap.Time);
        _vm.EditMessage = snap.Snapped
            ? $"起点已吸附到关键帧 {FormatEditSeconds(snap.Time)}s（播放头 {FormatEditSeconds(raw)}s，偏移 {snap.Distance:0.000}s）"
            : $"起点设为 {FormatEditSeconds(snap.Time)}s（已在关键帧上）";
        return snap.Time;
    }

    /// <summary>终点 = 当前播放头位置，吸附到最近关键帧或片尾。</summary>
    public double? SetCutEndFromPlayhead()
    {
        if (!_editing || _player == null || !_vm.HasFile)
        {
            _vm.EditMessage = "请先进入剪辑台并打开原片";
            return null;
        }
        double raw = Math.Clamp(_player.Position, 0, _source.Duration > 0 ? _source.Duration : 1e9);
        var kfs = _vm.Keyframes;
        if (kfs.Count == 0)
        {
            _vm.EditMessage = "未取得关键帧列表，无法吸附终点";
            return null;
        }
        var snap = KeyframeSnap.SnapNearest(raw, kfs, _source.Duration, isEnd: true);
        _vm.EditEndText = FormatEditSeconds(snap.Time);
        bool isEof = _source.Duration > 0 && Math.Abs(snap.Time - _source.Duration) <= 1e-6;
        _vm.EditMessage = snap.Snapped
            ? $"终点已吸附到{(isEof ? "片尾" : "关键帧")} {FormatEditSeconds(snap.Time)}s（播放头 {FormatEditSeconds(raw)}s，偏移 {snap.Distance:0.000}s）"
            : $"终点设为 {FormatEditSeconds(snap.Time)}s（{(isEof ? "片尾" : "已在关键帧上")}）";
        return snap.Time;
    }

    /// <summary>按输入框中的起止秒数添加片段；裁剪点不在关键帧上时拒绝并在编辑提示中说明。</summary>
    public bool AddSegmentFromFields()
    {
        if (!_editing || _source.OriginalPath == null)
        {
            _vm.EditMessage = "请先进入剪辑台并打开原片";
            return false;
        }
        if (!TryParseSeconds(_vm.EditStartText, out var start) || !TryParseSeconds(_vm.EditEndText, out var end))
        {
            _vm.EditMessage = "无法添加片段：起点和终点必须为数字秒数";
            return false;
        }
        var validation = KeyframeSnap.Validate(start, end, _vm.Keyframes, _source.Duration);
        if (!validation.Ok)
        {
            _vm.EditMessage = "无法添加片段：" + validation.Error;
            return false;
        }
        if (_source.Duration > 0 && Math.Abs(end - _source.Duration) <= KeyframeSnap.EndToleranceSeconds) end = _source.Duration;

        var seg = new ClipSegment
        {
            SourcePath = _source.OriginalPath,
            StartSeconds = start,
            EndSeconds = end,
            Index = _vm.Segments.Count + 1,
        };
        _vm.Segments.Add(seg);
        _vm.SelectedSegment = seg;
        UpdateSegmentsUi();
        _vm.EditMessage = $"已添加片段 {seg.Index}：{seg.TimeRangeText}（{seg.DurationSeconds:0.00}s）";
        return true;
    }

    public void RemoveSelectedSegment()
    {
        var sel = _vm.SelectedSegment;
        if (sel == null)
        {
            _vm.EditMessage = "请先在片段列表中选择要移除的片段";
            return;
        }
        int idx = _vm.Segments.IndexOf(sel);
        if (idx < 0) return;
        _vm.Segments.RemoveAt(idx);
        _vm.SelectedSegment = _vm.Segments.Count == 0
            ? null
            : _vm.Segments[Math.Min(idx, _vm.Segments.Count - 1)];
        UpdateSegmentsUi();
        _vm.EditMessage = $"已移除片段（剩余 {_vm.Segments.Count} 段）";
    }

    /// <summary>移除指定序号的片段（0 起始，自测用）。</summary>
    public bool RemoveSegmentAt(int index)
    {
        if (index < 0 || index >= _vm.Segments.Count) return false;
        _vm.SelectedSegment = _vm.Segments[index];
        RemoveSelectedSegment();
        return true;
    }

    public void ClearSegments()
    {
        ClearSegmentsInternal();
        UpdateSegmentsUi();
        _vm.EditMessage = "已清空片段列表";
    }

    private void ClearSegmentsInternal()
    {
        _vm.Segments.Clear();
        _vm.SelectedSegment = null;
    }

    private void UpdateSegmentsUi()
    {
        for (int i = 0; i < _vm.Segments.Count; i++) _vm.Segments[i].Index = i + 1;
        _vm.NotifySegmentsChanged();
        double total = _vm.Segments.Sum(s => s.DurationSeconds);
        _vm.SegmentCountText = _vm.Segments.Count == 0
            ? "片段 0 个"
            : $"片段 {_vm.Segments.Count} 个 · 合计 {total:0.00}s";
        Timeline.Segments = _editing
            ? _vm.Segments.Select(s => new SegmentRange(s.StartSeconds, s.EndSeconds, s.Index)).ToList()
            : null;
    }

    // ---------------------------------------------------------------- 导出（无损裁剪 / 合并）

    /// <summary>「导出片段 / 合并…」按钮路径：选择输出路径（或自测注入）后导出。</summary>
    public async Task<MergeResult?> ExportWithPickerAsync()
    {
        if (!_editing) return null;
        if (_vm.IsExporting)
        {
            _vm.EditMessage = "正在导出中，请等待完成或取消";
            return null;
        }
        if (_vm.Segments.Count == 0)
        {
            _vm.EditMessage = "没有可导出的片段，请先添加至少一个片段";
            return null;
        }
        string? path;
        try
        {
            if (EditExportPathOverride != null)
            {
                path = await EditExportPathOverride();
            }
            else
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider == null) return null;
                string stem = _source.OriginalPath != null ? Path.GetFileNameWithoutExtension(_source.OriginalPath) : "ClipVault";
                string suffix = _vm.Segments.Count == 1 ? "_cut" : "_merged";
                var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "导出剪辑结果",
                    SuggestedFileName = $"{stem}{suffix}_{DateTime.Now:yyyyMMdd-HHmmss}.mp4",
                    DefaultExtension = "mp4",
                    FileTypeChoices = new[]
                    {
                        new FilePickerFileType("MP4 视频") { Patterns = new[] { "*.mp4" } },
                    },
                });
                path = file?.TryGetLocalPath();
            }
        }
        catch (Exception ex)
        {
            _vm.EditMessage = "选择输出文件失败：" + ex.Message;
            return null;
        }
        if (string.IsNullOrWhiteSpace(path)) return null;
        return await ExportToPathAsync(path!);
    }

    /// <summary>把当前片段列表导出到指定路径：单段无损裁剪，多段参数一致无损合并，不一致重编码合并。</summary>
    public async Task<MergeResult?> ExportToPathAsync(string outputPath)
    {
        if (!_editing || _source.OriginalPath == null)
        {
            _vm.EditMessage = "请先进入剪辑台并添加片段";
            return null;
        }
        if (_vm.IsExporting)
        {
            _vm.EditMessage = "正在导出中，请等待完成或取消";
            return null;
        }
        if (_vm.Segments.Count == 0)
        {
            _vm.EditMessage = "没有可导出的片段，请先添加至少一个片段";
            return null;
        }
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            _vm.EditMessage = "输出路径为空";
            return null;
        }

        var snapshot = _vm.Segments.Select(s => new ClipSegment
        {
            SourcePath = s.SourcePath,
            StartSeconds = s.StartSeconds,
            EndSeconds = s.EndSeconds,
            Index = s.Index,
        }).ToList();

        var cts = new CancellationTokenSource();
        _exportCts = cts;
        LastMergeResult = null;
        _vm.IsExporting = true;
        _vm.ExportProgress = 0;
        _vm.ExportProgressText = "准备导出…";
        _vm.ExportStatusText = "";
        _vm.EditMessage = "";
        _vm.StatusText = "正在导出剪辑…";

        var progress = new Progress<EditProgress>(p =>
        {
            if (!_vm.IsExporting) return;
            _vm.ExportProgress = p.Fraction;
            string segText = p.SegmentCount > 1 ? $" · 片段 {p.SegmentIndex}/{p.SegmentCount}" : "";
            _vm.ExportProgressText = $"{p.Phase}{segText} {p.Fraction * 100:0}%";
            _vm.StatusText = $"正在导出：{p.Phase}{segText} {p.Fraction * 100:0}%";
        });

        try
        {
            var result = await EditService.ExportSegmentsAsync(
                _tools.FfmpegPath, _tools.FfprobePath, snapshot, outputPath, progress, cts.Token);
            LastMergeResult = result;
            _vm.ExportProgress = 1;
            string modeLabel = result.Lossless
                ? (result.Mode == "single-cut" ? "无损裁剪" : "无损合并")
                : "重编码合并";
            string detail = $"{modeLabel}完成：{result.SegmentCount} 段 · {result.DurationSeconds:0.00}s · {MediaProbe.FormatSize(result.SizeBytes)} · {result.ElapsedMs} ms · {result.OutputPath}";
            _vm.ExportStatusText = detail;
            _vm.StatusText = $"导出完成（{modeLabel}）：{result.OutputPath}";
            _vm.EditMessage = result.Lossless
                ? $"导出完成（{modeLabel}）：{result.Message}"
                : $"导出完成（{modeLabel}，非无损）：{result.Message}";
            DiagLog.Write($"edit export ok mode={result.Mode} lossless={result.Lossless} segments={result.SegmentCount} dur={result.DurationSeconds:0.000} size={result.SizeBytes} path={result.OutputPath} ms={result.ElapsedMs}");
            return result;
        }
        catch (OperationCanceledException)
        {
            DiagLog.Write("edit export canceled");
            _vm.ExportStatusText = "已取消导出";
            _vm.EditMessage = "已取消导出";
            _vm.StatusText = "已取消导出";
            return null;
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit export failed: " + ex);
            _vm.ExportStatusText = "导出失败：" + ex.Message;
            _vm.EditMessage = "导出失败：" + ex.Message;
            _vm.StatusText = "导出失败：" + ex.Message;
            return null;
        }
        finally
        {
            if (ReferenceEquals(_exportCts, cts)) _exportCts = null;
            cts.Dispose();
            _vm.IsExporting = false;
        }
    }

    public void CancelExport()
    {
        try { _exportCts?.Cancel(); } catch { /* 忽略 */ }
    }

    // ---------------------------------------------------------------- 系统播放器兜底

    /// <summary>「系统播放器打开原片」按钮：用 Shell 关联打开当前原片。</summary>
    public bool OpenCurrentInSystemPlayer()
    {
        var path = _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.EditMessage = "原片不存在，无法用系统播放器打开";
            return false;
        }
        LastSystemPlayerProcess = null;
        var err = SystemPlayer.Open(path, null, p => LastSystemPlayerProcess = p);
        if (err != null)
        {
            _vm.EditMessage = "系统播放器打开失败：" + err;
            _vm.StatusText = "系统播放器打开失败：" + err;
            return false;
        }
        string msg = $"已用系统默认播放器打开原片：{Path.GetFileName(path)}";
        _vm.EditMessage = msg;
        _vm.StatusText = msg;
        DiagLog.Write("edit open system player: " + path);
        return true;
    }

    /// <summary>
    /// libmpv 应用内播放失败时的兜底：用系统默认播放器打开原片。返回是否成功启动。
    /// launcher/started 仅在自测中注入以观察进程边界；pathOverride 便于自测缺失路径分支。
    /// </summary>
    public bool TrySystemFallback(string reason, Action<string>? launcher = null, Action<Process>? started = null, string? pathOverride = null)
    {
        var path = pathOverride ?? _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.StatusText = $"应用内播放失败（{reason}），未找到原片，无法用系统播放器兜底";
            return false;
        }
        var err = SystemPlayer.Open(path, launcher ?? SystemOpenLauncherOverride, started);
        if (err != null)
        {
            _vm.StatusText = $"应用内播放失败（{reason}），系统播放器兜底失败：{err}";
            DiagLog.Write($"system fallback failed: reason={reason} err={err}");
            return false;
        }
        _vm.StatusText = $"应用内播放失败（{reason}），已用系统默认播放器打开：{Path.GetFileName(path)}";
        DiagLog.Write($"system player fallback: reason={reason} path={path}");
        return true;
    }
}
