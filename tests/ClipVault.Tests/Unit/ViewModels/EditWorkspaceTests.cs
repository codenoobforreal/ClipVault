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
        if (ws.PendingStart != null) ws.ClearSelection();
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
        Assert.AreSame(seg, vm.SelectedSegment);
        Assert.AreSame(seg, vm.Segments[0]);
        Assert.AreEqual("0.000", vm.EditStartText);
        Assert.AreEqual("12.000", vm.EditEndText);
        StringAssert.Contains(vm.EditModeText, "已选中片段 1");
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

        // 起点吸附到 6.0 与终点相同 → 拒绝并保留原值
        ui.PlayheadSeconds = 7.0;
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

        // O 提交：追加 [2,10]，与默认 [0,12] 重叠，提交后回到未选中
        ui.PlayheadSeconds = 9.4;
        Assert.AreEqual(10.0, ws.SetEndFromPlayhead()!.Value, 1e-9);
        Assert.AreEqual(2, vm.Segments.Count);
        var added = vm.Segments[1];
        Assert.AreEqual(2, added.Index);
        Assert.AreEqual(2.0, added.StartSeconds, 1e-9);
        Assert.AreEqual(10.0, added.EndSeconds, 1e-9);
        Assert.IsTrue(added.StartSeconds < vm.Segments[0].EndSeconds && vm.Segments[0].StartSeconds < added.EndSeconds);
        Assert.IsNull(ws.PendingStart);
        Assert.IsNull(vm.SelectedSegment);
        Assert.IsNull(ui.DraftStart);
        StringAssert.Contains(vm.EditMessage, "已添加片段 2");
        Assert.AreEqual(EditFeedbackSeverity.Success, vm.EditMessageSeverity);
        Assert.AreEqual(2, ui.Segments!.Count);
        Assert.IsFalse(ui.Segments.Any(s => s.IsSelected));

        // 终点早于待定起点 → 拒绝并保留待定起点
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
        Assert.IsNull(vm.SelectedSegment);

        // 连续两次 I 重设待定起点；Esc 取消待定起点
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

        // 未选中时删除被拒绝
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
        Assert.IsNull(vm.SelectedSegment);
        Assert.IsTrue(vm.CanUndoDelete);
        StringAssert.Contains(vm.EditMessage, "已删除片段 2");
        StringAssert.Contains(vm.EditMessage, "可撤销");
        Assert.IsFalse(ui.Segments!.Any(s => s.IsSelected));

        // 撤销：插回原位置并恢复选中态与原序号
        Assert.IsTrue(ws.UndoDelete());
        Assert.AreEqual(3, vm.Segments.Count);
        CollectionAssert.AreEqual(ExpectedIndices, vm.Segments.Select(s => s.Index).ToArray());
        var restored = vm.Segments[1];
        Assert.AreEqual(4.0, restored.StartSeconds, 1e-9);
        Assert.AreEqual(8.0, restored.EndSeconds, 1e-9);
        Assert.AreSame(restored, vm.SelectedSegment);
        Assert.IsTrue(ui.Segments![1].IsSelected);
        Assert.IsFalse(vm.CanUndoDelete);
        StringAssert.Contains(vm.EditMessage, "已撤销删除");
        Assert.IsFalse(ws.UndoDelete());
        StringAssert.Contains(vm.EditMessage, "没有可撤销");

        // 新的片段操作使撤销失效
        Assert.IsTrue(ws.RemoveSelectedSegment());
        Assert.IsTrue(vm.CanUndoDelete);
        AddSegment(ws, ui, 6.0, 8.0);
        Assert.IsFalse(vm.CanUndoDelete);
        Assert.IsFalse(ws.UndoDelete());
        Assert.AreEqual(3, vm.Segments.Count);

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
        StringAssert.Contains(vm.EditModeText, "已选中片段 1");

        // 已改动过的默认片段不再被修复
        var ws2 = NewWorkspace(out var vm2, out var ui2, 12.0, [2.0, 4.0, 10.0]);
        ui2.PlayheadSeconds = 4.0;
        Assert.AreEqual(4.0, ws2.SetStartFromPlayhead()!.Value, 1e-9);
        ws2.SetKeyframes([2.0, 4.0, 10.0], complete: true);
        Assert.AreEqual(4.0, vm2.Segments[0].StartSeconds, 1e-9);
    }
}
