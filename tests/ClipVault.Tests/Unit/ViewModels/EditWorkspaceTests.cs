using ClipVault.Editing;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>
/// 剪辑工作台交互语义：进入即默认整片片段并选中；选中时 I/O 调整起止且起必须早于终；
/// 未选中时 I/O 新建（待定起点 → 终点提交 → 回到未选中，允许重叠）；Esc 取消；删除与一级撤销；关键帧未就绪拦截。
/// </summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EditWorkspaceTests
{
    private const string Source = @"C:\videos\source.mp4";
    private const double Duration = 12.0;
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 6.0, 8.0, 10.0];
    private static readonly int[] ExpectedIndices = [1, 2, 3];
    private static readonly int[] Generation240 = [2, 4];
    private static readonly int[] Generation234 = [2, 3, 4];
    private static readonly int[] Generation2354 = [2, 3, 5, 4];
    private static readonly int[] Generation342 = [3, 4, 2];
    private static readonly int[] Indices1234 = [1, 2, 3, 4];
    private static readonly double[] Starts824 = [8.0, 2.0, 4.0];
    private static readonly double[] Starts248 = [2.0, 4.0, 8.0];

    private sealed class FakeUi : IEditWorkspaceUi
    {
        public double? PlayheadSeconds { get; set; }
        public IReadOnlyList<SegmentRange>? Segments { get; private set; }
        public double? DraftStart { get; private set; }
        public Task<string?> PickExportPathAsync(string suggestedFileName) => Task.FromResult<string?>(null);
        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart)
        {
            Segments = segments;
            DraftStart = draftStart;
        }
    }

    private static EditWorkspace NewWorkspace(
        out MainViewModel vm,
        out FakeUi ui,
        double duration = Duration,
        IReadOnlyList<double>? keyframes = null)
    {
        vm = new MainViewModel { HasFile = true, DurationSeconds = duration, KeyframesReady = true };
        ui = new FakeUi();
        var ws = new EditWorkspace(vm, ui, "", "");
        ws.BeginSession(Source, duration, keyframes ?? Keyframes);
        return ws;
    }

    private static void AddSegment(EditWorkspace ws, FakeUi ui, double start, double end)
    {
        ws.ClearSelection();
        ui.PlayheadSeconds = start;
        Assert.IsNotNull(ws.SetStartFromPlayhead(), $"设置起点 {start} 失败：{ws.Plan.SegmentCount}");
        ui.PlayheadSeconds = end;
        Assert.IsNotNull(ws.SetEndFromPlayhead(), $"设置终点 {end} 失败");
    }

    [TestMethod]
    public void BeginSessionCreatesSelectedWholeVideoDefaultSegment()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        Assert.AreEqual(1, vm.Segments.Count);
        var seg = vm.Segments[0];
        Assert.AreEqual(0.0, seg.StartSeconds, 1e-9);
        Assert.AreEqual(Duration, seg.EndSeconds, 1e-9);
        Assert.AreEqual(1, seg.Index);
        Assert.AreEqual(1, seg.GenerationIndex);
        Assert.AreSame(seg, vm.SelectedSegment);
        Assert.AreSame(seg, vm.Segments[0]);
        Assert.AreEqual("0.000", vm.EditStartText);
        Assert.AreEqual("12.000", vm.EditEndText);
        StringAssert.Contains(vm.EditModeText, "已选中第 1 个片段（位置 1）");
        StringAssert.Contains(vm.SegmentCountText, "片段 1 个");
        Assert.IsNotNull(ui.Segments);
        Assert.AreEqual(1, ui.Segments!.Count);
        Assert.IsTrue(ui.Segments[0].IsSelected);
        Assert.IsNull(ui.DraftStart);
        Assert.IsFalse(vm.CanUndoDelete);
    }

    [TestMethod]
    public void SelectedIOAdjustsSnappedBoundsAndRejectsInvalidOrder()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        var seg = vm.Segments[0];

        ui.PlayheadSeconds = 2.5;
        Assert.AreEqual(2.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(2.0, seg.StartSeconds, 1e-9);
        Assert.AreEqual(Duration, seg.EndSeconds, 1e-9);
        Assert.AreSame(seg, vm.SelectedSegment);
        Assert.AreEqual("2.000", vm.EditStartText);
        StringAssert.Contains(vm.EditMessage, "吸附");
        StringAssert.Contains(vm.EditMessage, "偏移");

        ui.PlayheadSeconds = 5.6;
        Assert.AreEqual(6.0, ws.SetEndFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(6.0, seg.EndSeconds, 1e-9);
        Assert.AreEqual("6.000", vm.EditEndText);

        // 起点吸附到 6.0 与终点相同（播放头在片段终点边界，I 仍调整）→ 拒绝并保留原值
        ui.PlayheadSeconds = 6.0;
        Assert.IsNull(ws.SetStartFromPlayhead());
        Assert.AreEqual(2.0, seg.StartSeconds, 1e-9);
        StringAssert.Contains(vm.EditMessage, "不能晚于或等于");
        StringAssert.Contains(vm.EditMessage, "已保留原起点");
        Assert.AreEqual(EditFeedbackSeverity.Warning, vm.EditMessageSeverity);

        // 终点吸附到 0.0 早于起点 2.0 → 拒绝并保留原值
        ui.PlayheadSeconds = 1.0;
        Assert.IsNull(ws.SetEndFromPlayhead());
        Assert.AreEqual(6.0, seg.EndSeconds, 1e-9);
        StringAssert.Contains(vm.EditMessage, "必须晚于起点");
        StringAssert.Contains(vm.EditMessage, "已保留原终点");

        // 终点近片尾吸附片尾
        ui.PlayheadSeconds = 11.7;
        Assert.AreEqual(Duration, ws.SetEndFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(Duration, seg.EndSeconds, 1e-9);
        StringAssert.Contains(vm.EditMessage, "片尾");
        Assert.AreEqual("12.000", vm.EditEndText);
        Assert.AreSame(seg, vm.SelectedSegment);
        Assert.IsTrue(ui.Segments![0].IsSelected);
    }

    [TestMethod]
    public void OutsideIStartsNewSegmentAndButtonForcesSelectedAdjustment()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        var seg = vm.Segments[0];
        ui.PlayheadSeconds = 2.5;
        Assert.AreEqual(2.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        ui.PlayheadSeconds = 5.6;
        Assert.AreEqual(6.0, ws.SetEndFromPlayhead()!.Value, 1e-9);

        // 选中片段 [2,6]：终点后按 I → 新建待定起点，不误调旧片段
        ui.PlayheadSeconds = 8.0;
        Assert.AreEqual(8.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(8.0, ws.PendingStart!.Value, 1e-9);
        Assert.AreEqual(2.0, seg.StartSeconds, 1e-9);
        Assert.AreEqual(6.0, seg.EndSeconds, 1e-9);
        Assert.IsNull(vm.SelectedSegment);
        Assert.AreEqual(1, vm.Segments.Count);
        StringAssert.Contains(vm.EditMessage, "新片段起点已设为");
        Assert.IsTrue(ws.ClearSelection());

        // 起点前按 I → 同样新建
        ui.PlayheadSeconds = 0.5;
        Assert.AreEqual(0.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(0.0, ws.PendingStart!.Value, 1e-9);
        Assert.IsNull(vm.SelectedSegment);
        Assert.AreEqual(1, vm.Segments.Count);
        Assert.IsTrue(ws.ClearSelection());

        // 按钮「设为起点」强制调整选中片段，可把起点扩到片段之外
        ws.SelectSegment(seg);
        ui.PlayheadSeconds = 0.5;
        Assert.AreEqual(0.0, ws.SetStartForSelectedSegment()!.Value, 1e-9);
        Assert.AreEqual(0.0, seg.StartSeconds, 1e-9);
        Assert.AreSame(seg, vm.SelectedSegment);
        Assert.IsNull(ws.PendingStart);
    }

    [TestMethod]
    public void UnselectedIOCreatesOverlappingSegmentsAndReturnsToUnselected()
    {
        var ws = NewWorkspace(out var vm, out var ui);

        Assert.IsTrue(ws.ClearSelection());
        Assert.IsNull(vm.SelectedSegment);
        StringAssert.Contains(vm.EditModeText, "未选中");
        Assert.IsFalse(ui.Segments![0].IsSelected);
        Assert.IsFalse(ws.ClearSelection());

        // 无待定起点直接按 O → 忽略并提示
        ui.PlayheadSeconds = 10.0;
        Assert.IsNull(ws.SetEndFromPlayhead());
        Assert.AreEqual(1, vm.Segments.Count);
        StringAssert.Contains(vm.EditMessage, "先按 I");
        Assert.AreEqual(EditFeedbackSeverity.Warning, vm.EditMessageSeverity);

        // I 设待定起点（吸附到 2.0），尚未添加片段
        ui.PlayheadSeconds = 2.5;
        Assert.AreEqual(2.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(2.0, ws.PendingStart!.Value, 1e-9);
        Assert.AreEqual(1, vm.Segments.Count);
        Assert.IsNull(vm.SelectedSegment);
        Assert.AreEqual("2.000", vm.EditStartText);
        Assert.AreEqual("待定", vm.EditEndText);
        StringAssert.Contains(vm.EditModeText, "待定起点");
        Assert.AreEqual(2.0, ui.DraftStart!.Value, 1e-9);

        // O 提交：追加 [2,10]，与默认 [0,12] 重叠，提交后自动选中新片段
        ui.PlayheadSeconds = 9.4;
        Assert.AreEqual(10.0, ws.SetEndFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(2, vm.Segments.Count);
        var added = vm.Segments[1];
        Assert.AreEqual(2, added.Index);
        Assert.AreEqual(2, added.GenerationIndex);
        Assert.AreEqual(2.0, added.StartSeconds, 1e-9);
        Assert.AreEqual(10.0, added.EndSeconds, 1e-9);
        Assert.IsTrue(added.StartSeconds < vm.Segments[0].EndSeconds && vm.Segments[0].StartSeconds < added.EndSeconds);
        Assert.IsNull(ws.PendingStart);
        Assert.AreSame(added, vm.SelectedSegment);
        Assert.IsNull(ui.DraftStart);
        StringAssert.Contains(vm.EditMessage, "已添加第 2 个片段（位置 2）");
        StringAssert.Contains(vm.EditMessage, "当前已选中");
        Assert.AreEqual(EditFeedbackSeverity.Success, vm.EditMessageSeverity);
        Assert.AreEqual(2, ui.Segments!.Count);
        Assert.IsTrue(ui.Segments.Any(s => s.IsSelected));

        // 终点早于待定起点 → 拒绝并保留待定起点（先 Esc 取消新片段选中）
        Assert.IsTrue(ws.ClearSelection());
        ui.PlayheadSeconds = 6.0;
        Assert.AreEqual(6.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        ui.PlayheadSeconds = 4.0;
        Assert.IsNull(ws.SetEndFromPlayhead());
        Assert.AreEqual(2, vm.Segments.Count);
        Assert.AreEqual(6.0, ws.PendingStart!.Value, 1e-9);
        StringAssert.Contains(vm.EditMessage, "必须晚于起点");
        Assert.AreEqual(6.0, ui.DraftStart!.Value, 1e-9);

        // 重按 O 提交第三段 [6,8]
        ui.PlayheadSeconds = 8.0;
        Assert.AreEqual(8.0, ws.SetEndFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(3, vm.Segments.Count);
        Assert.AreEqual(6.0, vm.Segments[2].StartSeconds, 1e-9);
        Assert.AreEqual(8.0, vm.Segments[2].EndSeconds, 1e-9);
        Assert.AreSame(vm.Segments[2], vm.SelectedSegment);

        // 连续两次 I 重设待定起点（播放头在片段外，自动新建）；Esc 取消待定起点
        ui.PlayheadSeconds = 4.0;
        Assert.AreEqual(4.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        ui.PlayheadSeconds = 10.0;
        Assert.AreEqual(10.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(10.0, ws.PendingStart!.Value, 1e-9);
        Assert.AreEqual(3, vm.Segments.Count);
        Assert.IsTrue(ws.ClearSelection());
        Assert.IsNull(ws.PendingStart);
        Assert.IsNull(ui.DraftStart);
        Assert.AreEqual(3, vm.Segments.Count);
        StringAssert.Contains(vm.EditMessage, "取消待定起点");
    }

    [TestMethod]
    public void DeleteSelectedKeepsOneLevelUndoAndRestoresIndexSelection()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegment(ws, ui, 2.0, 6.0);
        AddSegment(ws, ui, 4.0, 8.0);
        AddSegment(ws, ui, 8.0, 10.0);
        Assert.AreEqual(3, vm.Segments.Count);

        // 新建片段后自动选中；退出选中后删除被拒绝
        Assert.AreSame(vm.Segments[2], vm.SelectedSegment);
        Assert.IsTrue(ws.ClearSelection());
        Assert.IsNull(vm.SelectedSegment);
        Assert.IsFalse(ws.RemoveSelectedSegment());
        StringAssert.Contains(vm.EditMessage, "请先选中");
        Assert.AreEqual(3, vm.Segments.Count);

        // 选中第 2 段并删除
        ws.SelectSegment(vm.Segments[1]);
        Assert.AreSame(vm.Segments[1], vm.SelectedSegment);
        Assert.IsTrue(ui.Segments![1].IsSelected);
        Assert.IsTrue(ws.RemoveSelectedSegment());
        Assert.AreEqual(2, vm.Segments.Count);
        Assert.AreEqual(1, vm.Segments[0].Index);
        Assert.AreEqual(2, vm.Segments[1].Index);
        CollectionAssert.AreEqual(Generation240, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        Assert.IsNull(vm.SelectedSegment);
        Assert.IsTrue(vm.CanUndoDelete);
        StringAssert.Contains(vm.EditMessage, "已删除第 3 个片段");
        StringAssert.Contains(vm.EditMessage, "可撤销");
        Assert.IsFalse(ui.Segments!.Any(s => s.IsSelected));

        // 撤销：插回原位置并恢复选中态与原生成序号
        Assert.IsTrue(ws.UndoDelete());
        Assert.AreEqual(3, vm.Segments.Count);
        CollectionAssert.AreEqual(ExpectedIndices, vm.Segments.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(Generation234, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        var restored = vm.Segments[1];
        Assert.AreEqual(4.0, restored.StartSeconds, 1e-9);
        Assert.AreEqual(8.0, restored.EndSeconds, 1e-9);
        Assert.AreSame(restored, vm.SelectedSegment);
        Assert.IsTrue(ui.Segments![1].IsSelected);
        Assert.IsFalse(vm.CanUndoDelete);
        StringAssert.Contains(vm.EditMessage, "已撤销删除");
        Assert.IsFalse(ws.UndoDelete());
        StringAssert.Contains(vm.EditMessage, "没有可撤销");

        // 新的片段操作使撤销失效；新增片段生成序号不回填空号（历史最大 4 → 新段 5）
        Assert.IsTrue(ws.RemoveSelectedSegment());
        Assert.IsTrue(vm.CanUndoDelete);
        AddSegment(ws, ui, 6.0, 8.0);
        Assert.IsFalse(vm.CanUndoDelete);
        Assert.IsFalse(ws.UndoDelete());
        Assert.AreEqual(3, vm.Segments.Count);
        Assert.AreEqual(5, vm.Segments[2].GenerationIndex);
        Assert.AreEqual(3, vm.Segments[2].Index);

        // 清空也清掉撤销并回到未选中
        ws.ClearSegments();
        Assert.AreEqual(0, vm.Segments.Count);
        Assert.IsFalse(vm.CanUndoDelete);
        Assert.IsNull(vm.SelectedSegment);
        Assert.AreEqual(0, ui.Segments!.Count);
        StringAssert.Contains(vm.EditModeText, "未选中");
    }

    [TestMethod]
    public void KeyframesNotReadyBlocksStartEndUntilReady()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        vm.KeyframesReady = false;
        ui.PlayheadSeconds = 2.5;
        Assert.IsNull(ws.SetStartFromPlayhead());
        StringAssert.Contains(vm.EditMessage, "关键帧仍在补齐中");
        Assert.IsNull(ws.SetEndFromPlayhead());
        StringAssert.Contains(vm.EditMessage, "关键帧仍在补齐中");
        Assert.AreEqual(1, vm.Segments.Count);
        Assert.IsNull(ws.PendingStart);
        Assert.AreEqual(EditFeedbackSeverity.Warning, vm.EditMessageSeverity);

        vm.KeyframesReady = true;
        Assert.AreEqual(2.0, ws.SetStartFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(2.0, vm.Segments[0].StartSeconds, 1e-9);
    }

    [TestMethod]
    public void DefaultSegmentStartRepairedToFirstKeyframeOnlyWhenCompleteAndUntouched()
    {
        var ws = NewWorkspace(out var vm, out var ui, 12.0, Array.Empty<double>());
        Assert.AreEqual(1, vm.Segments.Count);
        Assert.AreEqual(0.0, vm.Segments[0].StartSeconds, 1e-9);
        Assert.AreEqual(12.0, vm.Segments[0].EndSeconds, 1e-9);

        // 未补齐：不对齐
        ws.SetKeyframes([2.0, 4.0, 10.0], complete: false);
        Assert.AreEqual(0.0, vm.Segments[0].StartSeconds, 1e-9);

        // 补齐完成：默认起点对齐到首关键帧 2.0，仍保持选中
        ws.SetKeyframes([2.0, 4.0, 10.0], complete: true);
        Assert.AreEqual(2.0, vm.Segments[0].StartSeconds, 1e-9);
        Assert.AreEqual(12.0, vm.Segments[0].EndSeconds, 1e-9);
        Assert.AreSame(vm.Segments[0], vm.SelectedSegment);
        StringAssert.Contains(vm.EditModeText, "已选中第 1 个片段（位置 1）");

        // 已改动过的默认片段不再被修复
        var ws2 = NewWorkspace(out var vm2, out var ui2, 12.0, [2.0, 4.0, 10.0]);
        ui2.PlayheadSeconds = 4.0;
        Assert.AreEqual(4.0, ws2.SetStartFromPlayhead()!.Value, 1e-9);
        ws2.SetKeyframes([2.0, 4.0, 10.0], complete: true);
        Assert.AreEqual(4.0, vm2.Segments[0].StartSeconds, 1e-9);
    }

    [TestMethod]
    public void SplitAtPlayheadSplitsContainingClipAndKeepsGenerationOrderAndSelection()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        // 默认整片片段已消耗生成序号 1；清空不清历史最大值 → 新建三段为 g2/g3/g4
        AddSegment(ws, ui, 0.0, 4.0);
        AddSegment(ws, ui, 4.0, 8.0);
        AddSegment(ws, ui, 8.0, 12.0);
        Assert.AreEqual(3, vm.Segments.Count);
        CollectionAssert.AreEqual(Generation234, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        var target = vm.Segments[1];
        ws.SelectSegment(target);
        Assert.AreSame(target, vm.SelectedSegment);

        // 光标在选中的第 3 个片段（位置 2）内（5.6 → 吸附关键帧 6.0）：前半保留 g3、后半新 g5（g4 顺延位置 4）
        ui.PlayheadSeconds = 5.6;
        var right = ws.SplitAtPlayhead();
        Assert.IsNotNull(right);
        Assert.AreEqual(4, vm.Segments.Count);
        CollectionAssert.AreEqual(Indices1234, vm.Segments.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(Generation2354, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        Assert.AreSame(target, vm.Segments[1]);
        Assert.AreEqual(4.0, target.StartSeconds, 1e-9);
        Assert.AreEqual(6.0, target.EndSeconds, 1e-9);
        Assert.AreSame(right, vm.Segments[2]);
        Assert.AreEqual(5, right!.GenerationIndex);
        Assert.AreEqual(6.0, right.StartSeconds, 1e-9);
        Assert.AreEqual(8.0, right.EndSeconds, 1e-9);
        Assert.AreSame(target, vm.SelectedSegment);
        StringAssert.Contains(vm.EditModeText, "已选中第 3 个片段（位置 2）");
        StringAssert.Contains(vm.EditMessage, "分割为第 3 个片段（位置 2）与第 5 个片段（位置 3）");
        Assert.AreEqual(EditFeedbackSeverity.Success, vm.EditMessageSeverity);
        Assert.IsNull(ui.DraftStart);
        Assert.AreEqual(4, ui.Segments!.Count);
        CollectionAssert.AreEqual(Indices1234, ui.Segments.Select(s => s.Index).ToArray());
        Assert.IsTrue(ui.Segments[1].IsSelected);
        Assert.IsFalse(ui.Segments[2].IsSelected);

        // 选中片段不包含光标时：分割光标所在的最靠前片段，选中态按身份保留
        var ws2 = NewWorkspace(out var vm2, out var ui2);
        ws2.ClearSegments();
        AddSegment(ws2, ui2, 0.0, 4.0);
        AddSegment(ws2, ui2, 8.0, 12.0);
        var first = vm2.Segments[0];
        var second = vm2.Segments[1];
        ws2.SelectSegment(first);
        ui2.PlayheadSeconds = 9.4; // 吸附 10.0，落在 second [8,12] 内
        var right2 = ws2.SplitAtPlayhead();
        Assert.IsNotNull(right2);
        Assert.AreEqual(3, vm2.Segments.Count);
        Assert.AreSame(first, vm2.SelectedSegment);
        Assert.AreEqual(0.0, first.StartSeconds, 1e-9);
        Assert.AreEqual(4.0, first.EndSeconds, 1e-9);
        Assert.AreEqual(2, second.Index);
        Assert.AreEqual(8.0, second.StartSeconds, 1e-9);
        Assert.AreEqual(10.0, second.EndSeconds, 1e-9);
        Assert.AreEqual(4, right2!.GenerationIndex);
        Assert.AreEqual(3, right2.Index);
        Assert.AreEqual(10.0, right2.StartSeconds, 1e-9);
        Assert.AreEqual(12.0, right2.EndSeconds, 1e-9);
    }

    [TestMethod]
    public void SplitAtPlayheadRejectsBoundaryOutsideNonKeyframeAndNotReady()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegment(ws, ui, 2.0, 8.0); // g2（g1 为默认片段）
        Assert.AreEqual(1, vm.Segments.Count);

        // 光标吸附到片段边界 → 拒绝
        ui.PlayheadSeconds = 2.0;
        Assert.IsNull(ws.SplitAtPlayhead());
        Assert.AreEqual(1, vm.Segments.Count);
        StringAssert.Contains(vm.EditMessage, "边界重合");
        Assert.AreEqual(EditFeedbackSeverity.Warning, vm.EditMessageSeverity);

        // 光标不在任何片段内部 → 拒绝
        ui.PlayheadSeconds = 0.0;
        Assert.IsNull(ws.SplitAtPlayhead());
        Assert.AreEqual(1, vm.Segments.Count);
        StringAssert.Contains(vm.EditMessage, "不在任何片段内部");

        // 光标处非关键帧：吸附后落在片段内有效关键帧才分割；关键帧未就绪时拦截
        vm.KeyframesReady = false;
        ui.PlayheadSeconds = 4.0;
        Assert.IsNull(ws.SplitAtPlayhead());
        StringAssert.Contains(vm.EditMessage, "关键帧仍在补齐中");
        Assert.AreEqual(1, vm.Segments.Count);

        vm.KeyframesReady = true;
        ui.PlayheadSeconds = 5.5; // 吸附 6.0
        var right = ws.SplitAtPlayhead();
        Assert.IsNotNull(right);
        Assert.AreEqual(6.0, right!.StartSeconds, 1e-9);
        Assert.AreEqual(3, right.GenerationIndex);
        StringAssert.Contains(vm.EditMessage, "已吸附");

        // 无片段时提示先添加
        ws.ClearSegments();
        ui.PlayheadSeconds = 4.0;
        Assert.IsNull(ws.SplitAtPlayhead());
        StringAssert.Contains(vm.EditMessage, "没有可分割的片段");
    }

    [TestMethod]
    public void MoveSegmentAndSortByStartTimeRecomputePositionsKeepGenerationAndSelection()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegment(ws, ui, 8.0, 10.0);
        AddSegment(ws, ui, 2.0, 4.0);
        AddSegment(ws, ui, 4.0, 6.0);
        Assert.AreEqual(3, vm.Segments.Count);
        CollectionAssert.AreEqual(Starts824, vm.Segments.Select(s => s.StartSeconds).ToArray());
        CollectionAssert.AreEqual(Generation234, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        CollectionAssert.AreEqual(ExpectedIndices, vm.Segments.Select(s => s.Index).ToArray());

        var selected = vm.Segments[1]; // 生成序号 3（开始 2.0）当前在位置 2
        ws.SelectSegment(selected);
        Assert.IsTrue(ws.MoveSegmentAt(0, 2)); // 生成序号 2（开始 8.0）拖到末尾
        CollectionAssert.AreEqual(Starts248, vm.Segments.Select(s => s.StartSeconds).ToArray());
        CollectionAssert.AreEqual(Generation342, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        CollectionAssert.AreEqual(ExpectedIndices, vm.Segments.Select(s => s.Index).ToArray());
        Assert.AreSame(selected, vm.SelectedSegment);
        Assert.AreEqual(1, selected.Index);
        StringAssert.Contains(vm.EditMessage, "已将第 2 个片段拖到位置 3");
        Assert.AreEqual(EditFeedbackSeverity.Success, vm.EditMessageSeverity);
        CollectionAssert.AreEqual(Starts248, ui.Segments!.Select(s => s.Start).ToArray());
        Assert.IsTrue(ui.Segments![0].IsSelected);
        Assert.AreEqual(1, ui.Segments.Count(s => s.IsSelected));

        // 无效拖拽/越界被忽略
        Assert.IsFalse(ws.MoveSegmentAt(1, 1));
        Assert.IsFalse(ws.MoveSegmentAt(-1, 0));
        Assert.IsFalse(ws.MoveSegmentAt(0, 5));

        // 移回乱序再按开始时间重排
        Assert.IsTrue(ws.MoveSegmentAt(2, 0));
        CollectionAssert.AreEqual(Starts824, vm.Segments.Select(s => s.StartSeconds).ToArray());
        CollectionAssert.AreEqual(Generation234, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        Assert.IsTrue(ws.SortSegmentsByStartTime());
        CollectionAssert.AreEqual(Starts248, vm.Segments.Select(s => s.StartSeconds).ToArray());
        CollectionAssert.AreEqual(Generation342, vm.Segments.Select(s => s.GenerationIndex).ToArray());
        CollectionAssert.AreEqual(ExpectedIndices, vm.Segments.Select(s => s.Index).ToArray());
        Assert.AreSame(selected, vm.SelectedSegment);
        StringAssert.Contains(vm.EditMessage, "已按开始时间重排：共 3 个片段");
        CollectionAssert.AreEqual(Starts248, ui.Segments!.Select(s => s.Start).ToArray());

        // 已有序时仍成功并反馈“顺序未变化”
        Assert.IsTrue(ws.SortSegmentsByStartTime());
        StringAssert.Contains(vm.EditMessage, "顺序未变化");

        // 空列表提示
        ws.ClearSegments();
        Assert.IsFalse(ws.SortSegmentsByStartTime());
        StringAssert.Contains(vm.EditMessage, "没有可重排的片段");
    }
}
