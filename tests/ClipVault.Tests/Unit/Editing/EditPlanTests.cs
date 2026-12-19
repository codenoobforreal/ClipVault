using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>剪辑规划 module：片段增删重排、裁剪点校验、片尾规范化、生成/排列序号分离、拖拽/按时间重排、光标处分割、导出前置校验与快照独立性。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EditPlanTests
{
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 10.0];
    private const double Duration = 12.0;

    [TestMethod]
    public void BeginResetsContextSegmentsAndKeyframes()
    {
        var plan = Planned();
        plan.TryAddSegment(0.0, 2.0, out var previous, out _);
        Eq((1, previous!.GenerationIndex));
        plan.Begin(@"C:\videos\next.mp4", 30);
        Eq((@"C:\videos\next.mp4", plan.OriginalPath), (30.0, plan.Duration), (0, plan.Keyframes.Count), (0, plan.SegmentCount));
        Assert.IsFalse(plan.HasSegments);
        plan.SetKeyframes(Keyframes); // 新会话生成序号从 1 重新开始
        Eq((1, Add(plan, 2.0, 4.0).GenerationIndex), (1, plan.Segments[0].Index));
    }

    [TestMethod]
    public void TryAddSegmentValidatesSnapsEndToDurationAndNumbersSequentially()
    {
        var plan = Planned();
        var first = Add(plan, 2.0, 11.995);
        Close((Duration, first.EndSeconds));
        Eq((1, first.Index), (1, first.GenerationIndex));
        var second = Add(plan, 4.0, 10.0);
        Eq((2, second.Index), (2, second.GenerationIndex), (2, plan.SegmentCount));
        Close((16.0, plan.TotalDurationSeconds));
        RejectsAdd(plan, 2.5, 10.0, "不在关键帧");
        Eq((2, plan.SegmentCount));
    }

    [TestMethod]
    public void RemoveAtRenumbersAndIgnoresOutOfRange()
    {
        var plan = Planned();
        AddAll(plan, (2.0, 4.0), (4.0, 10.0), (10.0, 12.0));
        Assert.IsTrue(plan.RemoveAt(1));
        Eq((2, plan.SegmentCount), (2.0, plan.Segments[0].StartSeconds), (10.0, plan.Segments[1].StartSeconds));
        AssertLayout(plan, [1, 2], [1, 3]);
        Eq((false, plan.RemoveAt(-1)), (false, plan.RemoveAt(5)));
    }

    [TestMethod]
    public void GenerationIndexIsMonotonicNeverReusedAndUnaffectedByClear()
    {
        var plan = Planned();
        var segs = AddAll(plan, (2.0, 4.0), (4.0, 10.0), (10.0, 12.0));
        Eq((1, segs[0].GenerationIndex), (2, segs[1].GenerationIndex), (3, segs[2].GenerationIndex));
        Assert.IsTrue(plan.RemoveAt(1));
        var g4 = Add(plan, 4.0, 10.0); // 删除中间段后新增：不回填空号
        Eq((4, g4.GenerationIndex), (3, g4.Index));
        plan.InsertAt(1, Segment(4, 10, generation: 2)); // 撤销删除式插回保留原生成序号，且不降低历史最大值
        Eq((2, plan.Segments[1].GenerationIndex), (4, plan.Segments[3].GenerationIndex), (5, Add(plan, 10.0, 12.0).GenerationIndex));
        plan.Clear();
        Eq((6, Add(plan, 2.0, 4.0).GenerationIndex)); // 清空（同一会话）不重置历史最大值
    }

    [TestMethod]
    public void GenerationOverflowRefusesAddAndSplitWithoutReuse()
    {
        var plan = Planned();
        plan.InsertAt(0, Segment(0, 10, generation: int.MaxValue)); // 通过插回占位片段把历史最大值抬到 int.MaxValue
        RejectsAdd(plan, 10.0, 12.0, "上限");
        int countBefore = plan.SegmentCount;
        RejectsSplit(plan, 0, 2.0, "上限");
        Eq((countBefore, plan.SegmentCount), (int.MaxValue, plan.Segments[0].GenerationIndex));
    }

    [TestMethod]
    public void AddPlannedSegmentsRenumbersAndSnapshotIsIndependent()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddPlannedSegment(Segment(2, 4, index: 99), out _));
        Assert.IsTrue(plan.TryAddPlannedSegment(Segment(4, 10, index: 99, path: "b.mp4"), out _));
        var snapshot = plan.Snapshot();
        Eq((1, snapshot[0].Index), (2, snapshot[1].Index), (1, snapshot[0].GenerationIndex), (2, snapshot[1].GenerationIndex));
        snapshot[0].EndSeconds = 99;
        plan.Clear();
        Eq((0, plan.SegmentCount), (99.0, snapshot[0].EndSeconds));
    }

    [TestMethod]
    public void MoveSegmentChangesOnlyArrangementOrderAndIgnoresInvalidPositions()
    {
        var plan = Planned();
        var segs = AddAll(plan, (2.0, 4.0), (4.0, 10.0), (10.0, 12.0));
        Assert.IsTrue(plan.MoveSegment(2, 0)); // 把末尾移到开头：排列序号重算，生成序号不变
        Same((segs[2], plan.Segments[0]), (segs[0], plan.Segments[1]), (segs[1], plan.Segments[2]));
        AssertLayout(plan, [1, 2, 3], [3, 1, 2]);
        Assert.IsTrue(plan.MoveSegment(0, 2)); // 把开头移到末尾
        Same((segs[0], plan.Segments[0]), (segs[1], plan.Segments[1]), (segs[2], plan.Segments[2]));
        AssertSeq(plan.Segments.Select(s => s.Index), 1, 2, 3);
        Eq((false, plan.MoveSegment(1, 1)), (false, plan.MoveSegment(-1, 0)), (false, plan.MoveSegment(0, 3)));
        Same((segs[0], plan.Segments[0]), (segs[1], plan.Segments[1]), (segs[2], plan.Segments[2]));
    }

    [TestMethod]
    public void SortByStartTimeUsesGenerationTieBreakAndIsIdempotent()
    {
        var plan = Planned();
        plan.SetKeyframes([0.0, 2.0, 4.0, 6.0, 8.0, 10.0]);
        var segs = AddAll(plan, (8.0, 10.0), (2.0, 6.0), (2.0, 4.0), (4.0, 10.0)); // 先乱序添加：[8,10] g1、[2,6] g2、[2,4] g3（允许重叠）、[4,10] g4
        Assert.IsTrue(plan.SortByStartTime());
        Same((segs[1], plan.Segments[0]), (segs[2], plan.Segments[1]), (segs[3], plan.Segments[2]), (segs[0], plan.Segments[3]));
        AssertLayout(plan, [1, 2, 3, 4], [2, 3, 4, 1]);
        Assert.IsFalse(plan.SortByStartTime());
        var snapshot = plan.Snapshot(); // 快照保持当前排列顺序与生成序号
        Eq((2, snapshot[0].GenerationIndex), (1, snapshot[3].GenerationIndex));
    }

    [TestMethod]
    public void TrySplitSegmentKeepsLeftGenerationAllocatesRightAndValidatesBoundsAndKeyframes()
    {
        var plan = Planned();
        var original = Add(plan, 0.0, 12.0);
        Eq((1, original.GenerationIndex));
        // 非关键帧、边界与越界均被拒绝，且不消耗生成序号
        RejectsSplit(plan, 0, 2.5, "不在关键帧");
        RejectsSplit(plan, 0, 0.0, "内部");
        RejectsSplit(plan, 0, 12.0, "内部");
        RejectsSplit(plan, 5, 2.0, "片段不存在");
        Eq((1, plan.SegmentCount));
        Assert.IsTrue(plan.TrySplitSegment(0, 4.0, out var right, out string splitError), splitError); // 合法分割：前半保留生成序号 1，后半新生成序号 2 紧随其后
        Assert.IsNotNull(right);
        Eq((2, plan.SegmentCount), (1, plan.Segments[0].GenerationIndex), (1, plan.Segments[0].Index), (2, right!.GenerationIndex), (2, right.Index));
        Same((original, plan.Segments[0]), (right, plan.Segments[1]));
        Close((0.0, plan.Segments[0].StartSeconds), (4.0, plan.Segments[0].EndSeconds), (4.0, right.StartSeconds), (12.0, right.EndSeconds));
        Assert.IsTrue(plan.TrySplitSegment(0, 2.0, out var middle, out _)); // 再次分割前半段（关键帧 2.0）：前半 g1、新 g3、原后半 g2 顺延到位置 3
        Eq((3, plan.SegmentCount), (3, middle!.GenerationIndex), (2, plan.Segments[2].GenerationIndex));
        Close((0.0, plan.Segments[0].StartSeconds), (2.0, plan.Segments[0].EndSeconds), (2.0, plan.Segments[1].StartSeconds), (4.0, plan.Segments[1].EndSeconds),
            (4.0, plan.Segments[2].StartSeconds), (12.0, plan.Segments[2].EndSeconds));
        AssertLayout(plan, [1, 2, 3], [1, 3, 2]);
    }

    [TestMethod]
    public void EnsureExportableRejectsMissingContextSegmentsAndInvalidCuts()
    {
        Contains((ThrowsEnsureExportable(new EditPlan()), "请先进入剪辑台"), (ThrowsEnsureExportable(Planned()), "没有可导出的片段"));
        var invalid = Planned();
        Assert.IsTrue(invalid.TryAddPlannedSegment(Segment(2.5, 4), out _));
        Contains((ThrowsEnsureExportable(invalid), "片段 1 裁剪点非法"));
        var valid = Planned();
        Add(valid, 2.0, 12.0);
        valid.EnsureExportable();
    }

    [TestMethod]
    public void SnapStartAndEndHandleNegativeNanAndMissingKeyframes()
    {
        var plan = Planned();
        Close((0.0, plan.SnapStart(-5)!.Value.Time), (0.0, plan.SnapStart(double.NaN)!.Value.Time), (0.0, plan.SnapEnd(double.NaN)!.Value.Time));
        plan.SetKeyframes([]);
        Null(plan.SnapStart(1), plan.SnapEnd(1));
    }

    [TestMethod]
    public void TryUpdateSegmentValidatesAllowsOverlapAndNormalizesEnd()
    {
        var plan = Planned();
        AddAll(plan, (0.0, 12.0), (4.0, 10.0));
        Assert.IsTrue(plan.TryUpdateSegment(1, 2.0, 11.995, out var updateError), updateError); // 允许与已有片段重叠；终点近片尾规范化为时长
        Close((2.0, plan.Segments[1].StartSeconds), (Duration, plan.Segments[1].EndSeconds));
        RejectsUpdate(plan, 1, 6.0, 6.0, "起点必须早于终点");
        RejectsUpdate(plan, 1, 8.0, 4.0, "起点必须早于终点"); // 起点必须早于终点
        Close((2.0, plan.Segments[1].StartSeconds), (Duration, plan.Segments[1].EndSeconds));
        RejectsUpdate(plan, 1, 2.5, 10.0, "不在关键帧上");
        RejectsUpdate(plan, 1, 2.0, 5.5, "终点", "不在关键帧上"); // 非关键帧起点 / 终点被拒绝
        RejectsUpdate(plan, -1, 0.0, 2.0, "片段不存在");
        Assert.IsFalse(plan.TryUpdateSegment(5, 0.0, 2.0, out _)); // 越界下标
        Close((2.0, plan.Segments[1].StartSeconds), (Duration, plan.Segments[1].EndSeconds));
    }

    [TestMethod]
    public void InsertAtRestoresPositionAndRenumbers()
    {
        var plan = Planned();
        AddAll(plan, (2.0, 4.0), (4.0, 10.0), (10.0, 12.0));
        Assert.IsTrue(plan.RemoveAt(1));
        plan.InsertAt(1, Segment(4, 10, index: 99, generation: 2));
        AssertSeq(plan.Segments.Select(s => s.Index), 1, 2, 3);
        Eq((2.0, plan.Segments[0].StartSeconds), (4.0, plan.Segments[1].StartSeconds), (10.0, plan.Segments[1].EndSeconds), (10.0, plan.Segments[2].StartSeconds));
        plan.Clear();
        plan.InsertAt(99, Segment(2, 4, index: 7, generation: 5, path: "b.mp4"));
        plan.InsertAt(-5, Segment(0, 2, index: 7, generation: 6, path: "c.mp4"));
        Eq((2, plan.SegmentCount), (0.0, plan.Segments[0].StartSeconds), (2.0, plan.Segments[1].StartSeconds));
        AssertSeq(plan.Segments.Select(s => s.Index), 1, 2);
    }

    private static EditPlan Planned()
    {
        var plan = new EditPlan();
        plan.Begin(@"C:\videos\source.mp4", Duration);
        plan.SetKeyframes(Keyframes);
        return plan;
    }

    private static ClipSegment Add(EditPlan plan, double start, double end)
    {
        Assert.IsTrue(plan.TryAddSegment(start, end, out var segment, out var error), error);
        Assert.IsNotNull(segment);
        return segment!;
    }

    private static ClipSegment[] AddAll(EditPlan plan, params (double Start, double End)[] ranges)
        => ranges.Select(r => Add(plan, r.Start, r.End)).ToArray();

    private static ClipSegment Segment(double start, double end, int index = 0, int generation = 0, string path = "a.mp4")
        => new()
        {
            SourcePath = path,
            StartSeconds = start,
            EndSeconds = end,
            Index = index,
            GenerationIndex = generation,
        };

    private static string ThrowsEnsureExportable(EditPlan plan)
        => Assert.ThrowsExactly<InvalidOperationException>(plan.EnsureExportable).Message;

    private static void RejectsAdd(EditPlan plan, double start, double end, string expectedError)
    {
        Assert.IsFalse(plan.TryAddSegment(start, end, out var segment, out string error));
        Null(segment);
        StringAssert.Contains(error, expectedError);
    }

    private static void RejectsSplit(EditPlan plan, int index, double time, string expectedError)
    {
        Assert.IsFalse(plan.TrySplitSegment(index, time, out var segment, out string error));
        Null(segment);
        StringAssert.Contains(error, expectedError);
    }

    private static void RejectsUpdate(EditPlan plan, int index, double start, double end, params string[] fragments)
    {
        Assert.IsFalse(plan.TryUpdateSegment(index, start, end, out string error));
        Array.ForEach(fragments, f => StringAssert.Contains(error, f));
    }

    private static void AssertLayout(EditPlan plan, int[] indices, int[] generations)
    {
        AssertSeq(plan.Segments.Select(s => s.Index), indices);
        AssertSeq(plan.Segments.Select(s => s.GenerationIndex), generations);
    }

    private static void AssertSeq<T>(IEnumerable<T> actual, params T[] expected)
        => CollectionAssert.AreEqual(expected, actual.ToArray());

    private static void Eq(params (object? Expected, object? Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual));

    private static void Close(params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, 1e-9));

    private static void Same(params (object? Expected, object? Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreSame(p.Expected, p.Actual));

    private static void Null(params object?[] values)
        => Array.ForEach(values, v => Assert.IsNull(v));

    private static void Contains(params (string Actual, string Fragment)[] checks)
        => Array.ForEach(checks, c => StringAssert.Contains(c.Actual, c.Fragment));
}
