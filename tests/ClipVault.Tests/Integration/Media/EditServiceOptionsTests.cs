using ClipVault.Editing;
using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>无损导出参数按选项生成：轨道映射、容器 muxer、faststart、元数据与章节开关；多段走 concat 且仍为 -c copy。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class EditServiceOptionsTests
{
    private static void AssertPair(List<string> args, string first, string second)
    {
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == first && args[i + 1] == second)
                return;
        }
        Assert.Fail($"参数中缺少相邻对：{first} {second}；实际：{string.Join(" ", args)}");
    }

    [TestMethod]
    public Task CustomLosslessOptionsReachFfmpegArguments() => TestPaths.WithDirAsync("edit-options", async dir =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
        string source = TestPaths.NewFile(dir, "source.mp4");
        string outPath = Path.Combine(dir, "out.mkv");
        var fake = TestFakes.Run((call, _) =>
            call.Args.Contains("-show_format") ? TestFakes.Ok(TestMediaJson.Clip) : TestFakes.Write(call, new byte[2048]));
        var opts = new ExportOptions
        {
            Container = "mkv",
            CutMode = "keep",
            KeepAudio = false,
            KeepSubtitles = true,
            FastStart = true,
            KeepMetadata = true,
            KeepChapters = true,
        };
        var segments = new[] { new ClipSegment { SourcePath = source, StartSeconds = 2, EndSeconds = 6, Index = 1 } };
        var result = await EditService.ExportSegmentsAsync(ffmpeg, ffprobe, segments, outPath, options: opts, process: fake);
        Assert.IsTrue(result.Lossless);
        Assert.AreEqual("single-cut", result.Mode);
        AssertPair(fake.Calls[0].Args, "-map", "0:v");
        AssertPair(fake.Calls[0].Args, "-map", "0:s?");
        AssertPair(fake.Calls[0].Args, "-map_metadata", "0");
        AssertPair(fake.Calls[0].Args, "-map_chapters", "0");
        AssertPair(fake.Calls[0].Args, "-f", "matroska");
        AssertPair(fake.Calls[0].Args, "-c", "copy");
        CollectionAssert.DoesNotContain(fake.Calls[0].Args, "0:a?");
        CollectionAssert.DoesNotContain(fake.Calls[0].Args, "-movflags");
        CollectionAssert.Contains(new List<string>(fake.Calls[0].Args), "-ss");
        Assert.AreEqual(2, fake.Calls.Count);
    });

    [TestMethod]
    public Task DefaultOptionsKeepAudioFastStartAndMp4Muxer() => TestPaths.WithDirAsync("edit-options-default", async dir =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
        string source = TestPaths.NewFile(dir, "source.mp4");
        string outPath = Path.Combine(dir, "out.mp4");
        var fake = TestFakes.Run((call, _) =>
            call.Args.Contains("-show_format") ? TestFakes.Ok(TestMediaJson.Clip) : TestFakes.Write(call, new byte[1024]));
        var segments = new[] { new ClipSegment { SourcePath = source, StartSeconds = 1, EndSeconds = 3, Index = 1 } };
        await EditService.ExportSegmentsAsync(ffmpeg, ffprobe, segments, outPath, process: fake);
        AssertPair(fake.Calls[0].Args, "-map", "0:a?");
        AssertPair(fake.Calls[0].Args, "-movflags", "+faststart");
        AssertPair(fake.Calls[0].Args, "-map_metadata", "-1");
        AssertPair(fake.Calls[0].Args, "-map_chapters", "-1");
        AssertPair(fake.Calls[0].Args, "-f", "mp4");
        CollectionAssert.DoesNotContain(fake.Calls[0].Args, "0:s?");
    });

    [TestMethod]
    public Task MultiSegmentWithMkvStillUsesConcatStreamCopy() => TestPaths.WithDirAsync("edit-options-merge", async dir =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
        string source = TestPaths.NewFile(dir, "source.mp4");
        string outPath = Path.Combine(dir, "merged.mkv");
        var fake = TestFakes.Run((call, _) =>
            call.Args.Contains("-show_format") ? TestFakes.Ok(TestMediaJson.Clip) : TestFakes.Write(call, new byte[2048]));
        var opts = new ExportOptions { Container = "mkv", KeepMetadata = false, KeepChapters = false };
        var segments = new[]
        {
            new ClipSegment { SourcePath = source, StartSeconds = 2, EndSeconds = 6, Index = 1 },
            new ClipSegment { SourcePath = source, StartSeconds = 8, EndSeconds = 10, Index = 2 },
        };
        var result = await EditService.ExportSegmentsAsync(ffmpeg, ffprobe, segments, outPath, options: opts, process: fake);
        Assert.AreEqual("concat-copy", result.Mode);
        Assert.IsTrue(result.Lossless);
        Assert.AreEqual(6, fake.Calls.Count);
        var concatCall = fake.Calls.Single(c => c.Args.Contains("concat"));
        AssertPair(concatCall.Args, "-c", "copy");
        AssertPair(concatCall.Args, "-f", "matroska");
        AssertPair(concatCall.Args, "-map_metadata", "-1");
        AssertPair(concatCall.Args, "-map_chapters", "-1");
        var cutCalls = fake.Calls.Where(c => !c.Args.Contains("-show_format") && !c.Args.Contains("concat")).ToList();
        Assert.AreEqual(2, cutCalls.Count);
        foreach (var cut in cutCalls)
        {
            Assert.IsTrue(cut.LastArg.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase));
            AssertPair(cut.Args, "-f", "matroska");
            CollectionAssert.DoesNotContain(cut.Args, "-movflags");
        }
    });
}
