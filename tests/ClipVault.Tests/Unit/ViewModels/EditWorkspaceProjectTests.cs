using ClipVault.Editing;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>剪辑项目自动保存与恢复：退出剪辑即落盘、重新进入同一视频自动恢复片段/顺序/生成序号高水位；指纹不匹配回退默认整片。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class EditWorkspaceProjectTests
{
    private static readonly double[] Keyframes = [0.0, 2.0, 4.0, 6.0, 8.0, 10.0, 12.0];

    private sealed class FakeUi : IEditWorkspaceUi
    {
        public double? PlayheadSeconds { get; set; }
        public void UpdateTimelineSegments(IReadOnlyList<SegmentRange>? segments, double? draftStart)
        {
        }
        public Task<string?> PickExportPathAsync(string suggestedFileName, string extension) => Task.FromResult<string?>(null);
    }

    private static (EditWorkspace Workspace, MainViewModel Vm, FakeUi Ui) NewWorkspace(string video)
    {
        var vm = new MainViewModel { HasFile = true, DurationSeconds = 12, KeyframesReady = true };
        var ui = new FakeUi();
        var ws = new EditWorkspace(vm, ui, "", "", persistProject: true);
        ws.BeginSession(video, 12, Keyframes);
        return (ws, vm, ui);
    }

    private static void AddSegment(EditWorkspace ws, FakeUi ui, double start, double end)
    {
        ui.PlayheadSeconds = start;
        Assert.IsNotNull(ws.SetStartFromPlayhead());
        ui.PlayheadSeconds = end;
        Assert.IsNotNull(ws.SetEndFromPlayhead());
    }

    [TestMethod]
    public void EndSessionSavesProjectAndNextSessionRestoresSegmentsAndGenerationHighWater() => TestPaths.WithDir("project-restore", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        var first = NewWorkspace(video);
        Assert.AreEqual(1, first.Vm.Segments.Count);
        Assert.IsFalse(first.Workspace.HasUnexportedChanges);
        first.Workspace.ClearSegments();
        AddSegment(first.Workspace, first.Ui, 2, 6);
        AddSegment(first.Workspace, first.Ui, 8, 11);
        Assert.IsTrue(first.Workspace.HasUnexportedChanges);
        first.Workspace.EndSession();
        Assert.IsTrue(File.Exists(EditProjectStore.SidecarPath(video)));
        var second = NewWorkspace(video);
        Assert.AreEqual(2, second.Vm.Segments.Count);
        Assert.AreEqual((2.0, 6.0, 2, 1), (second.Vm.Segments[0].StartSeconds, second.Vm.Segments[0].EndSeconds, second.Vm.Segments[0].GenerationIndex, second.Vm.Segments[0].Index));
        Assert.AreEqual((8.0, 10.0, 3, 2), (second.Vm.Segments[1].StartSeconds, second.Vm.Segments[1].EndSeconds, second.Vm.Segments[1].GenerationIndex, second.Vm.Segments[1].Index));
        Assert.IsNull(second.Vm.SelectedSegment);
        StringAssert.Contains(second.Vm.EditMessage, "已从项目文件恢复 2 个片段");
        AddSegment(second.Workspace, second.Ui, 0, 4);
        Assert.AreEqual(3, second.Vm.Segments.Count);
        Assert.AreEqual(4, second.Vm.Segments[2].GenerationIndex);
        second.Workspace.EndSession();
    });

    [TestMethod]
    public void FreshSessionWithoutEditsDoesNotCreateProjectFile() => TestPaths.WithDir("project-untouched", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        var session = NewWorkspace(video);
        session.Workspace.EndSession();
        Assert.IsFalse(File.Exists(EditProjectStore.SidecarPath(video)));
    });

    [TestMethod]
    public void MismatchedVideoFallsBackToDefaultSegmentWithWarning() => TestPaths.WithDir("project-warn", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        var first = NewWorkspace(video);
        first.Workspace.ClearSegments();
        AddSegment(first.Workspace, first.Ui, 2, 6);
        first.Workspace.EndSession();
        File.SetLastWriteTimeUtc(video, File.GetLastWriteTimeUtc(video).AddMinutes(3));
        var second = NewWorkspace(video);
        Assert.AreEqual(1, second.Vm.Segments.Count);
        Assert.AreEqual(0, second.Vm.Segments[0].StartSeconds, 1e-9);
        Assert.AreEqual(12, second.Vm.Segments[0].EndSeconds, 1e-9);
        StringAssert.Contains(second.Vm.EditMessage, "不匹配");
        second.Workspace.EndSession();
    });

    [TestMethod]
    public void ClearSegmentsRemovesProjectFileOnFlush() => TestPaths.WithDir("project-clear", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        var first = NewWorkspace(video);
        first.Workspace.ClearSegments();
        AddSegment(first.Workspace, first.Ui, 2, 6);
        first.Workspace.EndSession();
        Assert.IsTrue(File.Exists(EditProjectStore.SidecarPath(video)));
        var second = NewWorkspace(video);
        Assert.AreEqual(1, second.Vm.Segments.Count);
        second.Workspace.ClearSegments();
        second.Workspace.EndSession();
        Assert.IsFalse(File.Exists(EditProjectStore.SidecarPath(video)));
    });
}
