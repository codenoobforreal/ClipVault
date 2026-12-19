using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>剪辑项目侧车文件：保存/加载往返、源指纹校验、版本拒绝、损坏拒绝与删除。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class EditProjectTests
{
    [TestMethod]
    public void SaveThenLoadRestoresSegmentsAndGenerationHighWater() => TestPaths.WithDir("project-roundtrip", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        var segments = new[]
        {
            new ClipSegment { SourcePath = video, StartSeconds = 2, EndSeconds = 6, GenerationIndex = 3, Index = 1 },
            new ClipSegment { SourcePath = video, StartSeconds = 8, EndSeconds = 11, GenerationIndex = 7, Index = 2 },
        };
        var state = EditProjectStore.BuildState(video, segments, 9);
        Assert.IsTrue(EditProjectStore.Save(video, state));
        Assert.IsTrue(File.Exists(EditProjectStore.SidecarPath(video)));
        string json = File.ReadAllText(EditProjectStore.SidecarPath(video));
        StringAssert.Contains(json, "\"schemaVersion\": 1");
        StringAssert.Contains(json, "\"sourceSize\": 128");
        StringAssert.Contains(json, "\"generationHighWater\": 9");
        var load = EditProjectStore.Load(video);
        Assert.AreEqual(ProjectLoadStatus.Loaded, load.Status);
        Assert.IsNotNull(load.Project);
        Assert.AreEqual(9, load.Project!.GenerationHighWater);
        Assert.AreEqual(2, load.Project.Segments.Count);
        Assert.AreEqual((2.0, 6.0, 3), (load.Project.Segments[0].StartSeconds, load.Project.Segments[0].EndSeconds, load.Project.Segments[0].GenerationIndex));
        Assert.AreEqual((8.0, 11.0, 7), (load.Project.Segments[1].StartSeconds, load.Project.Segments[1].EndSeconds, load.Project.Segments[1].GenerationIndex));
    });

    [TestMethod]
    public void LoadReturnsNotFoundWhenNoProjectExists() => TestPaths.WithDir("project-missing", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4");
        var load = EditProjectStore.Load(video);
        Assert.AreEqual(ProjectLoadStatus.NotFound, load.Status);
        Assert.IsNull(load.Project);
    });

    [TestMethod]
    public void LoadReportsMismatchWhenVideoSizeOrModificationTimeChanges() => TestPaths.WithDir("project-mismatch", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        var state = EditProjectStore.BuildState(video, [new ClipSegment { SourcePath = video, StartSeconds = 0, EndSeconds = 10, GenerationIndex = 1 }], 1);
        Assert.IsTrue(EditProjectStore.Save(video, state));
        File.SetLastWriteTimeUtc(video, File.GetLastWriteTimeUtc(video).AddSeconds(5));
        var mismatchTime = EditProjectStore.Load(video);
        Assert.AreEqual(ProjectLoadStatus.Mismatch, mismatchTime.Status);
        StringAssert.Contains(mismatchTime.Message, "不匹配");
        File.WriteAllBytes(video, new byte[200]);
        File.SetLastWriteTimeUtc(video, new DateTime(state.SourceLastWriteUtcTicks, DateTimeKind.Utc));
        var mismatchSize = EditProjectStore.Load(video);
        Assert.AreEqual(ProjectLoadStatus.Mismatch, mismatchSize.Status);
    });

    [TestMethod]
    public void LoadRejectsHigherSchemaVersionAndCorruptOrInvalidContent() => TestPaths.WithDir("project-bad", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 128);
        string sidecar = EditProjectStore.SidecarPath(video);
        File.WriteAllText(sidecar, "{\"schemaVersion\": 2, \"sourcePath\": \"" + video.Replace("\\", "\\\\") + "\"}");
        Assert.AreEqual(ProjectLoadStatus.UnsupportedVersion, EditProjectStore.Load(video).Status);
        File.WriteAllText(sidecar, "{ broken");
        Assert.AreEqual(ProjectLoadStatus.Invalid, EditProjectStore.Load(video).Status);
        long ticks = File.GetLastWriteTimeUtc(video).Ticks;
        File.WriteAllText(sidecar, $"{{\"schemaVersion\": 1, \"sourceSize\": 128, \"sourceLastWriteUtcTicks\": {ticks}, \"segments\": [{{\"startSeconds\": 5, \"endSeconds\": 2, \"generationIndex\": 1}}]}}");
        Assert.AreEqual(ProjectLoadStatus.Invalid, EditProjectStore.Load(video).Status);
    });

    [TestMethod]
    public void DeleteRemovesSidecarAndFallback() => TestPaths.WithDir("project-delete", dir =>
    {
        string video = TestPaths.NewFile(dir, "clip.mp4", 64);
        string projects = Path.Combine(dir, "projects");
        Directory.CreateDirectory(projects);
        Assert.IsTrue(EditProjectStore.Save(video, EditProjectStore.BuildState(video, [new ClipSegment { StartSeconds = 0, EndSeconds = 5, GenerationIndex = 1 }], 1), projects));
        Assert.IsTrue(File.Exists(EditProjectStore.SidecarPath(video)));
        // 回退工程文件（sidecar 不可写时使用）单独落盘，删除时应一并清除。
        string fallback = EditProjectStore.FallbackPath(video, projects);
        File.WriteAllText(fallback, "{}");
        Assert.IsTrue(File.Exists(fallback));
        EditProjectStore.Delete(video, projects);
        Assert.IsFalse(File.Exists(EditProjectStore.SidecarPath(video)));
        Assert.IsFalse(File.Exists(fallback));
        Assert.AreEqual(ProjectLoadStatus.NotFound, EditProjectStore.Load(video, projects).Status);
    });
}
