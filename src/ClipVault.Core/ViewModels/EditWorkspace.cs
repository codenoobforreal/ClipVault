using System.Globalization;
using ClipVault.Editing;
using ClipVault.Media;

namespace ClipVault.ViewModels;

/// <summary>剪辑工作台与界面之间的适配器接缝：当前播放头位置、导出路径选择与时间轴片段区间更新。</summary>
public interface IEditWorkspaceUi
{
    double? PlayheadSeconds { get; }
    Task<string?> PickExportPathAsync(string suggestedFileName);
    void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments);
}

/// <summary>
/// 剪辑工作台 module：持有剪辑规划（EditPlan）与剪辑台界面状态编排——
/// 裁剪点吸附与校验、片段增删/重排、导出取消与进度/文案。窗口只做绑定、选择器、面板切换与缩略图位图显示。
/// </summary>
public sealed class EditWorkspace
{
    private readonly MainViewModel _vm;
    private readonly IEditWorkspaceUi _ui;
    private readonly string _ffmpegPath;
    private readonly string _ffprobePath;
    private readonly EditPlan _plan = new();
    private bool _editing;
    private CancellationTokenSource? _exportCts;

    public EditWorkspace(MainViewModel vm, IEditWorkspaceUi ui, string ffmpegPath, string ffprobePath)
    {
        _vm = vm;
        _ui = ui;
        _ffmpegPath = ffmpegPath ?? "";
        _ffprobePath = ffprobePath ?? "";
    }

    public bool IsEditing => _editing;
    public EditPlan Plan => _plan;
    public MergeResult? LastMergeResult { get; private set; }

