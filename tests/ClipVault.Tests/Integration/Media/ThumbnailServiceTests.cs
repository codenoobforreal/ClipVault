using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>缩略图条生成：经假 adapter 验证 tile / -frames:v / 临时文件提交与缓存命中。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class ThumbnailServiceTests
{
    [TestMethod]
    public async Task RangeStripFakeAdapterUsesSeekWindowCommitsAndCaches()
    {
        string dir = TestPaths.NewDirectory("thumbsrange");
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string fp = "strange" + Guid.NewGuid().ToString("N");
        string? rangeOut = null;
        string? otherOut = null;
        try
        {
            var fake = new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    File.WriteAllBytes(call.LastArg, new byte[900]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            rangeOut = await ThumbnailService.EnsureRangeStripAsync(ffmpeg, video, fp, 120.0, 30.0, 34.0, fake);
            var call = fake.Calls[0];
            int ss = call.Args.ToList().IndexOf("-ss");
            int t = call.Args.ToList().IndexOf("-t");
            Assert.IsTrue(ss >= 0, "缺少 -ss 参数");
            Assert.IsTrue(t >= 0, "缺少 -t 参数");
            Assert.AreEqual("30", call.Args[ss + 1]);
            Assert.AreEqual("4", call.Args[t + 1]);
            Assert.AreEqual(ss + 2, t);
            Assert.IsTrue(call.Args.Any(a => a.Contains("tile=10x1", StringComparison.Ordinal)));
            Assert.IsTrue(call.Args.Any(a => a.Contains("fps=1/0.4", StringComparison.Ordinal)));
            CollectionAssert.Contains(call.Args, "-frames:v");
            StringAssert.Contains(call.LastArg, ".part-");
            StringAssert.EndsWith(call.LastArg, ".jpg");
            Assert.AreNotEqual(rangeOut, call.LastArg);
            Assert.AreEqual(ThumbnailService.RangeStripPath(fp, 30.0, 34.0), rangeOut);
            StringAssert.Contains(Path.GetFileName(rangeOut), "_view_000030.00_000034.00");
            Assert.AreEqual(900, new FileInfo(rangeOut).Length);

            int callsBeforeCache = fake.Calls.Count;
            Assert.AreEqual(rangeOut, await ThumbnailService.EnsureRangeStripAsync(ffmpeg, video, fp, 120.0, 30.0, 34.0, fake));
            Assert.AreEqual(callsBeforeCache, fake.Calls.Count);

            otherOut = await ThumbnailService.EnsureRangeStripAsync(ffmpeg, video, fp, 120.0, 60.0, 62.0, fake);
            Assert.AreNotEqual(rangeOut, otherOut);
            Assert.AreEqual(callsBeforeCache + 1, fake.Calls.Count);
            Assert.AreEqual("2", fake.Calls[^1].Args[fake.Calls[^1].Args.ToList().IndexOf("-t") + 1]);

            // 区间越界被夹取到 [0, duration]，跨度不足 0.05 秒被拒绝
            string clamped = await ThumbnailService.EnsureRangeStripAsync(ffmpeg, video, fp, 10.0, 8.0, 99.0, fake);
            StringAssert.Contains(Path.GetFileName(clamped), "_view_000008.00_000010.00");
            MediaFiles.TryDelete(clamped);
            await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => ThumbnailService.EnsureRangeStripAsync(ffmpeg, video, fp, 10.0, 5.0, 5.01, fake));
        }
        finally
        {
            if (rangeOut != null) MediaFiles.TryDelete(rangeOut);
            if (otherOut != null) MediaFiles.TryDelete(otherOut);
            MediaFiles.TryDelete(ThumbnailService.RangeStripPath(fp, 30.0, 34.0));
            MediaFiles.TryDelete(ThumbnailService.RangeStripPath(fp, 60.0, 62.0));
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task ThumbnailServiceFakeAdapterCommitsAndCaches()
    {
        string dir = TestPaths.NewDirectory("thumbs");
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string fp = "stthumb" + Guid.NewGuid().ToString("N");
        string? stripOut = null;
        try
        {
            var fake = new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    File.WriteAllBytes(call.LastArg, new byte[800]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            stripOut = await ThumbnailService.EnsureStripAsync(ffmpeg, video, fp, 12.0, fake);
            var call = fake.Calls[0];
            Assert.IsTrue(call.Args.Any(a => a.Contains("tile=10x1", StringComparison.Ordinal)));
            CollectionAssert.Contains(call.Args, "-frames:v");
            StringAssert.Contains(call.LastArg, ".part-");
            StringAssert.EndsWith(call.LastArg, ".jpg");
            Assert.AreNotEqual(stripOut, call.LastArg);
            Assert.AreEqual(ThumbnailService.StripPath(fp), stripOut);
            Assert.AreEqual(800, new FileInfo(stripOut).Length);

            int callsBeforeCache = fake.Calls.Count;
            Assert.AreEqual(stripOut, await ThumbnailService.EnsureStripAsync(ffmpeg, video, fp, 12.0, fake));
            Assert.AreEqual(callsBeforeCache, fake.Calls.Count);
        }
        finally
        {
            if (stripOut != null) MediaFiles.TryDelete(stripOut);
            MediaFiles.TryDelete(ThumbnailService.StripPath(fp));
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
