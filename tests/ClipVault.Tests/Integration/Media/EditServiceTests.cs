using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>无损裁剪导出：经假 adapter 验证 ffmpeg 裁参、ffprobe 探测、进度注入与临时输出提交。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class EditServiceTests
{
    [TestMethod]
    public Task EditServiceFakeAdapterSingleCutInjectsFfmpegAndFfprobe() => TestPaths.WithDirAsync("edit-export", async dir =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
        string source = TestPaths.NewFile(dir, "source.mp4");
        string editOut = Path.Combine(dir, "edit_single.mp4");
        var progress = new List<EditProgress>();
        var fake = TestFakes.Run((call, onProgress) =>
        {
            if (call.Args.Contains("-show_format"))
            {
                return TestFakes.Ok(TestMediaJson.Clip);
            }
            onProgress?.Invoke(new MediaProgress { Fraction = 0.3, OutSeconds = 1.2, Speed = 2.0 });
            onProgress?.Invoke(new MediaProgress { Fraction = 0.9, OutSeconds = 3.6, Speed = 2.0 });
            return TestFakes.Write(call, new byte[4096]);
        });
        var segments = new[] { new ClipSegment { SourcePath = source, StartSeconds = 2, EndSeconds = 6, Index = 1 } };
        var result = await EditService.ExportSegmentsAsync(
            ffmpeg, ffprobe, segments, editOut, new InlineProgress<EditProgress>(progress.Add), fake, ct: CancellationToken.None);
        Assert.AreEqual(2, fake.Calls.Count);
        Assert.AreEqual(ffmpeg, fake.Calls[0].ExePath);
        CollectionAssert.Contains(fake.Calls[0].Args, "-ss");
        CollectionAssert.Contains(fake.Calls[0].Args, "2");
        CollectionAssert.Contains(fake.Calls[0].Args, "-to");
        CollectionAssert.Contains(fake.Calls[0].Args, "6");
        CollectionAssert.Contains(fake.Calls[0].Args, "-c");
        CollectionAssert.Contains(fake.Calls[0].Args, "copy");
        StringAssert.Contains(fake.Calls[0].LastArg, ".part-");
        Assert.AreEqual(4, fake.Calls[0].ExpectedDurationSeconds, 1e-9);
        Assert.AreEqual(ffprobe, fake.Calls[1].ExePath);
        Assert.AreEqual("single-cut", result.Mode);
        Assert.IsTrue(result.Lossless);
        Assert.AreEqual(editOut, result.OutputPath);
        Assert.AreEqual(4096, new FileInfo(editOut).Length);
        Assert.IsFalse(Directory.EnumerateFiles(dir, "edit_single*").Any(p => p != editOut));
        Assert.IsTrue(progress.Count >= 2);
        Assert.IsTrue(progress.Any(p => p.Phase == "裁剪" && p.Fraction > 0.85));
        Assert.AreEqual(1.0, progress[^1].Fraction, 1e-9);
    });
}
