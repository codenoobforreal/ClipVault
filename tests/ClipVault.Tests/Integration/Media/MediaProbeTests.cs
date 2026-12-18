using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>探测命令与解析：经假进程 adapter 验证参数注入、统一错误与共享 JSON 解析口径（不启动 ffprobe）。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class MediaProbeTests
{
    [TestMethod]
    public async Task MediaProbeAndClipProbeUseFakeAdapterAndReportErrors()
    {
        const string probeJson = """
            {"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"12.5","size":"1000","bit_rate":"800000"},
             "streams":[
               {"codec_type":"video","codec_name":"h264","profile":"High","width":1920,"height":1080,"pix_fmt":"yuv420p","avg_frame_rate":"24/1","r_frame_rate":"24/1","bit_rate":"700000"},
               {"codec_type":"audio","codec_name":"aac","sample_rate":"48000","channels":2,"bit_rate":"100000"}
             ]}
            """;
        const string clipJson = """
            {"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"4.147"},
             "streams":[
               {"codec_type":"video","codec_name":"h264","profile":"High","width":1920,"height":1080,"pix_fmt":"yuv420p","r_frame_rate":"24/1","avg_frame_rate":"24000/1001","time_base":"1/12288","sample_aspect_ratio":"1:1"},
               {"codec_type":"audio","codec_name":"aac","profile":"LC","sample_rate":"48000","channels":2,"channel_layout":"stereo"}
             ]}
            """;
        string dir = TestPaths.NewDirectory("media-probe");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4", 1500);
            var probeFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = probeJson,
                }),
            };
            var media = await MediaProbe.ProbeAsync(ffprobe, video, probeFake);
            Assert.AreEqual(1, probeFake.Calls.Count);
            CollectionAssert.Contains(probeFake.Calls[0].Args, "-show_format");
            CollectionAssert.Contains(probeFake.Calls[0].Args, "-show_streams");
            Assert.AreEqual(video, probeFake.Calls[0].LastArg);
            Assert.AreEqual(1920, media.Video?.Width);
            Assert.AreEqual(1080, media.Video?.Height);
            Assert.AreEqual("h264", media.Video?.Codec);
            Assert.AreEqual("aac", media.Audio?.Codec);
            Assert.AreEqual(12.5, media.Duration, 1e-9);

            probeFake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 2,
                Stderr = "probe-broken",
            });
            string probeError = await CaptureInvalidOperationAsync(() => MediaProbe.ProbeAsync(ffprobe, video, probeFake));
            StringAssert.Contains(probeError, "ffprobe 失败（退出码 2）");
            StringAssert.Contains(probeError, "probe-broken");

            var clipFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = clipJson,
                }),
            };
            var clip = await ClipProbe.ProbeAsync(ffprobe, video, clipFake);
            Assert.AreEqual(1, clipFake.Calls.Count);
            CollectionAssert.Contains(clipFake.Calls[0].Args, "-show_streams");
            Assert.AreEqual("h264|high|1920|1080|yuv420p|24/1|1/12288|1:1|a|aac|lc|48000|2|stereo", clip.Signature);
            Assert.AreEqual(4.147, clip.DurationSeconds, 1e-9);
            Assert.IsTrue(clip.HasAudio);
            Assert.AreEqual(2, clip.AudioChannels);

            clipFake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 3,
                Stderr = "clip-probe-broken",
            });
            string clipError = await CaptureInvalidOperationAsync(() => ClipProbe.ProbeAsync(ffprobe, video, clipFake));
            StringAssert.Contains(clipError, "ffprobe 失败（退出码 3）");
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void UnifiedProbeParseSkipsAttachedCoverAndFallsBackDuration()
    {
        string dir = TestPaths.NewDirectory("media-probe-parse");
        try
        {
            string video = Path.Combine(dir, "shared.mp4");
            File.WriteAllBytes(video, new byte[2048]);
            const string sharedJson = """
                {"format":{"format_name":"matroska,webm","size":"2048","bit_rate":"1000000"},
                 "streams":[
                   {"codec_type":"video","codec_name":"mjpeg","width":320,"height":240,"disposition":{"attached_pic":1}},
                   {"codec_type":"video","codec_name":"hevc","profile":"Main 10","width":1280,"height":720,"pix_fmt":"yuv420p10le","r_frame_rate":"30/1","avg_frame_rate":"30000/1001","time_base":"1/90000","sample_aspect_ratio":"1:1","duration":"3.5","bit_rate":"800000"},
                   {"codec_type":"audio","codec_name":"aac","profile":"LC","sample_rate":"48000","channels":2,"channel_layout":"stereo"}
                 ]}
                """;
            var media = MediaProbe.Parse(video, sharedJson);
            var clip = ClipProbe.Parse(video, sharedJson);
            Assert.AreEqual(1, media.VideoStreamCount);
            Assert.AreEqual(1, media.AudioStreamCount);
            Assert.AreEqual("hevc", media.Video?.Codec);
            Assert.AreEqual(1280, media.Video?.Width);
            Assert.AreEqual(720, media.Video?.Height);
            Assert.AreEqual("yuv420p10le", media.Video?.PixelFormat);
            Assert.AreEqual("aac", media.Audio?.Codec);
            Assert.AreEqual(2, media.Audio?.Channels);
            Assert.AreEqual("MKV", media.ContainerText);
            Assert.AreEqual(3.5, media.Duration, 1e-9);
            Assert.AreEqual(30000.0 / 1001, media.Video!.Fps, 1e-9);
            Assert.AreEqual(media.Duration, clip.DurationSeconds, 1e-9);
            Assert.AreEqual("hevc|main 10|1280|720|yuv420p10le|30/1|1/90000|1:1|a|aac|lc|48000|2|stereo", clip.Signature);
            Assert.AreEqual(2048, clip.SizeBytes);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    private static async Task<string> CaptureInvalidOperationAsync(Func<Task> action)
    {
        try
        {
            await action();
            return "";
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }
}
