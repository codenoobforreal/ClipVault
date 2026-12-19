using System.Globalization;
using ClipVault.Editing;
using ClipVault.Media;

namespace ClipVault.ViewModels;

/// <summary>剪辑工作台与界面之间的适配器接缝：当前播放头位置、导出路径选择与时间轴片段区间更新。</summary>
public interface IEditWorkspaceUi
{
    double? PlayheadSeconds { get; }
    Task<string?> PickExportPathAsync(string suggestedFileName);
    void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart);
}

/// <summary>
/// 剪辑工作台 module：持有剪辑规划（EditPlan）与剪辑台界面状态编排——
/// 进入剪辑即生成并选中「整片」默认片段；未选中时 I/O 新建片段（I 设待定起点、O 设终点并回到未选中，允许与已有片段重叠），
/// 选中时 I/O 调整该片段起止；起点必须早于终点；删除选中片段保留一级撤销；导出取消与进度/文案。
/// 窗口只做绑定、选择器、面板切换与缩略图位图显示。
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
    private double? _pendingStart;
    private ClipSegment? _defaultSegment;
    private bool _defaultTouched;
    private bool _syncingSegments;
    private DeletedSegment? _lastDeleted;

    private sealed record DeletedSegment(int Position, int GenerationIndex, string SourcePath, double StartSeconds, double EndSeconds);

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

    /// <summary>未选中片段时已按 I 设下、尚未按 O 敲定终点的待定起点。</summary>
    public double? PendingStart => _pendingStart;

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

    /// <summary>
    /// 开始剪辑会话：登记原片 / 时长 / 关键帧，清空片段并生成覆盖整片的默认片段（初始即选中），
    /// 取消选中后由 I/O 新建片段。
    /// </summary>
    public void BeginSession(string originalPath, double duration, IReadOnlyList<double> keyframes)
    {
        _plan.Begin(originalPath, duration);
        _plan.SetKeyframes(keyframes);
        _editing = true;
        _pendingStart = null;
        _lastDeleted = null;
        _defaultTouched = false;
        _vm.CanUndoDelete = false;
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
        _defaultSegment = null;
        int? selectIndex = null;
        if (end > start + 0.001)
        {
            _defaultSegment = new ClipSegment
            {
                SourcePath = originalPath,
                StartSeconds = start,
                EndSeconds = end,
            };
            if (!_plan.TryAddPlannedSegment(_defaultSegment, out string defaultError))
            {
                _defaultSegment = null;
                _vm.ReportEditFeedback("无法创建默认整片片段：" + defaultError, severity: EditFeedbackSeverity.Error);
            }
            else
            {
                selectIndex = 0;
            }
        }
        SyncSegments(selectIndex);
        if (_defaultSegment != null)
        {
            _vm.ReportEditFeedback("已默认选中整片片段（第 1 个片段）：按 I / O 调整起点 / 终点；按 Esc 取消选中后可用 I / O 新建片段。");
        }
    }

    /// <summary>
    /// 渐进补齐过程中刷新规划使用的关键帧列表（补齐完成前界面按钮禁用，避免基于部分列表校验）。
    /// 补齐完成时若默认片段未被改动且首关键帧晚于 0，则把默认起点对齐到首关键帧。
    /// </summary>
    public void SetKeyframes(IReadOnlyList<double> keyframes, bool complete = false)
    {
        if (!_editing) return;
        _plan.SetKeyframes(keyframes);
        if (!complete || _defaultTouched || _defaultSegment == null || keyframes.Count == 0) return;
        double first = keyframes[0];
        var segs = _plan.Segments;
        if (segs.Count == 0 || !ReferenceEquals(segs[0], _defaultSegment)) return;
        if (first <= 0.001 || _defaultSegment.StartSeconds >= first - KeyframeSnap.AlignToleranceSeconds) return;
        double repaired = Math.Min(first, _defaultSegment.EndSeconds - 0.001);
        if (repaired <= _defaultSegment.StartSeconds) return;
        _defaultSegment.StartSeconds = repaired;
        int? select = ReferenceEquals(_vm.SelectedSegment, _defaultSegment) ? 0 : null;
        SyncSegments(select);
    }

    /// <summary>结束剪辑会话：取消导出、清空片段并恢复播放器时间轴状态。</summary>
    public void EndSession()
    {
        if (!_editing) return;
        CancelExport();
        _editing = false;
        _plan.End();
        _pendingStart = null;
        _defaultSegment = null;
        _lastDeleted = null;
        _defaultTouched = false;
        _vm.SelectedSegment = null;
        _vm.CanUndoDelete = false;
        _vm.IsEditing = false;
        _vm.EditButtonLabel = "剪辑";
        _vm.EditModeText = "";
        SyncSegments(null);
        _vm.ReportEditFeedback("");
        _vm.ReportExportFeedback("");
        _vm.ExportProgressText = "";
        _vm.ExportProgress = 0;
        _vm.IsExporting = false;
    }

    // ---------------------------------------------------------------- 起止点（I / O）与选中

    /// <summary>
    /// 「设为起点」（I）：播放头在选中片段内（含边界）→ 调整该片段起点；在片段外或无选中 → 取消选中并进入新片段待定起点。
    /// 起点必须早于终点（严格小于），非法改点被拒绝并保留原值。
    /// 界面「设为起点」按钮走 <see cref="SetStartForSelectedSegment"/>，始终调整选中片段。
    /// </summary>
    public double? SetStartFromPlayhead()
    {
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapStart(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法吸附起点", severity: EditFeedbackSeverity.Error);
            return null;
        }
        var selected = _vm.SelectedSegment;
        if (selected != null && raw >= selected.StartSeconds - 0.0005 && raw <= selected.EndSeconds + 0.0005)
        {
            return ApplyStart(selected, snap, raw);
        }
        return BeginNewSegment(snap, raw);
    }

    /// <summary>界面按钮「设为起点」：强制调整选中片段起点，播放头在片段外也可向左扩展。</summary>
    public double? SetStartForSelectedSegment()
    {
        var selected = _vm.SelectedSegment;
        if (selected == null)
        {
            _vm.ReportEditFeedback("请先点选片段，再用「设为起点」调整", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapStart(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法吸附起点", severity: EditFeedbackSeverity.Error);
            return null;
        }
        return ApplyStart(selected, snap, raw);
    }

    /// <summary>「新片段」按钮：取消选中并以播放头为待定起点，随后按 O 提交。</summary>
    public double? StartNewSegmentFromPlayhead()
    {
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapStart(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法吸附起点", severity: EditFeedbackSeverity.Error);
            return null;
        }
        return BeginNewSegment(snap, raw);
    }

    private double? ApplyStart(ClipSegment selected, SnapResult snap, double raw)
    {
        int idx = IndexOf(selected);
        if (idx < 0) return null;
        if (snap.Time >= selected.EndSeconds - 0.0005)
        {
            _vm.ReportEditFeedback(
                $"无法调整{SegmentLabel(selected)}起点：起点 {FormatEditSeconds(snap.Time)}s 不能晚于或等于终点 {FormatEditSeconds(selected.EndSeconds)}s，已保留原起点",
                severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (!_plan.TryUpdateSegment(idx, snap.Time, selected.EndSeconds, out string error))
        {
            _vm.ReportEditFeedback($"无法调整{SegmentLabel(selected)}起点：{error}", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        InvalidateUndo();
        if (ReferenceEquals(selected, _defaultSegment)) _defaultTouched = true;
        SyncSegments(idx);
        _vm.ReportEditFeedback($"{SegmentLabel(selected)}起点已设为 {FormatEditSeconds(snap.Time)}s{SnapNote(snap, raw)}", transient: true, severity: EditFeedbackSeverity.Success);
        return snap.Time;
    }

    private double? BeginNewSegment(SnapResult snap, double raw)
    {
        _pendingStart = snap.Time;
        InvalidateUndo();
        SyncSegments(null);
        _vm.ReportEditFeedback(
            $"新片段起点已设为 {FormatEditSeconds(snap.Time)}s{SnapNote(snap, raw)}；在播放头按 O 设终点完成添加（Esc 取消）",
            severity: EditFeedbackSeverity.Info);
        return snap.Time;
    }

    /// <summary>
    /// 「设为终点」：选中片段时把该片段终点吸附到当前播放头（关键帧或片尾）；未选中时敲定待定片段的终点，
    /// 添加成功（追加到列表末尾，允许与已有片段重叠）后回到未选中状态。
    /// </summary>
    public double? SetEndFromPlayhead()
    {
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapEnd(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法吸附终点", severity: EditFeedbackSeverity.Error);
            return null;
        }
        bool isEof = _plan.Duration > 0 && Math.Abs(snap.Time - _plan.Duration) <= 1e-6;
        string snapNote = SnapNote(snap, raw);
        string eofNote = isEof ? "（片尾）" : "";
        var selected = _vm.SelectedSegment;
        if (selected != null)
        {
            int idx = IndexOf(selected);
            if (idx < 0) return null;
            if (snap.Time <= selected.StartSeconds + 0.0005)
            {
                _vm.ReportEditFeedback(
                    $"无法调整{SegmentLabel(selected)}终点：终点 {FormatEditSeconds(snap.Time)}s 必须晚于起点 {FormatEditSeconds(selected.StartSeconds)}s，已保留原终点",
                    severity: EditFeedbackSeverity.Warning);
                return null;
            }
            if (!_plan.TryUpdateSegment(idx, selected.StartSeconds, snap.Time, out string error))
            {
                _vm.ReportEditFeedback($"无法调整{SegmentLabel(selected)}终点：{error}", severity: EditFeedbackSeverity.Warning);
                return null;
            }
            InvalidateUndo();
            if (ReferenceEquals(selected, _defaultSegment)) _defaultTouched = true;
            SyncSegments(idx);
            _vm.ReportEditFeedback($"{SegmentLabel(selected)}终点已设为 {FormatEditSeconds(snap.Time)}s{eofNote}{snapNote}", transient: true, severity: EditFeedbackSeverity.Success);
            return snap.Time;
        }

        if (_pendingStart is not double pending)
        {
            _vm.ReportEditFeedback("当前未选中片段：请先按 I 在播放头设置新片段起点，再按 O 设终点", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (snap.Time <= pending + 0.0005)
        {
            _vm.ReportEditFeedback(
                $"无法添加片段：终点 {FormatEditSeconds(snap.Time)}s 必须晚于起点 {FormatEditSeconds(pending)}s；已保留待定起点，可移动播放头后重按 O",
                severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (!_plan.TryAddSegment(pending, snap.Time, out var seg, out string addError))
        {
            _vm.ReportEditFeedback("无法添加片段：" + addError, severity: EditFeedbackSeverity.Warning);
            return null;
        }
        _pendingStart = null;
        InvalidateUndo();
        int addedIndex = IndexOf(seg!);
        SyncSegments(addedIndex >= 0 ? addedIndex : null);
        _vm.ReportEditFeedback(
            $"已添加{SegmentLabel(seg!)}：{seg!.TimeRangeText}（{seg.DurationSeconds:0.00}s）{eofNote}；当前已选中，按 I/O 调整，Esc 后按 I 新建下一段",
            transient: true, severity: EditFeedbackSeverity.Success);
        return snap.Time;
    }

    /// <summary>选中片段（点击列表卡片或时间轴色块）；传 null 仅清除选中，不影响待定起点。</summary>
    public void SelectSegment(ClipSegment? segment)
    {
        if (!_editing) return;
        if (segment == null)
        {
            if (_vm.SelectedSegment == null) return;
            SyncSegments(null);
            return;
        }
        int idx = IndexOf(segment);
        if (idx < 0) return;
        _pendingStart = null;
        SyncSegments(idx);
    }

    /// <summary>Esc：清除选中并取消待定起点；没有任何可清除状态时返回 false。</summary>
    public bool ClearSelection()
    {
        if (!_editing) return false;
        bool hadSelected = _vm.SelectedSegment != null;
        bool hadPending = _pendingStart != null;
        if (!hadSelected && !hadPending) return false;
        _pendingStart = null;
        SyncSegments(null);
        _vm.ReportEditFeedback(
            hadSelected ? "已取消选中：现在按 I / O 将新建片段" : "已取消待定起点",
            transient: true, severity: EditFeedbackSeverity.Info);
        return true;
    }

    // ---------------------------------------------------------------- 片段删除与撤销

    /// <summary>删除选中片段（Delete 键 / 卡片垃圾桶 / 面板按钮）：回到未选中并保留一级撤销。</summary>
    public bool RemoveSelectedSegment()
    {
        var sel = _vm.SelectedSegment;
        if (sel == null)
        {
            _vm.ReportEditFeedback("请先选中要删除的片段（点击列表卡片或时间轴色块）", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        int idx = IndexOf(sel);
        if (idx < 0) return false;
        int position = sel.Index;
        var deleted = new DeletedSegment(idx, sel.GenerationIndex, sel.SourcePath, sel.StartSeconds, sel.EndSeconds);
        _plan.RemoveAt(idx);
        _pendingStart = null;
        _lastDeleted = deleted;
        _vm.CanUndoDelete = true;
        if (ReferenceEquals(sel, _defaultSegment)) _defaultSegment = null;
        SyncSegments(null);
        _vm.ReportEditFeedback(
            $"已删除第 {deleted.GenerationIndex} 个片段（原位置 {position}，{FormatEditSeconds(deleted.StartSeconds)}s → {FormatEditSeconds(deleted.EndSeconds)}s），剩余 {_plan.SegmentCount} 段；可撤销",
            severity: EditFeedbackSeverity.Success);
        return true;
    }

    /// <summary>撤销上一次删除：按原位置插回并恢复原生成序号与选中态。</summary>
    public bool UndoDelete()
    {
        if (!_editing || _lastDeleted is not DeletedSegment d)
        {
            _vm.ReportEditFeedback("没有可撤销的删除", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        var seg = new ClipSegment
        {
            SourcePath = d.SourcePath,
            StartSeconds = d.StartSeconds,
            EndSeconds = d.EndSeconds,
            GenerationIndex = d.GenerationIndex,
        };
        _plan.InsertAt(d.Position, seg);
        _pendingStart = null;
        _lastDeleted = null;
        _vm.CanUndoDelete = false;
        int restored = IndexOf(seg);
        SyncSegments(restored);
        _vm.ReportEditFeedback(
            $"已撤销删除：恢复{SegmentLabel(seg)}（{seg.TimeRangeText}）",
            transient: true, severity: EditFeedbackSeverity.Success);
        return true;
    }

    /// <summary>移除指定序号的片段（0 起始，自测用）。</summary>
    public bool RemoveSegmentAt(int index)
    {
        if (index < 0 || index >= _plan.SegmentCount) return false;
        SyncSegments(index);
        return RemoveSelectedSegment();
    }

    // ---------------------------------------------------------------- 拖拽排序 / 按开始时间重排 / 光标处分割

    /// <summary>拖拽重排：把 fromIndex 位置的片段移到 toIndex 位置（0 起始最终位置）；生成序号不变，排列序号重算，选中按身份保留。</summary>
    public bool MoveSegmentAt(int fromIndex, int toIndex)
    {
        if (!_editing) return false;
        if (fromIndex < 0 || fromIndex >= _plan.SegmentCount || toIndex < 0 || toIndex >= _plan.SegmentCount)
        {
            return false;
        }
        if (fromIndex == toIndex) return false;
        var moved = _plan.Segments[fromIndex];
        if (!_plan.MoveSegment(fromIndex, toIndex)) return false;
        _pendingStart = null;
        InvalidateUndo();
        var selected = _vm.SelectedSegment;
        int? selectAfter = selected != null ? IndexOf(selected) : null;
        SyncSegments(selectAfter);
        _vm.ReportEditFeedback(
            $"已将第 {moved.GenerationIndex} 个片段拖到位置 {moved.Index}",
            transient: true, severity: EditFeedbackSeverity.Success);
        return true;
    }

    /// <summary>按片段身份拖拽到目标位置（0 起始最终位置）；找不到片段或位置未变化返回 false。</summary>
    public bool MoveSegment(ClipSegment segment, int toIndex)
    {
        int from = IndexOf(segment);
        return from >= 0 && MoveSegmentAt(from, toIndex);
    }

    /// <summary>按片段在原片上的开始时间升序重排（相同开始时间按生成序号升序）；选中按身份保留，排列序号重算。</summary>
    public bool SortSegmentsByStartTime()
    {
        if (!_editing) return false;
        if (_plan.SegmentCount == 0)
        {
            _vm.ReportEditFeedback("没有可重排的片段", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        var selected = _vm.SelectedSegment;
        bool changed = _plan.SortByStartTime();
        _pendingStart = null;
        InvalidateUndo();
        int? selectAfter = selected != null ? IndexOf(selected) : null;
        SyncSegments(selectAfter);
        _vm.ReportEditFeedback(
            changed
                ? $"已按开始时间重排：共 {_plan.SegmentCount} 个片段"
                : $"已按开始时间重排：顺序未变化（共 {_plan.SegmentCount} 个片段）",
            transient: true, severity: EditFeedbackSeverity.Success);
        return true;
    }

    /// <summary>
    /// 在光标（播放头）处分割片段：吸附到最近关键帧，优先当前选中且包含光标的片段，否则取排列最靠前的包含片段；
    /// 前半段保留原生成序号与选中态，后半段取新生成序号紧随其后，其后片段排列序号顺延。
    /// 播放头不在任何片段内部、分割点与边界重合或未落在关键帧上时拒绝并提示，不修改片段。
    /// </summary>
    public ClipSegment? SplitAtPlayhead()
    {
        if (!_editing || _plan.OriginalPath == null || !_vm.HasFile)
        {
            _vm.ReportEditFeedback("请先进入剪辑台并打开原片", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (_plan.SegmentCount == 0)
        {
            _vm.ReportEditFeedback("没有可分割的片段，请先添加片段", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapStart(raw) is not SnapResult snap)
        {
            _vm.ReportEditFeedback("未取得关键帧列表，无法分割片段", severity: EditFeedbackSeverity.Error);
            return null;
        }
        string snapNote = SnapNote(snap, raw);
        bool Contains(ClipSegment s)
            => snap.Time > s.StartSeconds + 0.001 - 1e-9 && snap.Time < s.EndSeconds - 0.001 + 1e-9;

        var selected = _vm.SelectedSegment;
        ClipSegment? target = null;
        int targetIdx = -1;
        if (selected != null && Contains(selected))
        {
            target = selected;
            targetIdx = IndexOf(selected);
        }
        else
        {
            for (int i = 0; i < _plan.SegmentCount; i++)
            {
                if (!Contains(_plan.Segments[i])) continue;
                target = _plan.Segments[i];
                targetIdx = i;
                break;
            }
        }
        if (target == null || targetIdx < 0)
        {
            bool boundary = _plan.Segments.Any(s =>
                Math.Abs(snap.Time - s.StartSeconds) <= 0.001 || Math.Abs(snap.Time - s.EndSeconds) <= 0.001);
            string message = boundary
                ? $"无法分割：分割点 {FormatEditSeconds(snap.Time)}s 与片段边界重合，请把播放头移到片段内部{snapNote}"
                : $"无法分割：播放头 {FormatEditSeconds(raw)}s（吸附 {FormatEditSeconds(snap.Time)}s）不在任何片段内部{snapNote}";
            _vm.ReportEditFeedback(message, severity: EditFeedbackSeverity.Warning);
            return null;
        }

        int oldGen = target.GenerationIndex;
        bool targetWasSelected = ReferenceEquals(selected, target);
        if (!_plan.TrySplitSegment(targetIdx, snap.Time, out ClipSegment? newSeg, out string error) || newSeg == null)
        {
            _vm.ReportEditFeedback("无法分割：" + error, severity: EditFeedbackSeverity.Warning);
            return null;
        }
        _pendingStart = null;
        InvalidateUndo();
        if (ReferenceEquals(target, _defaultSegment)) _defaultTouched = true;
        var selectedAfter = targetWasSelected ? target : selected;
        int? selectAfter = selectedAfter != null ? IndexOf(selectedAfter) : null;
        SyncSegments(selectAfter);
        _vm.ReportEditFeedback(
            $"已将{SegmentLabel(target)}在 {FormatEditSeconds(snap.Time)}s 分割为第 {oldGen} 个片段（位置 {target.Index}）与第 {newSeg.GenerationIndex} 个片段（位置 {newSeg.Index}）{snapNote}",
            transient: true, severity: EditFeedbackSeverity.Success);
        return newSeg;
    }

    public void ClearSegments()
    {
        _plan.Clear();
        _pendingStart = null;
        _defaultSegment = null;
        _defaultTouched = false;
        InvalidateUndo();
        SyncSegments(null);
        _vm.ReportEditFeedback("已清空片段列表", transient: true, severity: EditFeedbackSeverity.Info);
    }

    /// <summary>直接登记已准备的片段（多源合并等场景），逐个分配生成序号；索引重排并同步界面。</summary>
    public void AddPlannedSegments(IEnumerable<ClipSegment> segments)
    {
        _pendingStart = null;
        _defaultSegment = null;
        InvalidateUndo();
        string failure = "";
        foreach (var s in segments)
        {
            if (!_plan.TryAddPlannedSegment(s, out string error))
            {
                failure = error;
                break;
            }
        }
        if (failure.Length > 0)
        {
            _vm.ReportEditFeedback("无法添加片段：" + failure, severity: EditFeedbackSeverity.Warning);
        }
        SyncSegments(_plan.SegmentCount > 0 ? _plan.SegmentCount - 1 : null);
    }

    private void InvalidateUndo()
    {
        _lastDeleted = null;
        _vm.CanUndoDelete = false;
    }

    private int IndexOf(ClipSegment segment)
    {
        for (int i = 0; i < _plan.SegmentCount; i++)
        {
            if (ReferenceEquals(_plan.Segments[i], segment)) return i;
        }
        if (_vm.SelectedSegment == segment)
        {
            _vm.SelectedSegment = null;
        }
        return -1;
    }

    private bool TryGetPlayhead(out double raw)
    {
        raw = 0;
        if (!_editing || _plan.OriginalPath == null || !_vm.HasFile)
        {
            _vm.ReportEditFeedback("请先进入剪辑台并打开原片", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        if (!_vm.KeyframesReady)
        {
            _vm.ReportEditFeedback("关键帧仍在补齐中，稍候再调整、分割片段或按 I / O 设置裁剪点", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        if (_ui.PlayheadSeconds is not double p || double.IsNaN(p))
        {
            _vm.ReportEditFeedback("当前没有可用的播放头位置", severity: EditFeedbackSeverity.Warning);
            return false;
        }
        raw = p < 0 ? 0 : p;
        return true;
    }

    private static string SnapNote(SnapResult snap, double raw)
        => snap.Snapped
            ? $"（播放头 {FormatEditSeconds(raw)}s，偏移 {snap.Distance:0.000}s，已吸附）"
            : "（已在关键帧上）";

    /// <summary>片段文案：生成序号 + 当前排列位置，避免重排/分割后只报位置造成歧义。</summary>
    private static string SegmentLabel(ClipSegment seg)
        => $"第 {seg.GenerationIndex} 个片段（位置 {seg.Index}）";

    private void SyncSegments(int? selectIndex)
    {
        // 重建绑定集合时会同步触发列表控件的选中变更事件并回调 SelectSegment；
        // 重建期间忽略重入，避免在集合修改中途再次修改集合（WinUI 会抛灾难性故障）。
        if (_syncingSegments) return;
        _syncingSegments = true;
        try
        {
            int? effectiveSelect = selectIndex is int candidate && candidate >= 0 && candidate < _plan.SegmentCount ? candidate : null;
            _vm.Segments.Clear();
            for (int idx = 0; idx < _plan.SegmentCount; idx++)
            {
                var s = _plan.Segments[idx];
                s.IsSelected = effectiveSelect == idx;
                _vm.Segments.Add(s);
            }
            _vm.SelectedSegment = effectiveSelect is int si ? _vm.Segments[si] : null;
            _vm.NotifySegmentsChanged();
            _vm.SegmentCountText = _plan.SegmentCount == 0
                ? "片段 0 个"
                : $"片段 {_plan.SegmentCount} 个 · 合计 {_plan.TotalDurationSeconds:0.00}s";
            var sel = _vm.SelectedSegment;
            if (!_editing)
            {
                _vm.EditStartText = "—";
                _vm.EditEndText = "—";
                _vm.EditModeText = "";
            }
            else if (sel != null)
            {
                _vm.EditStartText = FormatEditSeconds(sel.StartSeconds);
                _vm.EditEndText = FormatEditSeconds(sel.EndSeconds);
                _vm.EditModeText = $"已选中{SegmentLabel(sel)} · 按 I / O 调整起点 / 终点，S 在光标处分割";
            }
            else if (_pendingStart is double pending)
            {
                _vm.EditStartText = FormatEditSeconds(pending);
                _vm.EditEndText = "待定";
                _vm.EditModeText = $"待定起点 {FormatEditSeconds(pending)}s · 按 O 设终点完成片段，Esc 取消";
            }
            else
            {
                _vm.EditStartText = "—";
                _vm.EditEndText = "—";
                _vm.EditModeText = "未选中片段 · 在播放头按 I 设起点、O 设终点新建片段";
            }
            _ui.UpdateTimelineSegments(_editing
                ? _plan.Segments.Select(s => new SegmentRange(s.StartSeconds, s.EndSeconds, s.Index, ReferenceEquals(s, sel))).ToList()
                : null, _editing ? _pendingStart : null);
        }
        finally
        {
            _syncingSegments = false;
        }
    }

    // ---------------------------------------------------------------- 导出（无损裁剪 / 合并）

    /// <summary>「导出片段 / 合并…」按钮路径：选择输出路径（或自测注入）后导出。</summary>
    public async Task<MergeResult?> ExportWithPickerAsync()
    {
        if (!_editing) return null;
        if (_vm.IsExporting)
        {
            _vm.ReportEditFeedback("正在导出中，请等待完成或取消", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (!_plan.HasSegments)
        {
            _vm.ReportEditFeedback("没有可导出的片段，请先按 I / O 添加至少一个片段", severity: EditFeedbackSeverity.Warning);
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
            _vm.ReportEditFeedback("选择输出文件失败：" + ex.Message, severity: EditFeedbackSeverity.Error);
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
            _vm.ReportEditFeedback("请先进入剪辑台并添加片段", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (_vm.IsExporting)
        {
            _vm.ReportEditFeedback("正在导出中，请等待完成或取消", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (!_plan.HasSegments)
        {
            _vm.ReportEditFeedback("没有可导出的片段，请先按 I / O 添加至少一个片段", severity: EditFeedbackSeverity.Warning);
            return null;
        }
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            _vm.ReportEditFeedback("输出路径为空", severity: EditFeedbackSeverity.Warning);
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
