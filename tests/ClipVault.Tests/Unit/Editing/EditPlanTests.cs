using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>剪辑规划 module：片段增删重排、裁剪点校验、片尾规范化、生成/排列序号分离、拖拽/按时间重排、光标处分割、导出前置校验与快照独立性。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class EditPlanTests
{
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 10.0];
    private static readonly int[] ExpectedIndices = [1, 2];
    private static readonly int[] ThreeIndices = [1, 2, 3];
    private static readonly int[] Generation13 = [1, 3];
    private static readonly int[] Generation312 = [3, 1, 2];
    private static readonly int[] IndicesFour = [1, 2, 3, 4];
    private static readonly int[] Generation2341 = [2, 3, 4, 1];
    private static readonly int[] Generation132 = [1, 3, 2];
    private const double Duration = 12.0;

    [TestMethod]
    public void BeginResetsContextSegmentsAndKeyframes()
    {
        var plan = Planned();
        plan.TryAddSegment(0.0, 2.0, out var previous, out _);
        Assert.AreEqual(1, previous!.GenerationIndex);
        plan.Begin(@"C:\videos\next.mp4", 30);
        Assert.AreEqual(@"C:\videos\next.mp4", plan.OriginalPath);
        Assert.AreEqual(30, plan.Duration);
        Assert.AreEqual(0, plan.Keyframes.Count);
        Assert.AreEqual(0, plan.SegmentCount);
        Assert.IsFalse(plan.HasSegments);

        // 新会话生成序号从 1 重新开始
        plan.SetKeyframes(Keyframes);
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out var first, out _));
        Assert.AreEqual(1, first!.GenerationIndex);
        Assert.AreEqual(1, first.Index);
    }

    [TestMethod]
    public void TryAddSegmentValidatesSnapsEndToDurationAndNumbersSequentially()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(2.0, 11.995, out var first, out var error), error);
        Assert.IsNotNull(first);
        Assert.AreEqual(Duration, first!.EndSeconds, 1e-9);
        Assert.AreEqual(1, first.Index);
        Assert.AreEqual(1, first.GenerationIndex);

        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out var second, out error), error);
        Assert.AreEqual(2, second!.Index);
        Assert.AreEqual(2, second.GenerationIndex);
        Assert.AreEqual(2, plan.SegmentCount);
        Assert.AreEqual(16.0, plan.TotalDurationSeconds, 1e-9);

        Assert.IsFalse(plan.TryAddSegment(2.5, 10.0, out var rejected, out error));
        Assert.IsNull(rejected);
        StringAssert.Contains(error, "不在关键帧");
        Assert.AreEqual(2, plan.SegmentCount);
    }

    [TestMethod]
    public void RemoveAtRenumbersAndIgnoresOutOfRange()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out _, out _));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out _, out _));
        Assert.IsTrue(plan.TryAddSegment(10.0, 12.0, out _, out _));

        Assert.IsTrue(plan.RemoveAt(1));
        Assert.AreEqual(2, plan.SegmentCount);
        CollectionAssert.AreEqual(ExpectedIndices, plan.Segments.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(Generation13, plan.Segments.Select(s => s.GenerationIndex).ToArray());
        Assert.AreEqual(2.0, plan.Segments[0].StartSeconds);
        Assert.AreEqual(10.0, plan.Segments[1].StartSeconds);
        Assert.IsFalse(plan.RemoveAt(-1));
        Assert.IsFalse(plan.RemoveAt(5));
    }

    [TestMethod]
    public void GenerationIndexIsMonotonicNeverReusedAndUnaffectedByClear()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out var g1, out _));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out var g2, out _));
        Assert.IsTrue(plan.TryAddSegment(10.0, 12.0, out var g3, out _));
        Assert.AreEqual(1, g1!.GenerationIndex);
        Assert.AreEqual(2, g2!.GenerationIndex);
        Assert.AreEqual(3, g3!.GenerationIndex);

        // 删除中间段后新增：不回填空号
        Assert.IsTrue(plan.RemoveAt(1));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out var g4, out _));
        Assert.AreEqual(4, g4!.GenerationIndex);
        Assert.AreEqual(3, g4.Index);

        // 撤销删除式插回保留原生成序号，且不降低历史最大值
        plan.InsertAt(1, new ClipSegment { SourcePath = "a.mp4", StartSeconds = 4, EndSeconds = 10, GenerationIndex = 2 });
        Assert.AreEqual(2, plan.Segments[1].GenerationIndex);
        Assert.AreEqual(4, plan.Segments[3].GenerationIndex);
        Assert.IsTrue(plan.TryAddSegment(10.0, 12.0, out var g5, out _));
        Assert.AreEqual(5, g5!.GenerationIndex);

        // 清空（同一会话）不重置历史最大值
        plan.Clear();
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out var g6, out _));
        Assert.AreEqual(6, g6!.GenerationIndex);
    }

    [TestMethod]
    public void GenerationOverflowRefusesAddAndSplitWithoutReuse()
    {
        var plan = Planned();
        // 通过插回占位片段把历史最大值抬到 int.MaxValue
        plan.InsertAt(0, new ClipSegment { SourcePath = "a.mp4", StartSeconds = 0, EndSeconds = 10, GenerationIndex = int.MaxValue });
        Assert.IsFalse(plan.TryAddSegment(10.0, 12.0, out var rejected, out string addError));
        Assert.IsNull(rejected);
        StringAssert.Contains(addError, "上限");

        int countBefore = plan.SegmentCount;
        Assert.IsFalse(plan.TrySplitSegment(0, 2.0, out var split, out string splitError));
        Assert.IsNull(split);
        StringAssert.Contains(splitError, "上限");
        Assert.AreEqual(countBefore, plan.SegmentCount);
        Assert.AreEqual(int.MaxValue, plan.Segments[0].GenerationIndex);
    }

    [TestMethod]
    public void AddPlannedSegmentsRenumbersAndSnapshotIsIndependent()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddPlannedSegment(new ClipSegment { SourcePath = "a.mp4", StartSeconds = 2, EndSeconds = 4, Index = 99 }, out _));
        Assert.IsTrue(plan.TryAddPlannedSegment(new ClipSegment { SourcePath = "b.mp4", StartSeconds = 4, EndSeconds = 10, Index = 99 }, out _));

        var snapshot = plan.Snapshot();
        CollectionAssert.AreEqual(ExpectedIndices, snapshot.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(ExpectedIndices, snapshot.Select(s => s.GenerationIndex).ToArray());
        snapshot[0].EndSeconds = 99;
        plan.Clear();
        Assert.AreEqual(0, plan.SegmentCount);
        Assert.AreEqual(99, snapshot[0].EndSeconds);
    }

    [TestMethod]
    public void MoveSegmentChangesOnlyArrangementOrderAndIgnoresInvalidPositions()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out var a, out _));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out var b, out _));
        Assert.IsTrue(plan.TryAddSegment(10.0, 12.0, out var c, out _));

        // 把末尾移到开头：排列序号重算，生成序号不变
        Assert.IsTrue(plan.MoveSegment(2, 0));
        CollectionAssert.AreEqual(new[] { c, a, b }, plan.Segments.ToArray());
        CollectionAssert.AreEqual(ThreeIndices, plan.Segments.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(Generation312, plan.Segments.Select(s => s.GenerationIndex).ToArray());

        // 把开头移到末尾
        Assert.IsTrue(plan.MoveSegment(0, 2));
        CollectionAssert.AreEqual(new[] { a, b, c }, plan.Segments.ToArray());
        CollectionAssert.AreEqual(ThreeIndices, plan.Segments.Select(s => s.Index).ToArray());

        Assert.IsFalse(plan.MoveSegment(1, 1));
        Assert.IsFalse(plan.MoveSegment(-1, 0));
        Assert.IsFalse(plan.MoveSegment(0, 3));
        CollectionAssert.AreEqual(new[] { a, b, c }, plan.Segments.ToArray());
    }

    [TestMethod]
    public void SortByStartTimeUsesGenerationTieBreakAndIsIdempotent()
    {
        var plan = Planned();
        plan.SetKeyframes([0.0, 2.0, 4.0, 6.0, 8.0, 10.0]);
        // 先乱序添加：[8,10] g1、[2,6] g2、[2,4] g3（允许重叠）、[4,10] g4
        Assert.IsTrue(plan.TryAddSegment(8.0, 10.0, out var g1, out _));
        Assert.IsTrue(plan.TryAddSegment(2.0, 6.0, out var g2, out _));
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out var g3, out _));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out var g4, out _));

        Assert.IsTrue(plan.SortByStartTime());
        CollectionAssert.AreEqual(new[] { g2, g3, g4, g1 }, plan.Segments.ToArray());
        CollectionAssert.AreEqual(IndicesFour, plan.Segments.Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(Generation2341, plan.Segments.Select(s => s.GenerationIndex).ToArray());
        Assert.IsFalse(plan.SortByStartTime());

        // 快照保持当前排列顺序与生成序号
        var snapshot = plan.Snapshot();
        Assert.AreEqual(2, snapshot[0].GenerationIndex);
        Assert.AreEqual(1, snapshot[3].GenerationIndex);
    }

    [TestMethod]
    public void TrySplitSegmentKeepsLeftGenerationAllocatesRightAndValidatesBoundsAndKeyframes()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(0.0, 12.0, out var original, out _));
        Assert.AreEqual(1, original!.GenerationIndex);

        // 非关键帧、边界与越界均被拒绝，且不消耗生成序号
        Assert.IsFalse(plan.TrySplitSegment(0, 2.5, out var badKf, out string kfError));
        Assert.IsNull(badKf);
        StringAssert.Contains(kfError, "不在关键帧");
        Assert.IsFalse(plan.TrySplitSegment(0, 0.0, out _, out string startError));
        StringAssert.Contains(startError, "内部");
        Assert.IsFalse(plan.TrySplitSegment(0, 12.0, out _, out string endError));
        StringAssert.Contains(endError, "内部");
        Assert.IsFalse(plan.TrySplitSegment(5, 2.0, out _, out string rangeError));
        StringAssert.Contains(rangeError, "片段不存在");
        Assert.AreEqual(1, plan.SegmentCount);

        // 合法分割：前半保留生成序号 1，后半新生成序号 2 紧随其后
        Assert.IsTrue(plan.TrySplitSegment(0, 4.0, out var right, out string splitError), splitError);
        Assert.IsNotNull(right);
        Assert.AreEqual(2, plan.SegmentCount);
        Assert.AreSame(original, plan.Segments[0]);
        Assert.AreEqual(1, plan.Segments[0].GenerationIndex);
        Assert.AreEqual(1, plan.Segments[0].Index);
        Assert.AreEqual(0.0, plan.Segments[0].StartSeconds, 1e-9);
        Assert.AreEqual(4.0, plan.Segments[0].EndSeconds, 1e-9);
        Assert.AreSame(right, plan.Segments[1]);
        Assert.AreEqual(2, right!.GenerationIndex);
        Assert.AreEqual(2, right.Index);
        Assert.AreEqual(4.0, right.StartSeconds, 1e-9);
        Assert.AreEqual(12.0, right.EndSeconds, 1e-9);

        // 再次分割前半段（关键帧 2.0）：前半 g1、新 g3、原后半 g2 顺延到位置 3
        Assert.IsTrue(plan.TrySplitSegment(0, 2.0, out var middle, out _));
        Assert.AreEqual(3, plan.SegmentCount);
        Assert.AreEqual(0.0, plan.Segments[0].StartSeconds, 1e-9);
        Assert.AreEqual(2.0, plan.Segments[0].EndSeconds, 1e-9);
        Assert.AreEqual(2.0, plan.Segments[1].StartSeconds, 1e-9);
        Assert.AreEqual(4.0, plan.Segments[1].EndSeconds, 1e-9);
        Assert.AreEqual(4.0, plan.Segments[2].StartSeconds, 1e-9);
        Assert.AreEqual(12.0, plan.Segments[2].EndSeconds, 1e-9);
        CollectionAssert.AreEqual(Generation132, plan.Segments.Select(s => s.GenerationIndex).ToArray());
        CollectionAssert.AreEqual(ThreeIndices, plan.Segments.Select(s => s.Index).ToArray());
        Assert.AreEqual(3, middle!.GenerationIndex);
        Assert.AreEqual(2, plan.Segments[2].GenerationIndex);
    }

    [TestMethod]
    public void EnsureExportableRejectsMissingContextSegmentsAndInvalidCuts()
    {
        var fresh = new EditPlan();
        StringAssert.Contains(ThrowsEnsureExportable(fresh), "请先进入剪辑台");

        var empty = Planned();
        StringAssert.Contains(ThrowsEnsureExportable(empty), "没有可导出的片段");

        var invalid = Planned();
        Assert.IsTrue(invalid.TryAddPlannedSegment(new ClipSegment { SourcePath = "a.mp4", StartSeconds = 2.5, EndSeconds = 4 }, out _));
        StringAssert.Contains(ThrowsEnsureExportable(invalid), "片段 1 裁剪点非法");

        var valid = Planned();
        Assert.IsTrue(valid.TryAddSegment(2.0, 12.0, out _, out _));
        valid.EnsureExportable();
    }

    [TestMethod]
    public void SnapStartAndEndHandleNegativeNanAndMissingKeyframes()
    {
        var plan = Planned();
        Assert.AreEqual(0.0, plan.SnapStart(-5)!.Value.Time, 1e-9);
        Assert.AreEqual(0.0, plan.SnapStart(double.NaN)!.Value.Time, 1e-9);
        Assert.AreEqual(0.0, plan.SnapEnd(double.NaN)!.Value.Time, 1e-9);

        plan.SetKeyframes([]);
        Assert.IsNull(plan.SnapStart(1));
        Assert.IsNull(plan.SnapEnd(1));
    }

    [TestMethod]
    public void TryUpdateSegmentValidatesAllowsOverlapAndNormalizesEnd()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(0.0, 12.0, out _, out _));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out _, out _));

        // 允许与已有片段重叠；终点近片尾规范化为时长
        Assert.IsTrue(plan.TryUpdateSegment(1, 2.0, 11.995, out var updateError), updateError);
        Assert.AreEqual(2.0, plan.Segments[1].StartSeconds, 1e-9);
        Assert.AreEqual(Duration, plan.Segments[1].EndSeconds, 1e-9);

        // 起点必须早于终点
        Assert.IsFalse(plan.TryUpdateSegment(1, 6.0, 6.0, out var orderError));
        StringAssert.Contains(orderError, "起点必须早于终点");
        Assert.IsFalse(plan.TryUpdateSegment(1, 8.0, 4.0, out var inverseError));
        StringAssert.Contains(inverseError, "起点必须早于终点");
        Assert.AreEqual(2.0, plan.Segments[1].StartSeconds, 1e-9);
        Assert.AreEqual(Duration, plan.Segments[1].EndSeconds, 1e-9);

        // 非关键帧起点 / 终点被拒绝
        Assert.IsFalse(plan.TryUpdateSegment(1, 2.5, 10.0, out var kfStartError));
        StringAssert.Contains(kfStartError, "不在关键帧上");
        Assert.IsFalse(plan.TryUpdateSegment(1, 2.0, 5.5, out var kfEndError));
        StringAssert.Contains(kfEndError, "终点");
        StringAssert.Contains(kfEndError, "不在关键帧上");

        // 越界下标
        Assert.IsFalse(plan.TryUpdateSegment(-1, 0.0, 2.0, out var rangeError));
        StringAssert.Contains(rangeError, "片段不存在");
        Assert.IsFalse(plan.TryUpdateSegment(5, 0.0, 2.0, out _));
        Assert.AreEqual(2.0, plan.Segments[1].StartSeconds, 1e-9);
        Assert.AreEqual(Duration, plan.Segments[1].EndSeconds, 1e-9);
    }

    [TestMethod]
    public void InsertAtRestoresPositionAndRenumbers()
    {
        var plan = Planned();
        Assert.IsTrue(plan.TryAddSegment(2.0, 4.0, out _, out _));
        Assert.IsTrue(plan.TryAddSegment(4.0, 10.0, out _, out _));
        Assert.IsTrue(plan.TryAddSegment(10.0, 12.0, out _, out _));
        Assert.IsTrue(plan.RemoveAt(1));

        plan.InsertAt(1, new ClipSegment { SourcePath = "a.mp4", StartSeconds = 4, EndSeconds = 10, Index = 99, GenerationIndex = 2 });
        CollectionAssert.AreEqual(ThreeIndices, plan.Segments.Select(s => s.Index).ToArray());
        Assert.AreEqual(2.0, plan.Segments[0].StartSeconds);
        Assert.AreEqual(4.0, plan.Segments[1].StartSeconds);
        Assert.AreEqual(10.0, plan.Segments[1].EndSeconds);
        Assert.AreEqual(10.0, plan.Segments[2].StartSeconds);

        plan.Clear();
        plan.InsertAt(99, new ClipSegment { SourcePath = "b.mp4", StartSeconds = 2, EndSeconds = 4, Index = 7, GenerationIndex = 5 });
        plan.InsertAt(-5, new ClipSegment { SourcePath = "c.mp4", StartSeconds = 0, EndSeconds = 2, Index = 7, GenerationIndex = 6 });
        Assert.AreEqual(2, plan.SegmentCount);
        Assert.AreEqual(0.0, plan.Segments[0].StartSeconds);
        Assert.AreEqual(2.0, plan.Segments[1].StartSeconds);
        CollectionAssert.AreEqual(ExpectedIndices, plan.Segments.Select(s => s.Index).ToArray());
    }

    private static EditPlan Planned()
    {
        var plan = new EditPlan();
        plan.Begin(@"C:\videos\source.mp4", Duration);
        plan.SetKeyframes(Keyframes);
        return plan;
    }

    private static string ThrowsEnsureExportable(EditPlan plan)
    {
        try
        {
            plan.EnsureExportable();
            return "";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }
}
