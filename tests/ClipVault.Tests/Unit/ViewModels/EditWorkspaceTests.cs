using ClipVault.Editing;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>
/// 剪辑工作台交互语义：进入即默认整片片段并选中；选中时 I/O 只调整该片段（不看播放头是否在片段内）；
/// 未选中时 I/O 新建（待定起点 → 终点提交 → 回到未选中，允许重叠）；Esc 取消；删除/调整/新增/分割/重排/清空
/// 进入 100 步快照撤销/重做栈；配色按生成序号与重叠避让；关键帧未就绪拦截。
/// </summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EditWorkspaceTests
{
    private const string Source = @"C:\videos\source.mp4";
    private const double Duration = 12.0;
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 6.0, 8.0, 10.0];

    private sealed class FakeUi : IEditWorkspaceUi
    {
        public double? PlayheadSeconds { get; set; }
        public IReadOnlyList<SegmentRange>? Segments { get; private set; }
        public double? DraftStart { get; private set; }
        public Task<string?> PickExportPathAsync(string suggestedFileName, string extension) => Task.FromResult<string?>(null);

        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart)
        {
            Segments = segments;
            DraftStart = draftStart;
        }
    }

    private static EditWorkspace NewWorkspace(out MainViewModel vm, out FakeUi ui, double duration = Duration, IReadOnlyList<double>? keyframes = null)
    {
        vm = new MainViewModel { HasFile = true, DurationSeconds = duration, KeyframesReady = true };
        ui = new FakeUi();
        var ws = new EditWorkspace(vm, ui, "", "");
        ws.BeginSession(Source, duration, keyframes ?? Keyframes);
        return ws;
    }

    private static double? Start(EditWorkspace ws, FakeUi ui, double playhead)
    {
        ui.PlayheadSeconds = playhead;
        return ws.SetStartFromPlayhead();
    }

    private static double? End(EditWorkspace ws, FakeUi ui, double playhead)
    {
        ui.PlayheadSeconds = playhead;
        return ws.SetEndFromPlayhead();
    }

    private static void AddSegment(EditWorkspace ws, FakeUi ui, double start, double end)
    {
        ws.ClearSelection();
        Assert.IsNotNull(Start(ws, ui, start), $"设置起点 {start} 失败：{ws.Plan.SegmentCount}");
        Assert.IsNotNull(End(ws, ui, end), $"设置终点 {end} 失败");
    }

    private static void AddSegments(EditWorkspace ws, FakeUi ui, params (double Start, double End)[] ranges)
        => Array.ForEach(ranges, r => AddSegment(ws, ui, r.Start, r.End));

    private static void Eq(params (object? Expected, object? Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual));

    private static void Close(params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, 1e-9));

    private static void Same(params (object? Expected, object? Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreSame(p.Expected, p.Actual));

    private static void Null(params object?[] values)
        => Array.ForEach(values, v => Assert.IsNull(v));

    private static void AssertSeq<T>(IEnumerable<T> actual, params T[] expected)
        => CollectionAssert.AreEqual(expected, actual.ToArray());

    private static void Contains(params (string Actual, string Fragment)[] checks)
        => Array.ForEach(checks, c => StringAssert.Contains(c.Actual, c.Fragment));

    [TestMethod]
    public void BeginSessionCreatesSelectedWholeVideoDefaultSegment()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        var seg = vm.Segments[0];
        Close((0.0, seg.StartSeconds), (Duration, seg.EndSeconds));
        Same((seg, vm.SelectedSegment), (seg, vm.Segments[0]));
        Eq(
            (1, vm.Segments.Count),
            (1, seg.Index),
            (1, seg.GenerationIndex),
            (1, seg.ColorSlot),
            ("0.000", vm.EditStartText),
            ("12.000", vm.EditEndText),
            ("撤销 (Ctrl+Z)", vm.UndoLabel),
            ("重做 (Ctrl+Y)", vm.RedoLabel),
            (false, vm.CanUndo),
            (false, vm.CanRedo),
            (0, ws.UndoDepth));
        Contains((vm.EditModeText, "已选中第 1 个片段（位置 1）"), (vm.SegmentCountText, "片段 1 个"));
        Assert.IsNotNull(ui.Segments);
        Eq((1, ui.Segments!.Count), (true, ui.Segments[0].IsSelected));
        Assert.IsNull(ui.DraftStart);
    }

    [TestMethod]
    public void SelectedIOAdjustsSnappedBoundsAndRejectsInvalidOrder()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        var seg = vm.Segments[0];
        Close((2.0, Start(ws, ui, 2.5)!.Value), (2.0, seg.StartSeconds), (Duration, seg.EndSeconds));
        Same((seg, vm.SelectedSegment));
        Eq(("2.000", vm.EditStartText), (true, vm.CanUndo));
        Contains((vm.EditMessage, "吸附"), (vm.EditMessage, "偏移"), (vm.UndoLabel, "调整第 1 个片段起点"));

        int depthAfterFirst = ws.UndoDepth; // 同一关键帧不产生新的撤销记录
        Close((2.0, Start(ws, ui, 2.0)!.Value));
        Eq((depthAfterFirst, ws.UndoDepth));
        StringAssert.Contains(vm.EditMessage, "未变化");
        Close((6.0, End(ws, ui, 5.6)!.Value), (6.0, seg.EndSeconds));
        Eq(("6.000", vm.EditEndText));
        Contains((vm.UndoLabel, "调整第 1 个片段终点"));

        Assert.IsNull(Start(ws, ui, 6.0)); // 起点吸附到 6.0 与终点相同（播放头在片段终点边界，I 仍调整）→ 拒绝并保留原值
        Close((2.0, seg.StartSeconds));
        Contains((vm.EditMessage, "不能晚于或等于"), (vm.EditMessage, "已保留原起点"));
        Eq((EditFeedbackSeverity.Warning, vm.EditMessageSeverity));

        Assert.IsNull(End(ws, ui, 1.0)); // 终点吸附到 0.0 早于起点 2.0 → 拒绝并保留原值
        Close((6.0, seg.EndSeconds));
        Contains((vm.EditMessage, "必须晚于起点"), (vm.EditMessage, "已保留原终点"));

        Close((Duration, End(ws, ui, 11.7)!.Value), (Duration, seg.EndSeconds)); // 终点近片尾吸附片尾
        StringAssert.Contains(vm.EditMessage, "片尾");
        Eq(("12.000", vm.EditEndText));
        Same((seg, vm.SelectedSegment));
        Assert.IsTrue(ui.Segments![0].IsSelected);
    }

    [TestMethod]
    public void SelectedIAdjustsEvenOutsideSegmentAndOnlyEscAllowsNewSegment()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        var seg = vm.Segments[0];
        Close((2.0, Start(ws, ui, 2.5)!.Value), (6.0, End(ws, ui, 5.6)!.Value));

        Assert.IsNull(Start(ws, ui, 8.0)); // 选中片段 [2,6]：播放头在终点之后按 I 仍只调整该片段（起点吸附 8.0 晚于终点 → 拒绝并保留原值）
        Close((2.0, seg.StartSeconds), (6.0, seg.EndSeconds));
        Same((seg, vm.SelectedSegment));
        Eq((1, vm.Segments.Count));
        Null(ws.PendingStart);
        StringAssert.Contains(vm.EditMessage, "不能晚于或等于");

        Close((0.0, Start(ws, ui, 0.5)!.Value), (0.0, seg.StartSeconds)); // 起点前按 I 也只调整该片段（可向左扩展），不会新建片段
        Same((seg, vm.SelectedSegment));
        Eq((1, vm.Segments.Count));
        Null(ws.PendingStart);

        ui.PlayheadSeconds = 2.0;
        Close((2.0, ws.SetStartForSelectedSegment()!.Value), (2.0, seg.StartSeconds));
        Same((seg, vm.SelectedSegment)); // 按钮「设为起点」同样调整选中片段

        Assert.IsTrue(ws.ClearSelection()); // Esc 取消选中后才能新建：I → 待定起点，O → 提交并回到未选中
        Null(vm.SelectedSegment);
        Close((8.0, Start(ws, ui, 8.0)!.Value), (8.0, ws.PendingStart!.Value));
        Eq((1, vm.Segments.Count));
        Close((10.0, End(ws, ui, 10.0)!.Value));
        Eq((2, vm.Segments.Count));
        Null(vm.SelectedSegment, ws.PendingStart);
        StringAssert.Contains(vm.EditMessage, "当前未选中");
    }

    [TestMethod]
    public void UnselectedIOCreatesOverlappingSegmentsAndReturnsToUnselected()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        Assert.IsTrue(ws.ClearSelection());
        Null(vm.SelectedSegment);
        StringAssert.Contains(vm.EditModeText, "未选中");
        Eq((false, ui.Segments![0].IsSelected), (false, ws.ClearSelection()));

        Assert.IsNull(End(ws, ui, 10.0)); // 无待定起点直接按 O → 忽略并提示
        Eq((1, vm.Segments.Count), (EditFeedbackSeverity.Warning, vm.EditMessageSeverity));
        StringAssert.Contains(vm.EditMessage, "先按 I");

        Close((2.0, Start(ws, ui, 2.5)!.Value), (2.0, ws.PendingStart!.Value), (2.0, ui.DraftStart!.Value)); // I 设待定起点（吸附到 2.0），尚未添加片段
        Eq((1, vm.Segments.Count), ("2.000", vm.EditStartText), ("待定", vm.EditEndText));
        Null(vm.SelectedSegment);
        StringAssert.Contains(vm.EditModeText, "待定起点");

        Close((10.0, End(ws, ui, 9.4)!.Value));
        Eq((2, vm.Segments.Count)); // O 提交：追加 [2,10]，与默认 [0,12] 重叠，提交后回到未选中
        var added = vm.Segments[1];
        Eq((2, added.Index), (2, added.GenerationIndex));
        Close((2.0, added.StartSeconds), (10.0, added.EndSeconds));
        Assert.IsTrue(added.StartSeconds < vm.Segments[0].EndSeconds && vm.Segments[0].StartSeconds < added.EndSeconds);
        Null(ws.PendingStart, vm.SelectedSegment, ui.DraftStart);
        Assert.IsFalse(ui.Segments!.Any(s => s.IsSelected));
        Contains((vm.EditMessage, "已添加第 2 个片段（位置 2）"), (vm.EditMessage, "当前未选中"));
        Eq((EditFeedbackSeverity.Success, vm.EditMessageSeverity), (2, ui.Segments!.Count));

        Close((6.0, Start(ws, ui, 6.0)!.Value)); // 无需 Esc 即可继续新建：终点早于待定起点 → 拒绝并保留待定起点
        Assert.IsNull(End(ws, ui, 4.0));
        Eq((2, vm.Segments.Count));
        Close((6.0, ws.PendingStart!.Value), (6.0, ui.DraftStart!.Value));
        StringAssert.Contains(vm.EditMessage, "必须晚于起点");

        Close((8.0, End(ws, ui, 8.0)!.Value));
        Eq((3, vm.Segments.Count)); // 重按 O 提交第三段 [6,8]，仍保持未选中
        Close((6.0, vm.Segments[2].StartSeconds), (8.0, vm.Segments[2].EndSeconds));
        Assert.IsNull(vm.SelectedSegment);

        Close((4.0, Start(ws, ui, 4.0)!.Value));
        Close((10.0, Start(ws, ui, 10.0)!.Value), (10.0, ws.PendingStart!.Value)); // 连续两次 I 重设待定起点；Esc 取消待定起点
        Eq((3, vm.Segments.Count));
        Assert.IsTrue(ws.ClearSelection());
        Null(ws.PendingStart, ui.DraftStart);
        Eq((3, vm.Segments.Count));
        StringAssert.Contains(vm.EditMessage, "取消待定起点");

        AssertSeq(vm.Segments.Select(s => s.ColorSlot), 1, 2, 3); // 配色：重叠片段色位互不相同，非重叠片段复用首选色
        Assert.IsTrue(ui.Segments!.Zip(vm.Segments, (range, seg) => range.ColorSlot == seg.ColorSlot).All(x => x));
    }

    [TestMethod]
    public void UndoRedoCoversAdjustAddDeleteAndNewOperationClearsRedo()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegment(ws, ui, 2.0, 6.0);
        var seg = vm.Segments[0];

        ws.SelectSegment(seg);
        Close((4.0, Start(ws, ui, 4.5)!.Value), (4.0, seg.StartSeconds));
        Contains((vm.UndoLabel, "调整第 2 个片段起点"));
        Assert.IsTrue(ws.Undo());
        Close((2.0, vm.Segments[0].StartSeconds));
        Same((vm.Segments[0], vm.SelectedSegment));
        Eq((true, vm.CanRedo));
        Contains((vm.RedoLabel, "调整第 2 个片段起点"));
        StringAssert.Contains(vm.EditMessage, "已撤销：调整第 2 个片段起点");
        Assert.IsTrue(ws.Redo());
        Close((4.0, vm.Segments[0].StartSeconds));
        Eq((false, vm.CanRedo));
        StringAssert.Contains(vm.EditMessage, "已重做：调整第 2 个片段起点");

        Close((10.0, End(ws, ui, 9.5)!.Value), (10.0, vm.Segments[0].EndSeconds)); // 调整终点后撤销
        Assert.IsTrue(ws.Undo());
        Close((6.0, vm.Segments[0].EndSeconds));
        Eq((true, vm.CanRedo));

        ws.ClearSelection();
        Assert.IsNotNull(Start(ws, ui, 8.0));
        Assert.IsNotNull(End(ws, ui, 10.0)); // 新操作清空重做栈，但保留之前的撤销记录
        Eq((false, vm.CanRedo), (false, ws.Redo()));
        StringAssert.Contains(vm.EditMessage, "没有可重做");
        Eq((2, vm.Segments.Count));
        Contains((vm.UndoLabel, "新增第 3 个片段"));

        Assert.IsTrue(ws.Undo()); // 撤销新增：恢复未选中与待定起点（提交前状态），生成序号与列表回到两步前
        Eq((1, vm.Segments.Count));
        Close((8.0, ws.PendingStart!.Value), (8.0, ui.DraftStart!.Value));
        StringAssert.Contains(vm.EditMessage, "已撤销：新增第 3 个片段");
        Assert.IsTrue(ws.ClearSelection());
        Assert.IsTrue(ws.Undo()); // 清空待定后继续撤销：终点的撤销记录已被新操作移入重做栈并清空，栈顶回到调整起点
        Close((6.0, vm.Segments[0].EndSeconds), (2.0, vm.Segments[0].StartSeconds));
        Assert.IsTrue(ws.Undo());
        Eq((0, vm.Segments.Count)); // 撤销新增 → 0 段
        Assert.IsTrue(ws.Undo());
        Eq((1, vm.Segments.Count), (false, ws.Undo()));
        StringAssert.Contains(vm.EditMessage, "没有可撤销"); // 撤销清空 → 恢复默认整片片段
    }

    [TestMethod]
    public void SegmentCountTextFlagsOverlapBecauseExportRepeatsOverlappedContent()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegments(ws, ui, (2.0, 6.0), (8.0, 10.0));
        StringAssert.Contains(vm.SegmentCountText, "片段 2 个");
        Assert.IsFalse(vm.SegmentCountText.Contains("含重叠"), vm.SegmentCountText);
        AddSegment(ws, ui, 4.0, 9.0); // 与原第 1 段重叠：导出会重复这段内容，计数栏给出提示
        StringAssert.Contains(vm.SegmentCountText, "含重叠（导出会重复）");
    }

    [TestMethod]
    public void UndoStackIsBoundedAtMaxUndoSteps()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        for (int i = 0; i < EditWorkspace.MaxUndoSteps + 5; i++)
            AddSegment(ws, ui, 2.0, 4.0);
        Eq((EditWorkspace.MaxUndoSteps + 5, vm.Segments.Count), (EditWorkspace.MaxUndoSteps, ws.UndoDepth));
        for (int i = 0; i < EditWorkspace.MaxUndoSteps; i++)
            Assert.IsTrue(ws.Undo(), $"第 {i + 1} 次撤销应成功");
        Eq((5, vm.Segments.Count), (false, ws.Undo()));
        StringAssert.Contains(vm.EditMessage, "没有可撤销");
    }

    [TestMethod]
    public void DeleteSelectedEntersUndoStackRestoresIndexSelectionAndRedo()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegments(ws, ui, (2.0, 6.0), (4.0, 8.0), (8.0, 10.0));
        Eq((3, vm.Segments.Count));

        Assert.IsNull(vm.SelectedSegment); // 新建片段后回到未选中；未选中删除被拒绝
        Assert.IsFalse(ws.ClearSelection());
        Assert.IsFalse(ws.RemoveSelectedSegment());
        StringAssert.Contains(vm.EditMessage, "请先选中");
        Eq((3, vm.Segments.Count));

        ws.SelectSegment(vm.Segments[1]);
        Same((vm.Segments[1], vm.SelectedSegment));
        Assert.IsTrue(ui.Segments![1].IsSelected);
        Assert.IsTrue(ws.RemoveSelectedSegment()); // 选中第 2 段并删除
        Eq((2, vm.Segments.Count), (1, vm.Segments[0].Index), (2, vm.Segments[1].Index), (true, vm.CanUndo));
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 4);
        Assert.IsNull(vm.SelectedSegment);
        Contains((vm.UndoLabel, "删除第 3 个片段"), (vm.EditMessage, "已删除第 3 个片段"), (vm.EditMessage, "可撤销"));
        Assert.IsFalse(ui.Segments!.Any(s => s.IsSelected));

        Assert.IsTrue(ws.Undo()); // 撤销：插回原位置并恢复选中态与原生成序号
        Eq((3, vm.Segments.Count), (true, vm.CanRedo));
        AssertSeq(vm.Segments.Select(s => s.Index), 1, 2, 3);
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 4);
        var restored = vm.Segments[1];
        Close((4.0, restored.StartSeconds), (8.0, restored.EndSeconds));
        Same((restored, vm.SelectedSegment));
        Assert.IsTrue(ui.Segments![1].IsSelected);
        Contains((vm.RedoLabel, "删除第 3 个片段"));
        StringAssert.Contains(vm.EditMessage, "已撤销：删除第 3 个片段");

        Assert.IsTrue(ws.Redo()); // 重做：再次删除，回到未选中
        Eq((2, vm.Segments.Count), (false, vm.CanRedo));
        Assert.IsNull(vm.SelectedSegment);
        StringAssert.Contains(vm.EditMessage, "已重做：删除第 3 个片段");

        Assert.IsTrue(ws.Undo());
        AddSegment(ws, ui, 6.0, 8.0); // 再次撤销后用新的片段操作清空重做栈；生成序号不回填空号
        Eq((false, vm.CanRedo), (4, vm.Segments.Count), (5, vm.Segments[3].GenerationIndex), (4, vm.Segments[3].Index));

        ws.ClearSegments(); // 清空可撤销并回到未选中；撤销后恢复片段列表
        Eq((0, vm.Segments.Count), (true, vm.CanUndo), (0, ui.Segments!.Count));
        Assert.IsNull(vm.SelectedSegment);
        StringAssert.Contains(vm.EditModeText, "未选中");
        StringAssert.Contains(vm.EditMessage, "已清空片段列表（4 段，可撤销）");
        Assert.IsTrue(ws.Undo());
        Eq((4, vm.Segments.Count));
        StringAssert.Contains(vm.EditMessage, "已撤销：清空全部 4 个片段");
    }

    [TestMethod]
    public void KeyframesNotReadyBlocksStartEndUntilReady()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        vm.KeyframesReady = false;
        Assert.IsNull(Start(ws, ui, 2.5));
        StringAssert.Contains(vm.EditMessage, "关键帧仍在补齐中");
        Assert.IsNull(End(ws, ui, 2.5));
        StringAssert.Contains(vm.EditMessage, "关键帧仍在补齐中");
        Eq((1, vm.Segments.Count), (EditFeedbackSeverity.Warning, vm.EditMessageSeverity));
        Assert.IsNull(ws.PendingStart);
        vm.KeyframesReady = true;
        Close((2.0, Start(ws, ui, 2.5)!.Value), (2.0, vm.Segments[0].StartSeconds));
    }

    [TestMethod]
    public void DefaultSegmentStartRepairedToFirstKeyframeOnlyWhenCompleteAndUntouched()
    {
        var ws = NewWorkspace(out var vm, out var ui, 12.0, Array.Empty<double>());
        Eq((1, vm.Segments.Count));
        Close((0.0, vm.Segments[0].StartSeconds), (12.0, vm.Segments[0].EndSeconds));
        ws.SetKeyframes([2.0, 4.0, 10.0], complete: false);
        Close((0.0, vm.Segments[0].StartSeconds)); // 未补齐：不对齐
        ws.SetKeyframes([2.0, 4.0, 10.0], complete: true); // 补齐完成：默认起点对齐到首关键帧 2.0，仍保持选中
        Close((2.0, vm.Segments[0].StartSeconds), (12.0, vm.Segments[0].EndSeconds));
        Same((vm.Segments[0], vm.SelectedSegment));
        StringAssert.Contains(vm.EditModeText, "已选中第 1 个片段（位置 1）");
        var ws2 = NewWorkspace(out var vm2, out var ui2, 12.0, [2.0, 4.0, 10.0]); // 已改动过的默认片段不再被修复
        Close((4.0, Start(ws2, ui2, 4.0)!.Value));
        ws2.SetKeyframes([2.0, 4.0, 10.0], complete: true);
        Close((4.0, vm2.Segments[0].StartSeconds));
    }

    [TestMethod]
    public void SplitAtPlayheadSplitsContainingClipAndKeepsGenerationOrderAndSelection()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegments(ws, ui, (0.0, 4.0), (4.0, 8.0), (8.0, 12.0)); // 默认整片片段已消耗生成序号 1；清空不清历史最大值 → 新建三段为 g2/g3/g4
        Eq((3, vm.Segments.Count));
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 4);
        var target = vm.Segments[1];
        ws.SelectSegment(target);
        Same((target, vm.SelectedSegment));

        ui.PlayheadSeconds = 5.6;
        var right = ws.SplitAtPlayhead(); // 光标在选中的第 3 个片段（位置 2）内：5.6 → 吸附关键帧 6.0
        Assert.IsNotNull(right);
        Eq(
            (4, vm.Segments.Count),
            (5, right!.GenerationIndex),
            (EditFeedbackSeverity.Success, vm.EditMessageSeverity),
            (4, ui.Segments!.Count),
            (true, vm.CanUndo));
        AssertSeq(vm.Segments.Select(s => s.Index), 1, 2, 3, 4);
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 5, 4);
        Same((target, vm.Segments[1]), (right, vm.Segments[2]), (target, vm.SelectedSegment));
        Close((4.0, target.StartSeconds), (6.0, target.EndSeconds), (6.0, right.StartSeconds), (8.0, right.EndSeconds));
        Contains(
            (vm.EditModeText, "已选中第 3 个片段（位置 2）"),
            (vm.EditMessage, "分割为第 3 个片段（位置 2）与第 5 个片段（位置 3）"),
            (vm.UndoLabel, "分割第 3 个片段"));
        Assert.IsNull(ui.DraftStart);
        AssertSeq(ui.Segments.Select(s => s.Index), 1, 2, 3, 4);
        Eq((true, ui.Segments[1].IsSelected), (false, ui.Segments[2].IsSelected));

        Assert.IsTrue(ws.Undo()); // 撤销分割：回到 3 段与选中态；重做恢复 4 段
        Eq((3, vm.Segments.Count));
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 4);
        Close((4.0, vm.Segments[1].StartSeconds), (8.0, vm.Segments[1].EndSeconds));
        Assert.IsTrue(ws.Redo());
        Eq((4, vm.Segments.Count));
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 5, 4);

        // 选中片段不包含光标时：分割光标所在的最靠前片段，选中态按身份保留
        var ws2 = NewWorkspace(out var vm2, out var ui2);
        ws2.ClearSegments();
        AddSegments(ws2, ui2, (0.0, 4.0), (8.0, 12.0));
        var first = vm2.Segments[0];
        var second = vm2.Segments[1];
        ws2.SelectSegment(first);
        ui2.PlayheadSeconds = 9.4; // 吸附 10.0，落在 second [8,12] 内
        var right2 = ws2.SplitAtPlayhead();
        Assert.IsNotNull(right2);
        Eq((3, vm2.Segments.Count), (2, second.Index), (4, right2!.GenerationIndex), (3, right2.Index));
        Same((first, vm2.SelectedSegment));
        Close(
            (0.0, first.StartSeconds),
            (4.0, first.EndSeconds),
            (8.0, second.StartSeconds),
            (10.0, second.EndSeconds),
            (10.0, right2.StartSeconds),
            (12.0, right2.EndSeconds));
    }

    [TestMethod]
    public void SplitAtPlayheadRejectsBoundaryOutsideNonKeyframeAndNotReady()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegment(ws, ui, 2.0, 8.0);
        Eq((1, vm.Segments.Count)); // g2（g1 为默认片段）

        ui.PlayheadSeconds = 2.0;
        Assert.IsNull(ws.SplitAtPlayhead()); // 光标吸附到片段边界 → 拒绝
        Eq((1, vm.Segments.Count), (EditFeedbackSeverity.Warning, vm.EditMessageSeverity));
        StringAssert.Contains(vm.EditMessage, "边界重合");

        ui.PlayheadSeconds = 0.0;
        Assert.IsNull(ws.SplitAtPlayhead());
        Eq((1, vm.Segments.Count));
        StringAssert.Contains(vm.EditMessage, "不在任何片段内部"); // 光标不在任何片段内部 → 拒绝

        vm.KeyframesReady = false;
        ui.PlayheadSeconds = 4.0;
        Assert.IsNull(ws.SplitAtPlayhead()); // 光标处非关键帧：吸附后落在片段内有效关键帧才分割；关键帧未就绪时拦截
        StringAssert.Contains(vm.EditMessage, "关键帧仍在补齐中");
        Eq((1, vm.Segments.Count));

        vm.KeyframesReady = true;
        ui.PlayheadSeconds = 5.5;
        var right = ws.SplitAtPlayhead(); // 吸附 6.0
        Assert.IsNotNull(right);
        Close((6.0, right!.StartSeconds));
        Eq((3, right.GenerationIndex));
        StringAssert.Contains(vm.EditMessage, "已吸附");

        ws.ClearSegments();
        ui.PlayheadSeconds = 4.0;
        Assert.IsNull(ws.SplitAtPlayhead());
        StringAssert.Contains(vm.EditMessage, "没有可分割的片段"); // 无片段时提示先添加
    }

    [TestMethod]
    public void MoveSegmentAndSortByStartTimeRecomputePositionsKeepGenerationAndSelection()
    {
        var ws = NewWorkspace(out var vm, out var ui);
        ws.ClearSegments();
        AddSegments(ws, ui, (8.0, 10.0), (2.0, 4.0), (4.0, 6.0));
        Eq((3, vm.Segments.Count));
        AssertSeq(vm.Segments.Select(s => s.StartSeconds), 8.0, 2.0, 4.0);
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 4);
        AssertSeq(vm.Segments.Select(s => s.Index), 1, 2, 3);

        var selected = vm.Segments[1];
        ws.SelectSegment(selected);
        Assert.IsTrue(ws.MoveSegmentAt(0, 2)); // 生成序号 3（开始 2.0）当前在位置 2；生成序号 2（开始 8.0）拖到末尾
        AssertSeq(vm.Segments.Select(s => s.StartSeconds), 2.0, 4.0, 8.0);
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 3, 4, 2);
        AssertSeq(vm.Segments.Select(s => s.Index), 1, 2, 3);
        Same((selected, vm.SelectedSegment));
        Eq((1, selected.Index), (EditFeedbackSeverity.Success, vm.EditMessageSeverity), (1, ui.Segments!.Count(s => s.IsSelected)));
        StringAssert.Contains(vm.EditMessage, "已将第 2 个片段拖到位置 3");
        AssertSeq(ui.Segments!.Select(s => s.Start), 2.0, 4.0, 8.0);
        Assert.IsTrue(ui.Segments![0].IsSelected);
        StringAssert.Contains(vm.UndoLabel, "调整第 2 个片段位置");

        Assert.IsTrue(ws.Undo()); // 撤销拖拽恢复原顺序与选中
        AssertSeq(vm.Segments.Select(s => s.StartSeconds), 8.0, 2.0, 4.0);
        Same((vm.SelectedSegment, vm.Segments[1]));
        Assert.IsTrue(ws.Redo());
        Eq((false, ws.MoveSegmentAt(1, 1)), (false, ws.MoveSegmentAt(-1, 0)), (false, ws.MoveSegmentAt(0, 5))); // 无效拖拽/越界被忽略

        Assert.IsTrue(ws.MoveSegmentAt(2, 0)); // 移回乱序再按开始时间重排
        AssertSeq(vm.Segments.Select(s => s.StartSeconds), 8.0, 2.0, 4.0);
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 2, 3, 4);
        Assert.IsTrue(ws.SortSegmentsByStartTime());
        AssertSeq(vm.Segments.Select(s => s.StartSeconds), 2.0, 4.0, 8.0);
        AssertSeq(vm.Segments.Select(s => s.GenerationIndex), 3, 4, 2);
        AssertSeq(vm.Segments.Select(s => s.Index), 1, 2, 3);
        Same((vm.SelectedSegment, vm.Segments[0]));
        StringAssert.Contains(vm.EditMessage, "已按开始时间重排：共 3 个片段");
        AssertSeq(ui.Segments!.Select(s => s.Start), 2.0, 4.0, 8.0);

        int depthBefore = ws.UndoDepth;
        Assert.IsTrue(ws.SortSegmentsByStartTime());
        StringAssert.Contains(vm.EditMessage, "顺序未变化");
        Eq((depthBefore, ws.UndoDepth)); // 已有序时仍成功并反馈“顺序未变化”，且不新增撤销记录

        ws.ClearSegments();
        Assert.IsFalse(ws.SortSegmentsByStartTime());
        StringAssert.Contains(vm.EditMessage, "没有可重排的片段"); // 空列表提示
    }
}
