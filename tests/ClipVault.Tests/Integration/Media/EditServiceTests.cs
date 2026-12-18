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
    public async Task EditServiceFakeAdapterSingleCutInjectsFfmpegAndFfprobe()
    {
        string dir = TestPaths.NewDirectory("edit-export");
        try
        {
            string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string source = TestPaths.NewFile(dir, "source.mp4");
            string editOut = Path.Combine(dir, "edit_single.mp4");
            const string clipJson = """
                {"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"4.147"},
                 "streams":[
                   {"codec_type":"video","codec_name":"h264","profile":"High","width":1920,"height":1080,"pix_fmt":"yuv420p","r_frame_rate":"24/1","avg_frame_rate":"24000/1001","time_base":"1/12288","sample_aspect_ratio":"1:1"},
                   {"codec_type":"audio","codec_name":"aac","profile":"LC","sample_rate":"48000","channels":2,"channel_layout":"stereo"}
                 ]}
                """;
            var progress = new List<EditProgress>();
            var fake = new FakeMediaProcess
            {
                Handler = (call, onProgress, _) =>
                {
                    if (call.Args.Contains("-show_format"))
                    {
                        return Task.FromResult(new MediaProcessResult
                        {
                            ToolName = "ffprobe",
                            ExitCode = 0,
                            Stdout = clipJson,
                        });
                    }
                    onProgress?.Invoke(new MediaProgress { Fraction = 0.3, OutSeconds = 1.2, Speed = 2.0 });
                    onProgress?.Invoke(new MediaProgress { Fraction = 0.9, OutSeconds = 3.6, Speed = 2.0 });
                    File.WriteAllBytes(call.LastArg, new byte[4096]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            var segments = new[]
            {
                new ClipSegment { SourcePath = source, StartSeconds = 2, EndSeconds = 6, Index = 1 },
            };
            var result = await EditService.ExportSegmentsAsync(
                ffmpeg, ffprobe, segments, editOut,
                new InlineProgress<EditProgress>(progress.Add), fake, CancellationToken.None);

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
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
