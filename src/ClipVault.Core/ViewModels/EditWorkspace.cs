using System.Globalization;
using ClipVault.Editing;
using ClipVault.Media;

namespace ClipVault.ViewModels;

public interface IEditWorkspaceUi
{
    double? PlayheadSeconds { get; }
    Task<string?> PickExportPathAsync(string suggestedFileName, string extension);
    void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart);
}

/// <summary>剪辑工作台 module：选中片段时 I/O 只调整该片段起止，未选中时 I/O 新建片段；所有片段变更进入上限 100 步的快照撤销/重做栈。</summary>
public sealed class EditWorkspace
{
    public const int MaxUndoSteps = 100;
    private readonly MainViewModel _vm;
    private readonly IEditWorkspaceUi _ui;
    private readonly string _ffmpegPath, _ffprobePath;
    private readonly EditPlan _plan = new();
    private readonly List<HistoryEntry> _undo = new(), _redo = new();
    private readonly bool _persistProject;
    private readonly string _projectsDirectory;
    private bool _editing, _defaultTouched, _syncingSegments, _hasUnexportedChanges;
    private int _projectSaveGen;
    private CancellationTokenSource? _exportCts;
    private double? _pendingStart;
    private ClipSegment? _defaultSegment;

    private sealed record SegmentSnapshot(
        IReadOnlyList<ClipSegment> Segments, int? SelectedGeneration, double? PendingStart, int? DefaultGeneration, bool DefaultTouched);
    private sealed record HistoryEntry(string Description, SegmentSnapshot State);

    public EditWorkspace(MainViewModel vm, IEditWorkspaceUi ui, string ffmpegPath, string ffprobePath, bool persistProject = false, string projectsDirectory = "")
        => (_vm, _ui, _ffmpegPath, _ffprobePath, _persistProject, _projectsDirectory) = (vm, ui, ffmpegPath ?? "", ffprobePath ?? "", persistProject, projectsDirectory ?? "");

    public bool IsEditing => _editing;
    /// <summary>自上次成功导出以来是否有未导出的片段变更（用于关闭确认与新文件询问）。</summary>
    public bool HasUnexportedChanges => _hasUnexportedChanges;
    public EditPlan Plan => _plan;
    public MergeResult? LastMergeResult { get; private set; }
    /// <summary>未选中片段时已按 I 设下、尚未按 O 敲定终点的待定起点。</summary>
    public double? PendingStart => _pendingStart;
    public int UndoDepth => _undo.Count;
    public int RedoDepth => _redo.Count;

