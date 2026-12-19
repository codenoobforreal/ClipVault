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
    public void PruneRangeStripsKeepsNewestFiftyByLastAccess()
    {
        string dir = TestPaths.NewDirectory("thumbslru");
        try
        {
            string oldest = "";
            string newest = "";
            for (int i = 0; i < ThumbnailService.MaxRangeStrips + 5; i++)
            {
                string path = Path.Combine(dir, $"fp{i}_view_{i:000000.00}_{i + 1:000000.00}_strip.jpg");
                File.WriteAllBytes(path, new byte[600]);
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow.AddMinutes(i - 60));
                if (i == 0) oldest = path;
                if (i == ThumbnailService.MaxRangeStrips + 4) newest = path;
            }

            ThumbnailService.PruneRangeStrips(dir);

            Assert.AreEqual(ThumbnailService.MaxRangeStrips, Directory.GetFiles(dir, "*_view_*_strip.jpg").Length);
            Assert.IsFalse(File.Exists(oldest), "最久未用条目应被淘汰");
            Assert.IsTrue(File.Exists(newest), "最近使用条目应保留");
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task ProgressiveStripExtractsFramesSequentiallyThenComposesAndCaches()
    {
        string dir = TestPaths.NewDirectory("thumbsprog");
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string fp = "stprog" + Guid.NewGuid().ToString("N");
        string? stripOut = null;
        try
        {
            var fake = new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    int size = call.Args.Contains("-filter_complex") ? 900 : 800;
                    File.WriteAllBytes(call.LastArg, new byte[size]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            var frameCallbacks = new List<int>();
            var callCountAtCallback = new List<int>();
            var frameTimes = new List<string>();
            stripOut = await ThumbnailService.EnsureStripProgressiveAsync(
                ffmpeg,
                video,
                fp,
                12.0,
                (index, path) =>
                {
                    Assert.IsTrue(File.Exists(path), $"回调时帧文件应仍存在：{path}");
                    Assert.IsTrue(new FileInfo(path).Length > 0);
                    frameCallbacks.Add(index);
                    callCountAtCallback.Add(fake.Calls.Count);
                    return Task.CompletedTask;
                },
                fake);

            Assert.AreEqual(ThumbnailService.StripPath(fp), stripOut);
            CollectionAssert.AreEqual(Enumerable.Range(0, ThumbnailService.StripFrames).ToArray(), frameCallbacks);
            CollectionAssert.AreEqual(Enumerable.Range(1, ThumbnailService.StripFrames).ToArray(), callCountAtCallback);
            Assert.AreEqual(ThumbnailService.StripFrames + 1, fake.Calls.Count);
            for (int k = 0; k < ThumbnailService.StripFrames; k++)
            {
                var call = fake.Calls[k];
                int ssIndex = call.Args.ToList().IndexOf("-ss");
                Assert.IsTrue(ssIndex >= 0, $"第 {k + 1} 帧缺少输入侧 -ss");
                Assert.IsTrue(call.Args.ToList().IndexOf("-i") == ssIndex + 2, "单帧抽取应使用输入侧快速定位 -ss 后接 -i");
                Assert.IsFalse(call.Args.Any(a => a.Contains("tile=", StringComparison.Ordinal)));
                frameTimes.Add(call.Args[ssIndex + 1]);
                Assert.IsTrue(call.Args.Any(a => a.Contains("scale=160:90", StringComparison.Ordinal)));
                CollectionAssert.Contains(call.Args, "-frames:v");
                StringAssert.EndsWith(call.LastArg, $".jpg");
            }
            Assert.AreEqual("0.6", frameTimes[0]);
            Assert.AreEqual("11.4", frameTimes[^1]);

            var compose = fake.Calls[^1];
            Assert.AreEqual(ThumbnailService.StripFrames, compose.Args.Count(a => a == "-i"));
            Assert.IsTrue(compose.Args.Any(a => a == "hstack=inputs=10"));
            StringAssert.Contains(compose.LastArg, ".part-");
            StringAssert.EndsWith(compose.LastArg, ".jpg");
            Assert.AreEqual(900, new FileInfo(stripOut!).Length);

            // 缓存命中：不再抽帧、不再回调、不启动新进程
            int callsBefore = fake.Calls.Count;
            int callbacksBefore = frameCallbacks.Count;
            Assert.AreEqual(stripOut, await ThumbnailService.EnsureStripProgressiveAsync(
                ffmpeg, video, fp, 12.0, (i, p) => { frameCallbacks.Add(i); return Task.CompletedTask; }, fake));
            Assert.AreEqual(callsBefore, fake.Calls.Count);
            Assert.AreEqual(callbacksBefore, frameCallbacks.Count);
        }
        finally
        {
            if (stripOut != null) MediaFiles.TryDelete(stripOut);
            MediaFiles.TryDelete(ThumbnailService.StripPath(fp));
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
