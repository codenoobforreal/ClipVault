using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>代理生成：经假 adapter 验证 -progress / scale 参数、缓存命中、失败清理与取消清理。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class ProxyServiceTests
{
    private static readonly double[] ProgressSteps = [0.2, 0.5, 0.9];

    [TestMethod]
    public void ProxyCachePrunesExpiredAndKeepsNewestByLastAccess()
    {
        string dir = TestPaths.NewDirectory("proxycache");
        try
        {
            string stale = Path.Combine(dir, "old_480p.mp4");
            File.WriteAllBytes(stale, new byte[2048]);
            File.SetLastAccessTimeUtc(stale, DateTime.UtcNow.AddDays(-ProxyService.ProxyTtlDays - 1));
            string kept = Path.Combine(dir, "new_720p.mp4");
            File.WriteAllBytes(kept, new byte[2048]);
            File.SetLastAccessTimeUtc(kept, DateTime.UtcNow);
            ProxyService.PruneCache(dir);
            Assert.IsFalse(File.Exists(stale), "超过 7 天未用的代理应淘汰");
            Assert.IsTrue(File.Exists(kept), "最近使用的代理应保留");

            string oldest = "";
            string newest = "";
            for (int i = 0; i < ProxyService.MaxCachedProxies + 5; i++)
            {
                string path = Path.Combine(dir, $"fp{i}_480p.mp4");
                File.WriteAllBytes(path, new byte[2048]);
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow.AddMinutes(i - 300));
                if (i == 0) oldest = path;
                if (i == ProxyService.MaxCachedProxies + 4) newest = path;
            }
            ProxyService.PruneCache(dir);
            Assert.IsTrue(File.Exists(newest));
            Assert.IsFalse(File.Exists(oldest));
            Assert.IsTrue(Directory.GetFiles(dir, "*_*p.mp4").Length <= ProxyService.MaxCachedProxies);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task ProxyServiceFakeAdapterGeneratesCommitsCachesAndCleansFailures()
    {
        string dir = TestPaths.NewDirectory("proxy");
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string fp = "stproxy" + Guid.NewGuid().ToString("N");
        string fpFail = "stproxyfail" + Guid.NewGuid().ToString("N");
        string fpCancel = "stproxycancel" + Guid.NewGuid().ToString("N");
        string? proxyOut = null;
        try
        {
            var progress = new List<ProxyProgress>();
            var fake = new FakeMediaProcess
            {
                Handler = (call, onProgress, _) =>
                {
                    foreach (double fraction in ProgressSteps)
                        onProgress?.Invoke(new MediaProgress { Fraction = fraction, OutSeconds = 10 * fraction, Speed = 1.5 });
                    File.WriteAllBytes(call.LastArg, new byte[2048]);
                    return Task.FromResult(new MediaProcessResult
                    {
                        ToolName = "ffmpeg",
                        ExitCode = 0,
                        OutSeconds = 9.8,
                        Speed = 1.6,
                    });
                },
            };
            var service = new ProxyService(ffmpeg, fake);
            proxyOut = await service.EnsureProxyAsync(video, fp, 480, 10,
                new InlineProgress<ProxyProgress>(progress.Add), CancellationToken.None);
            var call = fake.Calls[0];
            CollectionAssert.Contains(call.Args, "-progress");
            CollectionAssert.Contains(call.Args, "pipe:1");
            CollectionAssert.Contains(call.Args, "-nostats");
            CollectionAssert.Contains(call.Args, "scale=-2:480");
            StringAssert.Contains(call.LastArg, ".part-");
            Assert.AreNotEqual(proxyOut, call.LastArg);
            Assert.AreEqual(10, call.ExpectedDurationSeconds, 1e-9);
            Assert.AreEqual(4, progress.Count);
            Assert.AreEqual(0.2, progress[0].Fraction, 1e-9);
            Assert.AreEqual(0.5, progress[1].Fraction, 1e-9);
            Assert.AreEqual(0.9, progress[2].Fraction, 1e-9);
            Assert.AreEqual(1.0, progress[3].Fraction, 1e-9);
            Assert.AreEqual(9.8, progress[3].OutSeconds, 1e-9);
            Assert.AreEqual(ProxyService.ProxyPath(fp, 480), proxyOut);
            Assert.AreEqual(2048, new FileInfo(proxyOut).Length);

            int callsBeforeCache = fake.Calls.Count;
            Assert.AreEqual(proxyOut, await service.EnsureProxyAsync(video, fp, 480, 10, null, CancellationToken.None));
            Assert.AreEqual(callsBeforeCache, fake.Calls.Count);

            fake.Handler = (call, _, _) =>
            {
                File.WriteAllBytes(call.LastArg, new byte[2048]);
                return Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffmpeg",
                    ExitCode = 7,
                    Stderr = "proxy-broken-ERRTAIL",
                });
            };
            string failError = await CaptureInvalidOperationAsync(
                () => service.EnsureProxyAsync(video, fpFail, 720, 10, null, CancellationToken.None));
            StringAssert.Contains(failError, "proxy-broken-ERRTAIL");
            StringAssert.Contains(failError, "ffmpeg 失败（退出码 7）");
            Assert.IsFalse(File.Exists(ProxyService.ProxyPath(fpFail, 720)));
            Assert.IsFalse(Directory.EnumerateFiles(AppPaths.ProxiesDir, fpFail + "*").Any());

            using var cancelCts = new CancellationTokenSource();
            fake.Handler = (call, _, _) =>
            {
                File.WriteAllBytes(call.LastArg, new byte[2048]);
                cancelCts.Cancel();
                cancelCts.Token.ThrowIfCancellationRequested();
                return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
            };
            bool canceled = false;
            try
            {
                await service.EnsureProxyAsync(video, fpCancel, 480, 10, null, cancelCts.Token);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            Assert.IsTrue(canceled);
            Assert.IsFalse(File.Exists(ProxyService.ProxyPath(fpCancel, 480)));
            Assert.IsFalse(Directory.EnumerateFiles(AppPaths.ProxiesDir, fpCancel + "*").Any());
        }
        finally
        {
            if (proxyOut != null) MediaFiles.TryDelete(proxyOut);
            MediaFiles.TryDelete(ProxyService.ProxyPath(fp, 480));
            MediaFiles.TryDelete(ProxyService.ProxyPath(fpFail, 720));
            MediaFiles.TryDelete(ProxyService.ProxyPath(fpCancel, 480));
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