    public static bool TryParseSeconds(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string s = text.Trim().TrimEnd('s', 'S', '秒').Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
            || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds);
    }

    private static string FormatEditSeconds(double seconds)
        => double.IsNaN(seconds) || seconds < 0 ? "0.000" : seconds.ToString("0.000", CultureInfo.InvariantCulture);

    private void Feedback(string message, EditFeedbackSeverity severity = EditFeedbackSeverity.Warning, bool transient = false)
        => _vm.ReportEditFeedback(message, transient: transient, severity: severity);
    private double? Fail(string message, EditFeedbackSeverity severity = EditFeedbackSeverity.Warning)
    {
        Feedback(message, severity);
        return null;
    }
    private bool Reject(string message)
    {
        Feedback(message);
        return false;
    }
    private T? Fail<T>(string message, EditFeedbackSeverity severity = EditFeedbackSeverity.Warning) where T : class
    {
        Feedback(message, severity);
        return null;
    }
    private void ResetExportUi()
    {
        _vm.ReportExportFeedback("");
        (_vm.ExportProgressText, _vm.ExportProgress, _vm.IsExporting) = ("", 0, false);
    }

    public void BeginSession(string originalPath, double duration, IReadOnlyList<double> keyframes)
    {
        _plan.Begin(originalPath, duration);
        _plan.SetKeyframes(keyframes);
        (_editing, _pendingStart, _defaultTouched, _hasUnexportedChanges) = (true, null, false, false);
        _projectSaveGen++;
        _undo.Clear();
        _redo.Clear();
        UpdateHistoryUi();
        (_vm.IsEditing, _vm.EditButtonLabel) = (true, "退出剪辑");
        ResetExportUi();
        LastMergeResult = null;
        bool restored = false;
        string loadWarning = "";
        if (_persistProject)
        {
            var load = EditProjectStore.Load(originalPath, _projectsDirectory);
            if (load.Status == ProjectLoadStatus.Loaded && load.Project is { Segments.Count: > 0 } project)
                restored = _plan.TryRestoreSessionSegments(project.Segments, project.GenerationHighWater);
            if (restored)
            {
                _defaultSegment = null;
                _defaultTouched = true;
                _hasUnexportedChanges = true;
                SyncSegments(null);
                Feedback($"已从项目文件恢复 {_plan.SegmentCount} 个片段（来源：{Path.GetFileName(originalPath)}）", EditFeedbackSeverity.Info);
                return;
            }
            if (load.Status is ProjectLoadStatus.Mismatch or ProjectLoadStatus.UnsupportedVersion or ProjectLoadStatus.Invalid)
                loadWarning = load.Message;
        }
        var kfs = _plan.Keyframes;
        double start = kfs.Count > 0 ? Math.Max(0, kfs[0]) : 0;
        double end = duration > 0 ? duration : kfs.Count > 0 ? kfs[^1] : 0;
        _defaultSegment = null;
        int? selectIndex = null;
        if (end > start + 0.001)
        {
            _defaultSegment = new ClipSegment { SourcePath = originalPath, StartSeconds = start, EndSeconds = end };
            if (!_plan.TryAddPlannedSegment(_defaultSegment, out string defaultError))
            {
                _defaultSegment = null;
                Feedback("无法创建默认整片片段：" + defaultError, EditFeedbackSeverity.Error);
            }
            else selectIndex = 0;
        }
        SyncSegments(selectIndex);
        if (loadWarning.Length > 0)
            Feedback(_defaultSegment != null ? loadWarning + "；已回退为默认整片片段" : loadWarning, EditFeedbackSeverity.Warning);
        else if (_defaultSegment != null)
            Feedback("已默认选中整片片段（第 1 个片段）：按 I / O 只调整该片段起止；按 Esc 取消选中后可用 I / O 新建片段。", EditFeedbackSeverity.Info);
    }

    public void SetKeyframes(IReadOnlyList<double> keyframes, bool complete = false)
    {
        if (!_editing) return;
        _plan.SetKeyframes(keyframes);
        if (!complete || _defaultTouched || _defaultSegment == null || keyframes.Count == 0) return;
        double first = keyframes[0];
        if (_plan.SegmentCount == 0 || !ReferenceEquals(_plan.Segments[0], _defaultSegment)) return;
        if (first <= 0.001 || _defaultSegment.StartSeconds >= first - KeyframeIndex.AlignToleranceSeconds) return;
        double repaired = Math.Min(first, _defaultSegment.EndSeconds - 0.001);
        if (repaired <= _defaultSegment.StartSeconds) return;
        _defaultSegment.StartSeconds = repaired;
        SyncSegments(ReferenceEquals(_vm.SelectedSegment, _defaultSegment) ? 0 : null);
    }

    public void EndSession()
    {
        if (!_editing) return;
        CancelExport();
        FlushProjectSave();
        (_editing, _pendingStart, _defaultSegment, _defaultTouched) = (false, null, null, false);
        _plan.End();
        _undo.Clear();
        _redo.Clear();
        _vm.SelectedSegment = null;
        UpdateHistoryUi();
        (_vm.IsEditing, _vm.EditButtonLabel, _vm.EditModeText) = (false, "剪辑", "");
        SyncSegments(null);
        Feedback("", EditFeedbackSeverity.Info);
        ResetExportUi();
    }

    /// <summary>「设为起点」（I）：选中片段时始终调整该片段起点；未选中时进入新片段待定起点。起点必须严格早于终点。</summary>
    public double? SetStartFromPlayhead()
    {
        if (!TryGetPlayhead(out double raw) || TrySnapStart(raw) is not SnapResult snap) return null;
        var selected = _vm.SelectedSegment;
        return selected != null ? ApplyEndpoint(selected, snap, raw, isEnd: false) : BeginNewSegment(snap, raw);
    }

    public double? SetStartForSelectedSegment()
    {
        var selected = _vm.SelectedSegment;
        if (selected == null) return Fail("请先点选片段，再用「设为起点」调整");
        if (!TryGetPlayhead(out double raw) || TrySnapStart(raw) is not SnapResult snap) return null;
        return ApplyEndpoint(selected, snap, raw, isEnd: false);
    }

    public double? StartNewSegmentFromPlayhead()
    {
        if (!TryGetPlayhead(out double raw) || TrySnapStart(raw) is not SnapResult snap) return null;
        return BeginNewSegment(snap, raw);
    }

    private SnapResult? TrySnapStart(double raw)
    {
        if (_plan.SnapStart(raw) is SnapResult snap) return snap;
        Feedback("未取得关键帧列表，无法吸附起点", EditFeedbackSeverity.Error);
        return null;
    }

    private double? ApplyEndpoint(ClipSegment selected, SnapResult snap, double raw, bool isEnd)
    {
        int idx = IndexOf(selected);
        if (idx < 0) return null;
        string label = SegmentLabel(selected);
        string endpoint = isEnd ? "终点" : "起点";
        string eofNote = isEnd && _plan.Duration > 0 && Math.Abs(snap.Time - _plan.Duration) <= 1e-6 ? "（片尾）" : "";
        if (isEnd ? snap.Time <= selected.StartSeconds + 0.0005 : snap.Time >= selected.EndSeconds - 0.0005)
            return Fail(isEnd
                ? $"无法调整{label}终点：终点 {FormatEditSeconds(snap.Time)}s 必须晚于起点 {FormatEditSeconds(selected.StartSeconds)}s，已保留原终点"
                : $"无法调整{label}起点：起点 {FormatEditSeconds(snap.Time)}s 不能晚于或等于终点 {FormatEditSeconds(selected.EndSeconds)}s，已保留原起点");
        if (Math.Abs((isEnd ? selected.EndSeconds : selected.StartSeconds) - snap.Time) < 1e-9)
        {
            Feedback(isEnd
                ? $"{label}终点未变化：已在 {FormatEditSeconds(snap.Time)}s{eofNote}"
                : $"{label}起点未变化：已在 {FormatEditSeconds(snap.Time)}s", EditFeedbackSeverity.Info, transient: true);
            return snap.Time;
        }
        var before = CaptureSnapshot();
        double start = isEnd ? selected.StartSeconds : snap.Time, end = isEnd ? snap.Time : selected.EndSeconds;
        if (!_plan.TryUpdateSegment(idx, start, end, out string error)) return Fail($"无法调整{label}{endpoint}：{error}");
        PushUndo($"调整第 {selected.GenerationIndex} 个片段{endpoint}", before);
        if (ReferenceEquals(selected, _defaultSegment)) _defaultTouched = true;
        SyncSegments(idx);
        Feedback($"{label}{endpoint}已设为 {FormatEditSeconds(snap.Time)}s{(isEnd ? eofNote : "")}{SnapNote(snap, raw)}",
            EditFeedbackSeverity.Success, transient: true);
        return snap.Time;
    }

    private double? BeginNewSegment(SnapResult snap, double raw)
    {
        _pendingStart = snap.Time;
        SyncSegments(null);
        Feedback($"新片段起点已设为 {FormatEditSeconds(snap.Time)}s{SnapNote(snap, raw)}；在播放头按 O 设终点完成添加（Esc 取消）", EditFeedbackSeverity.Info);
        return snap.Time;
    }

    public double? SetEndFromPlayhead()
    {
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapEnd(raw) is not SnapResult snap) return Fail("未取得关键帧列表，无法吸附终点", EditFeedbackSeverity.Error);
        var selected = _vm.SelectedSegment;
        if (selected != null) return ApplyEndpoint(selected, snap, raw, isEnd: true);
        string eofNote = _plan.Duration > 0 && Math.Abs(snap.Time - _plan.Duration) <= 1e-6 ? "（片尾）" : "";
        if (_pendingStart is not double pending) return Fail("当前未选中片段：请先按 I 在播放头设置新片段起点，再按 O 设终点");
        if (snap.Time <= pending + 0.0005)
            return Fail($"无法添加片段：终点 {FormatEditSeconds(snap.Time)}s 必须晚于起点 {FormatEditSeconds(pending)}s；已保留待定起点，可移动播放头后重按 O");
        var addBefore = CaptureSnapshot();
        if (!_plan.TryAddSegment(pending, snap.Time, out var seg, out string addError)) return Fail("无法添加片段：" + addError);
        PushUndo($"新增第 {seg!.GenerationIndex} 个片段", addBefore);
        _pendingStart = null;
        SyncSegments(null);
        Feedback($"已添加{SegmentLabel(seg)}：{seg.TimeRangeText}（{seg.DurationSeconds:0.00}s）{eofNote}；当前未选中，可继续按 I / O 新建或点击片段调整",
            EditFeedbackSeverity.Success, transient: true);
        return snap.Time;
    }

    public void SelectSegment(ClipSegment? segment)
    {
        if (!_editing) return;
        if (segment == null)
        {
            if (_vm.SelectedSegment != null) SyncSegments(null);
            return;
        }
        int idx = IndexOf(segment);
        if (idx < 0) return;
        _pendingStart = null;
        SyncSegments(idx);
    }

    public bool ClearSelection()
    {
        if (!_editing) return false;
        bool hadSelected = _vm.SelectedSegment != null;
        if (!hadSelected && _pendingStart == null) return false;
        _pendingStart = null;
        SyncSegments(null);
        Feedback(hadSelected ? "已取消选中：现在按 I / O 将新建片段" : "已取消待定起点", EditFeedbackSeverity.Info, transient: true);
        return true;
    }

    private SegmentSnapshot CaptureSnapshot()
        => new(_plan.Snapshot(), _vm.SelectedSegment?.GenerationIndex, _pendingStart, _defaultSegment?.GenerationIndex, _defaultTouched);

    private void RestoreSnapshot(SegmentSnapshot snapshot)
    {
        _plan.Clear();
        foreach (var s in snapshot.Segments) _plan.InsertAt(_plan.SegmentCount, CloneSegment(s));
        (_pendingStart, _defaultTouched) = (snapshot.PendingStart, snapshot.DefaultTouched);
        _defaultSegment = snapshot.DefaultGeneration is int defaultGen ? _plan.Segments.FirstOrDefault(s => s.GenerationIndex == defaultGen) : null;
        int selectedIndex = snapshot.SelectedGeneration is int selectedGen ? IndexOfGeneration(selectedGen) : -1;
        SyncSegments(selectedIndex < 0 ? null : selectedIndex);
    }

    private static ClipSegment CloneSegment(ClipSegment s) => new()
    {
        SourcePath = s.SourcePath,
        StartSeconds = s.StartSeconds,
        EndSeconds = s.EndSeconds,
        GenerationIndex = s.GenerationIndex,
        Index = s.Index
    };
    private int IndexOfGeneration(int generation)
    {
        for (int i = 0; i < _plan.SegmentCount; i++) if (_plan.Segments[i].GenerationIndex == generation) return i;
        return -1;
    }
    private void PushUndo(string description, SegmentSnapshot before)
    {
        _undo.Add(new HistoryEntry(description, before));
        if (_undo.Count > MaxUndoSteps) _undo.RemoveAt(0);
        _redo.Clear();
        _hasUnexportedChanges = true;
        UpdateHistoryUi();
        ScheduleProjectSave();
    }

    /// <summary>项目自动保存：片段每次变更后防抖 800ms 写盘（后台线程），空片段删除项目文件。</summary>
    private void ScheduleProjectSave()
    {
        if (!_persistProject || !_editing || _plan.OriginalPath == null)
            return;
        string path = _plan.OriginalPath;
        var project = BuildProjectState(path);
        int gen = ++_projectSaveGen;
        _ = SaveProjectAfterAsync(path, project, gen);
    }

    private async Task SaveProjectAfterAsync(string path, EditProject project, int generation)
    {
        try
        {
            await Task.Delay(800).ConfigureAwait(false);
        }
        catch
        {
            return;
        }
        if (generation != _projectSaveGen)
            return;
        PersistProject(path, project);
    }

    private void FlushProjectSave()
    {
        if (!_persistProject || _plan.OriginalPath == null || !_hasUnexportedChanges)
            return;
        _projectSaveGen++;
        PersistProject(_plan.OriginalPath, BuildProjectState(_plan.OriginalPath));
    }

    private EditProject BuildProjectState(string path)
        => EditProjectStore.BuildState(path, _plan.Snapshot(), _plan.GenerationHighWater);

    private void PersistProject(string path, EditProject project)
    {
        try
        {
            if (project.Segments.Count == 0)
                EditProjectStore.Delete(path, _projectsDirectory);
            else
                EditProjectStore.Save(path, project, _projectsDirectory);
        }
        catch
        {
            /* 项目保存失败不打断剪辑操作 */
        }
    }
    private void UpdateHistoryUi()
    {
        (_vm.CanUndo, _vm.CanRedo, _vm.UndoLabel, _vm.RedoLabel) = (
            _undo.Count > 0,
            _redo.Count > 0,
            _undo.Count > 0 ? $"撤销：{_undo[^1].Description}" : "撤销 (Ctrl+Z)",
            _redo.Count > 0 ? $"重做：{_redo[^1].Description}" : "重做 (Ctrl+Y)");
    }

    /// <summary>撤销上一步片段操作：恢复操作前的片段列表、序号、选中态与待定起点；执行新操作会清空重做栈。</summary>
    public bool Undo() => StepHistory(_undo, _redo, "撤销", "已撤销");
    public bool Redo() => StepHistory(_redo, _undo, "重做", "已重做");
    private bool StepHistory(List<HistoryEntry> from, List<HistoryEntry> to, string action, string done)
    {
        if (!_editing) return false;
        if (_vm.IsExporting) return Reject($"正在导出中，无法{action}");
        if (from.Count == 0) return Reject($"没有可{action}的操作");
        var entry = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new HistoryEntry(entry.Description, CaptureSnapshot()));
        if (to.Count > MaxUndoSteps) to.RemoveAt(0);
        RestoreSnapshot(entry.State);
        _hasUnexportedChanges = true;
        UpdateHistoryUi();
        ScheduleProjectSave();
        Feedback($"{done}：{entry.Description}", EditFeedbackSeverity.Success, transient: true);
        return true;
    }

    public bool RemoveSelectedSegment()
    {
        var sel = _vm.SelectedSegment;
        if (sel == null) return Reject("请先选中要删除的片段（点击列表卡片或时间轴色块）");
        int idx = IndexOf(sel);
        if (idx < 0) return false;
        var before = CaptureSnapshot();
        _plan.RemoveAt(idx);
        _pendingStart = null;
        PushUndo($"删除第 {sel.GenerationIndex} 个片段", before);
        if (ReferenceEquals(sel, _defaultSegment)) _defaultSegment = null;
        SyncSegments(null);
        Feedback($"已删除第 {sel.GenerationIndex} 个片段（原位置 {sel.Index}，{FormatEditSeconds(sel.StartSeconds)}s → {FormatEditSeconds(sel.EndSeconds)}s），"
            + $"剩余 {_plan.SegmentCount} 段；可撤销 (Ctrl+Z)", EditFeedbackSeverity.Success);
        return true;
    }

    public bool RemoveSegmentAt(int index)
    {
        if (index < 0 || index >= _plan.SegmentCount) return false;
        SyncSegments(index);
        return RemoveSelectedSegment();
    }

    public bool MoveSegmentAt(int fromIndex, int toIndex)
    {
        if (!_editing || fromIndex == toIndex) return false;
        if (fromIndex < 0 || fromIndex >= _plan.SegmentCount || toIndex < 0 || toIndex >= _plan.SegmentCount) return false;
        var moved = _plan.Segments[fromIndex];
        int movedGeneration = moved.GenerationIndex;
        var before = CaptureSnapshot();
        if (!_plan.MoveSegment(fromIndex, toIndex)) return false;
        PushUndo($"调整第 {movedGeneration} 个片段位置", before);
        _pendingStart = null;
        SyncSegments(IndexOfOrNull(_vm.SelectedSegment));
        Feedback($"已将第 {movedGeneration} 个片段拖到位置 {moved.Index}", EditFeedbackSeverity.Success, transient: true);
        return true;
    }

    public bool MoveSegment(ClipSegment segment, int toIndex)
    {
        int from = IndexOf(segment);
        return from >= 0 && MoveSegmentAt(from, toIndex);
    }

    public bool SortSegmentsByStartTime()
    {
        if (!_editing) return false;
        if (_plan.SegmentCount == 0) return Reject("没有可重排的片段");
        var selected = _vm.SelectedSegment;
        var before = CaptureSnapshot();
        bool changed = _plan.SortByStartTime();
        if (changed) PushUndo("按开始时间重排", before);
        _pendingStart = null;
        SyncSegments(IndexOfOrNull(selected));
        Feedback(changed
            ? $"已按开始时间重排：共 {_plan.SegmentCount} 个片段"
            : $"已按开始时间重排：顺序未变化（共 {_plan.SegmentCount} 个片段）", EditFeedbackSeverity.Success, transient: true);
        return true;
    }

    public ClipSegment? SplitAtPlayhead()
    {
        if (!_editing || _plan.OriginalPath == null || !_vm.HasFile) return Fail<ClipSegment>("请先进入剪辑台并打开原片");
        if (_plan.SegmentCount == 0) return Fail<ClipSegment>("没有可分割的片段，请先添加片段");
        if (!TryGetPlayhead(out double raw)) return null;
        if (_plan.SnapStart(raw) is not SnapResult snap) return Fail<ClipSegment>("未取得关键帧列表，无法分割片段", EditFeedbackSeverity.Error);
        string snapNote = SnapNote(snap, raw);
        bool Contains(ClipSegment s) => snap.Time > s.StartSeconds + 0.001 - 1e-9 && snap.Time < s.EndSeconds - 0.001 + 1e-9;
        var selected = _vm.SelectedSegment;
        ClipSegment? target = null;
        int targetIdx = -1;
        if (selected != null && Contains(selected))
        {
            targetIdx = IndexOf(selected);
            target = selected;
        }
        else
        {
            targetIdx = Enumerable.Range(0, _plan.SegmentCount).FirstOrDefault(i => Contains(_plan.Segments[i]), -1);
            if (targetIdx >= 0) target = _plan.Segments[targetIdx];
        }
        if (target == null || targetIdx < 0)
            return Fail<ClipSegment>(_plan.Segments.Any(s => Math.Abs(snap.Time - s.StartSeconds) <= 0.001 || Math.Abs(snap.Time - s.EndSeconds) <= 0.001)
                ? $"无法分割：分割点 {FormatEditSeconds(snap.Time)}s 与片段边界重合，请把播放头移到片段内部{snapNote}"
                : $"无法分割：播放头 {FormatEditSeconds(raw)}s（吸附 {FormatEditSeconds(snap.Time)}s）不在任何片段内部{snapNote}");
        int oldGen = target.GenerationIndex;
        bool targetWasSelected = ReferenceEquals(selected, target);
        var before = CaptureSnapshot();
        if (!_plan.TrySplitSegment(targetIdx, snap.Time, out ClipSegment? newSeg, out string error) || newSeg == null)
            return Fail<ClipSegment>("无法分割：" + error);
        PushUndo($"分割第 {oldGen} 个片段", before);
        _pendingStart = null;
        if (ReferenceEquals(target, _defaultSegment)) _defaultTouched = true;
        SyncSegments(IndexOfOrNull(targetWasSelected ? target : selected));
        Feedback($"已将{SegmentLabel(target)}在 {FormatEditSeconds(snap.Time)}s 分割为第 {oldGen} 个片段（位置 {target.Index}）"
            + $"与第 {newSeg.GenerationIndex} 个片段（位置 {newSeg.Index}）{snapNote}", EditFeedbackSeverity.Success, transient: true);
        return newSeg;
    }

    public void ClearSegments()
    {
        int removed = _plan.SegmentCount;
        var before = removed > 0 ? CaptureSnapshot() : null;
        _plan.Clear();
        (_pendingStart, _defaultSegment, _defaultTouched) = (null, null, false);
        if (before != null) PushUndo($"清空全部 {removed} 个片段", before);
        SyncSegments(null);
        Feedback(removed > 0 ? $"已清空片段列表（{removed} 段，可撤销）" : "已清空片段列表", EditFeedbackSeverity.Info, transient: true);
    }

    public void AddPlannedSegments(IEnumerable<ClipSegment> segments)
    {
        var before = CaptureSnapshot();
        (_pendingStart, _defaultSegment, _defaultTouched) = (null, null, false);
        string failure = "";
        int added = 0;
        foreach (var s in segments)
        {
            if (!_plan.TryAddPlannedSegment(s, out string error))
            {
                failure = error;
                break;
            }
            added++;
        }
        if (added > 0) PushUndo($"批量添加 {added} 个片段", before);
        if (failure.Length > 0) Feedback("无法添加片段：" + failure);
        SyncSegments(_plan.SegmentCount > 0 ? _plan.SegmentCount - 1 : null);
    }

    private int IndexOf(ClipSegment segment)
    {
        for (int i = 0; i < _plan.SegmentCount; i++)
            if (ReferenceEquals(_plan.Segments[i], segment)) return i;
        if (_vm.SelectedSegment == segment) _vm.SelectedSegment = null;
        return -1;
    }
    private int? IndexOfOrNull(ClipSegment? segment) => segment != null ? IndexOf(segment) : null;
    private bool TryGetPlayhead(out double raw)
    {
        raw = 0;
        if (!_editing || _plan.OriginalPath == null || !_vm.HasFile) return Reject("请先进入剪辑台并打开原片");
        if (!_vm.KeyframesReady) return Reject("关键帧仍在补齐中，稍候再调整、分割片段或按 I / O 设置裁剪点");
        if (_ui.PlayheadSeconds is not double p || double.IsNaN(p)) return Reject("当前没有可用的播放头位置");
        raw = p < 0 ? 0 : p;
        return true;
    }
    private static string SnapNote(SnapResult snap, double raw)
        => snap.Snapped ? $"（播放头 {FormatEditSeconds(raw)}s，偏移 {snap.Distance:0.000}s，已吸附）" : "（已在关键帧上）";
    private static string SegmentLabel(ClipSegment seg) => $"第 {seg.GenerationIndex} 个片段（位置 {seg.Index}）";

    private void SyncSegments(int? selectIndex)
    {
        // 重建绑定集合时会同步触发列表控件的选中变更事件并回调 SelectSegment；
        // 重建期间忽略重入，避免在集合修改中途再次修改集合（WinUI 会抛灾难性故障）。
        if (_syncingSegments) return;
        _syncingSegments = true;
        try
        {
            int? effectiveSelect = selectIndex is int candidate && candidate >= 0 && candidate < _plan.SegmentCount ? candidate : null;
            var slots = SegmentPalette.Assign(_plan.Segments
                .Select(s => new SegmentPalette.Input(s.StartSeconds, s.EndSeconds, s.GenerationIndex)).ToList());
            _vm.Segments.Clear();
            for (int idx = 0; idx < _plan.SegmentCount; idx++)
            {
                var s = _plan.Segments[idx];
                s.ColorSlot = idx < slots.Count ? slots[idx] : SegmentPalette.PreferredSlot(s.GenerationIndex);
                s.IsSelected = effectiveSelect == idx;
                _vm.Segments.Add(s);
            }
            _vm.SelectedSegment = effectiveSelect is int si ? _vm.Segments[si] : null;
            _vm.NotifySegmentsChanged();
            var sel = _vm.SelectedSegment;
            var ranges = _editing
                ? _plan.Segments.Select(s => new SegmentRange(
                    s.StartSeconds, s.EndSeconds, s.Index, ReferenceEquals(s, sel), s.GenerationIndex, s.ColorSlot)).ToList()
                : null;
            bool hasOverlap = ranges != null && TimelineLayout.HasAnyOverlap(ranges);
            _vm.SegmentCountText = _plan.SegmentCount == 0
                ? "片段 0 个"
                : $"片段 {_plan.SegmentCount} 个 · 合计 {_plan.TotalDurationSeconds:0.00}s"
                  + (hasOverlap ? " · 含重叠（导出会重复）" : "");
            (_vm.EditStartText, _vm.EditEndText, _vm.EditModeText) = !_editing ? ("—", "—", "")
                : sel != null ? (FormatEditSeconds(sel.StartSeconds), FormatEditSeconds(sel.EndSeconds),
                    $"已选中{SegmentLabel(sel)} · 按 I / O 只调整该片段起止，S 在光标处分割，Esc 取消选中后可新建")
                : _pendingStart is double pending ? (FormatEditSeconds(pending), "待定", $"待定起点 {FormatEditSeconds(pending)}s · 按 O 设终点完成片段，Esc 取消")
                : ("—", "—", "未选中片段 · 在播放头按 I 设起点、O 设终点新建片段");
            _ui.UpdateTimelineSegments(ranges, _editing ? _pendingStart : null);
        }
        finally
        {
            _syncingSegments = false;
        }
    }

    public async Task<MergeResult?> ExportWithPickerAsync(ExportOptions? options = null)
    {
        if (!_editing || !EnsureExportReady()) return null;
        var opts = (options ?? new ExportOptions()).Clone().Normalize();
        string? path;
        string stem = _plan.OriginalPath != null ? Path.GetFileNameWithoutExtension(_plan.OriginalPath) : "ClipVault";
        int segmentCount = ExportPlanner.BuildEffectiveSegments(_plan.Segments, _plan.Duration, opts.CutMode).Count;
        string baseName = ExportNaming.SuggestBaseName(opts.FileNameTemplate, stem, opts.CutMode, segmentCount, DateTime.Now);
        string suggestedFileName = baseName + opts.Extension;
        try
        {
            path = await _ui.PickExportPathAsync(suggestedFileName, opts.Extension);
        }
        catch (Exception ex)
        {
            return Fail<MergeResult>("选择输出文件失败：" + ex.Message, EditFeedbackSeverity.Error);
        }
        return string.IsNullOrWhiteSpace(path) ? null : await ExportToPathAsync(path!, options: opts);
    }

    private bool EnsureExportReady()
    {
        if (_vm.IsExporting) return Reject("正在导出中，请等待完成或取消");
        if (!_plan.HasSegments) return Reject("没有可导出的片段，请先按 I / O 添加至少一个片段");
        return true;
    }

    public async Task<MergeResult?> ExportToPathAsync(string outputPath, IMediaProcess? process = null, ExportOptions? options = null)
    {
        if (!_editing || _plan.OriginalPath == null) return Fail<MergeResult>("请先进入剪辑台并添加片段");
        if (!EnsureExportReady()) return null;
        if (string.IsNullOrWhiteSpace(outputPath)) return Fail<MergeResult>("输出路径为空");
        var opts = (options ?? new ExportOptions()).Clone().Normalize();
        if (ExportPlanner.BuildEffectiveSegments(_plan.Segments, _plan.Duration, opts.CutMode).Count == 0)
            return Fail<MergeResult>(opts.CutMode == "remove" ? "剔除选中片段后没有剩余内容可导出" : "没有可导出的片段");
        var cts = new CancellationTokenSource();
        (_exportCts, LastMergeResult) = (cts, null);
        (_vm.IsExporting, _vm.ExportProgress, _vm.ExportProgressText) = (true, 0, "准备导出…");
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
            var result = await _plan.ExportAsync(_ffmpegPath, _ffprobePath, outputPath, progress, process, opts, cts.Token);
            LastMergeResult = result;
            _hasUnexportedChanges = false;
            _vm.ExportProgress = 1;
            string modeLabel = result.Mode == "single-cut" ? "无损裁剪" : "无损合并";
            _vm.ReportExportFeedback($"{modeLabel}完成：{result.SegmentCount} 段 · {result.DurationSeconds:0.00}s · "
                + $"{MediaProbe.FormatSize(result.SizeBytes)} · {result.ElapsedMs} ms · {result.OutputPath}");
            _vm.ReportStatus($"导出完成（{modeLabel}）：{result.OutputPath}");
            DiagLog.Write($"edit export ok mode={result.Mode} lossless={result.Lossless} segments={result.SegmentCount} "
                + $"dur={result.DurationSeconds:0.000} size={result.SizeBytes} path={result.OutputPath} ms={result.ElapsedMs}");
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
        try
        {
            _exportCts?.Cancel();
        }
        catch
        {
            /* 忽略 */
        }
    }
}