    public static bool TryParseSeconds(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimEnd('s', 'S', '秒').Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
               || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds);
    }

    private static string FormatEditSeconds(double seconds)
        => double.IsNaN(seconds) || seconds < 0 ? "0.000" : seconds.ToString("0.000", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- 进入 / 退出剪辑台

    /// <summary>开始剪辑会话：登记原片 / 时长 / 关键帧，清空片段并初始化默认裁剪点与界面状态。</summary>
    public void BeginSession(string originalPath, double duration, IReadOnlyList<double> keyframes)
    {
        _plan.Begin(originalPath, duration);
        _plan.SetKeyframes(keyframes);
        _editing = true;
        _vm.IsEditing = true;
        _vm.EditButtonLabel = "退出剪辑";
        _vm.ReportExportFeedback("");
        _vm.ExportProgressText = "";
        _vm.ExportProgress = 0;
        _vm.IsExporting = false;
        LastMergeResult = null;

        var kfs = _plan.Keyframes;
        double start = kfs.Count > 0 ? Math.Max(0, kfs[0]) : 0;
        double end = duration > 0 ? duration : kfs.Count > 0 ? kfs[^1] : 0;
        _vm.EditStartText = FormatEditSeconds(start);
        _vm.EditEndText = FormatEditSeconds(end);
        SyncSegments(null);
        _vm.ReportEditFeedback("用「起点/终点 = 播放头」吸附关键帧，再点击「添加片段」；多段按顺序裁剪并合并。");
    }

    /// <summary>渐进补齐过程中刷新规划使用的关键帧列表（补齐完成前界面按钮禁用，避免基于部分列表校验）。</summary>
    public void SetKeyframes(IReadOnlyList<double> keyframes)
    {
        if (!_editing) return;
        _plan.SetKeyframes(keyframes);
    }

    /// <summary>结束剪辑会话：取消导出、清空片段并恢复播放器时间轴状态。</summary>
    public void EndSession()
    {
        if (!_editing) return;
        CancelExport();
        _editing = false;
        _plan.End();
        _vm.IsEditing = false;
        _vm.EditButtonLabel = "剪辑";
        SyncSegments(null);
        _vm.ReportEditFeedback("");
        _vm.ReportExportFeedback("");
        _vm.ExportProgressText = "";
        _vm.ExportProgress = 0;
        _vm.IsExporting = false;
    }

    // ---------------------------------------------------------------- 裁剪点与片段

    /// <summary>起点 = 当前播放头位置，吸附到最近关键帧。</summary>
    public double? SetCutStartFromPlayhead()
    {
        if (!_editing || _ui.PlayheadSeconds is not double playhead || !_vm.HasFile)
        {
            _vm.ReportEditFeedback("请先进入剪辑台并打开原片");
            return null;
        }
        double raw = double.IsNaN(playhead) || playhead < 0 ? 0 : playhead;
        if (_plan.SnapStart(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法吸附起点");
            return null;
        }
        _vm.EditStartText = FormatEditSeconds(snap.Time);
        _vm.ReportEditFeedback(snap.Snapped
            ? $"起点已吸附到关键帧 {FormatEditSeconds(snap.Time)}s（播放头 {FormatEditSeconds(raw)}s，偏移 {snap.Distance:0.000}s）"
            : $"起点设为 {FormatEditSeconds(snap.Time)}s（已在关键帧上）");
        return snap.Time;
    }

    /// <summary>终点 = 当前播放头位置，吸附到最近关键帧或片尾。</summary>
    public double? SetCutEndFromPlayhead()
    {
        if (!_editing || _ui.PlayheadSeconds is not double playhead || !_vm.HasFile)
        {
            _vm.ReportEditFeedback("请先进入剪辑台并打开原片");
            return null;
        }
        double dur = _plan.Duration;
        double raw = Math.Clamp(playhead, 0, dur > 0 ? dur : 1e9);
        if (_plan.SnapEnd(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法吸附终点");
            return null;
        }
        _vm.EditEndText = FormatEditSeconds(snap.Time);
        bool isEof = dur > 0 && Math.Abs(snap.Time - dur) <= 1e-6;
        _vm.ReportEditFeedback(snap.Snapped
            ? $"终点已吸附到{(isEof ? "片尾" : "关键帧")} {FormatEditSeconds(snap.Time)}s（播放头 {FormatEditSeconds(raw)}s，偏移 {snap.Distance:0.000}s）"
            : $"终点设为 {FormatEditSeconds(snap.Time)}s（{(isEof ? "片尾" : "已在关键帧上")}）");
        return snap.Time;
    }

    /// <summary>按输入框中的起止秒数添加片段；裁剪点不在关键帧上时拒绝并在编辑提示中说明。</summary>
    public bool AddSegmentFromFields()
    {
        if (!_editing || _plan.OriginalPath == null)
        {
            _vm.ReportEditFeedback("请先进入剪辑台并打开原片");
            return false;
        }
        if (!TryParseSeconds(_vm.EditStartText, out var start) || !TryParseSeconds(_vm.EditEndText, out var end))
        {
            _vm.ReportEditFeedback("无法添加片段：起点和终点必须为数字秒数");
            return false;
        }
        if (!_plan.TryAddSegment(start, end, out var seg, out var error))
        {
            _vm.ReportEditFeedback("无法添加片段：" + error);
            return false;
        }
        SyncSegments(_plan.SegmentCount - 1);
        _vm.ReportEditFeedback($"已添加片段 {seg!.Index}：{seg.TimeRangeText}（{seg.DurationSeconds:0.00}s）", transient: true);
        return true;
    }

    public void RemoveSelectedSegment()
    {
        var sel = _vm.SelectedSegment;
        if (sel == null)
        {
            _vm.ReportEditFeedback("请先在片段列表中选择要移除的片段");
            return;
        }
        int idx = _vm.Segments.IndexOf(sel);
        if (idx < 0) return;
        _plan.RemoveAt(idx);
        int? newSel = _plan.SegmentCount == 0 ? null : Math.Min(idx, _plan.SegmentCount - 1);
        SyncSegments(newSel);
        _vm.ReportEditFeedback($"已移除片段（剩余 {_plan.SegmentCount} 段）", transient: true);
    }

    /// <summary>移除指定序号的片段（0 起始，自测用）。</summary>
    public bool RemoveSegmentAt(int index)
    {
        if (index < 0 || index >= _plan.SegmentCount) return false;
        _vm.SelectedSegment = _vm.Segments[index];
        RemoveSelectedSegment();
        return true;
    }

    public void ClearSegments()
    {
        _plan.Clear();
        SyncSegments(null);
        _vm.ReportEditFeedback("已清空片段列表", transient: true);
    }

    /// <summary>直接登记已准备的片段（多源合并等场景）；索引重排并同步界面。</summary>
    public void AddPlannedSegments(IEnumerable<ClipSegment> segments)
    {
        foreach (var s in segments) _plan.AddPlannedSegment(s);
        SyncSegments(_plan.SegmentCount > 0 ? _plan.SegmentCount - 1 : null);
    }

    private void SyncSegments(int? selectIndex)
    {
        _vm.Segments.Clear();
        foreach (var s in _plan.Segments) _vm.Segments.Add(s);
        _vm.SelectedSegment = selectIndex is int i && i >= 0 && i < _vm.Segments.Count ? _vm.Segments[i] : null;
        _vm.NotifySegmentsChanged();
        _vm.SegmentCountText = _plan.SegmentCount == 0
            ? "片段 0 个"
            : $"片段 {_plan.SegmentCount} 个 · 合计 {_plan.TotalDurationSeconds:0.00}s";
        _ui.UpdateTimelineSegments(_editing
            ? _plan.Segments.Select(s => new SegmentRange(s.StartSeconds, s.EndSeconds, s.Index)).ToList()
            : null);
    }

    // ---------------------------------------------------------------- 导出（无损裁剪 / 合并）

    /// <summary>「导出片段 / 合并…」按钮路径：选择输出路径（或自测注入）后导出。</summary>
    public async Task<MergeResult?> ExportWithPickerAsync()
    {
        if (!_editing) return null;
        if (_vm.IsExporting)
        {
            _vm.ReportEditFeedback("正在导出中，请等待完成或取消");
            return null;
        }
        if (!_plan.HasSegments)
        {
            _vm.ReportEditFeedback("没有可导出的片段，请先添加至少一个片段");
            return null;
        }
        string? path;
        try
        {
            string stem = _plan.OriginalPath != null ? Path.GetFileNameWithoutExtension(_plan.OriginalPath) : "ClipVault";
            string suffix = _plan.SegmentCount == 1 ? "_cut" : "_merged";
            string suggestedFileName = $"{stem}{suffix}_{DateTime.Now:yyyyMMdd-HHmmss}.mp4";
            path = await _ui.PickExportPathAsync(suggestedFileName);
        }
        catch (Exception ex)
        {
            _vm.ReportEditFeedback("选择输出文件失败：" + ex.Message);
            return null;
        }
        if (string.IsNullOrWhiteSpace(path)) return null;
        return await ExportToPathAsync(path!);
    }

    /// <summary>把当前片段列表导出到指定路径：单段无损裁剪，多段参数一致无损合并，参数不一致时拒绝并反馈差异。</summary>
    public async Task<MergeResult?> ExportToPathAsync(string outputPath, IMediaProcess? process = null)
    {
        if (!_editing || _plan.OriginalPath == null)
        {
            _vm.ReportEditFeedback("请先进入剪辑台并添加片段");
            return null;
        }
        if (_vm.IsExporting)
        {
            _vm.ReportEditFeedback("正在导出中，请等待完成或取消");
            return null;
        }
        if (!_plan.HasSegments)
        {
            _vm.ReportEditFeedback("没有可导出的片段，请先添加至少一个片段");
            return null;
        }
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            _vm.ReportEditFeedback("输出路径为空");
            return null;
        }

        var cts = new CancellationTokenSource();
        _exportCts = cts;
        LastMergeResult = null;
        _vm.IsExporting = true;
        _vm.ExportProgress = 0;
        _vm.ExportProgressText = "准备导出…";
        _vm.ReportExportFeedback("");
        _vm.ReportEditFeedback("");
        _vm.ReportStatus("正在导出剪辑…");

        var progress = new Progress<EditProgress>(p =>
        {
            if (!_vm.IsExporting) return;
            _vm.ExportProgress = p.Fraction;
            string segText = p.SegmentCount > 1 ? $" · 片段 {p.SegmentIndex}/{p.SegmentCount}" : "";
            _vm.ExportProgressText = $"{p.Phase}{segText} {p.Fraction * 100:0}%";
            _vm.ReportStatus($"正在导出：{p.Phase}{segText} {p.Fraction * 100:0}%");
        });

        try
        {
            var result = await _plan.ExportAsync(_ffmpegPath, _ffprobePath, outputPath, progress, process, cts.Token);
            LastMergeResult = result;
            _vm.ExportProgress = 1;
            string modeLabel = result.Mode == "single-cut" ? "无损裁剪" : "无损合并";
            string detail = $"{modeLabel}完成：{result.SegmentCount} 段 · {result.DurationSeconds:0.00}s · {MediaProbe.FormatSize(result.SizeBytes)} · {result.ElapsedMs} ms · {result.OutputPath}";
            _vm.ReportExportFeedback(detail);
            _vm.ReportStatus($"导出完成（{modeLabel}）：{result.OutputPath}");
            DiagLog.Write($"edit export ok mode={result.Mode} lossless={result.Lossless} segments={result.SegmentCount} dur={result.DurationSeconds:0.000} size={result.SizeBytes} path={result.OutputPath} ms={result.ElapsedMs}");
            return result;
        }
        catch (OperationCanceledException)
        {
            DiagLog.Write("edit export canceled");
            _vm.ReportExportFeedback("已取消导出");
            _vm.ReportStatus("已取消导出");
            return null;
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit export failed: " + ex);
            _vm.ReportExportFeedback("导出失败：" + ex.Message);
            _vm.ReportStatus("导出失败：" + ex.Message);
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
}
