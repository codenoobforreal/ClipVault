using System.Globalization;
using ClipVault.Config;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>
/// 关键帧渐进加载会话：后台低优先级流式补齐并增量发布、优先窗口探针与覆盖去重、
/// 全量完成写缓存/再打开命中缓存、失败与空结果不入缓存。
/// </summary>
[TestClass]
[TestCategory("Integration")]
public sealed class KeyframeSessionTests
{
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(15);
        }
        return condition();
    }

    private static MediaProcessResult Ok(string stdout = "") =>
        new() { ToolName = "ffprobe", ExitCode = 0, Stdout = stdout };

    private static string Packet(double seconds) =>
        seconds.ToString("0.000", CultureInfo.InvariantCulture) + ",K__";

    [TestMethod]
    public async Task BackgroundScanStreamsIncrementallyAndFillsCache()
    {
        string dir = TestPaths.NewDirectory("kfsession-bg");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var cache = new KeyframeCache(Path.Combine(dir, "library.db"), AppConfig.DefaultKeyframeCacheCapacity, AppConfig.DefaultKeyframeCacheTtlDays);
            var snapshots = new List<IReadOnlyList<double>>();
            var fake = new FakeMediaProcess
            {
                StreamHandler = (_, onLine, _) =>
                {
                    for (int i = 0; i < 250; i++) onLine(Packet(i * 0.1));
                    onLine("1.234000,___"); // 非关键帧不进入列表
                    return Task.FromResult(Ok());
                },
            };
            var session = new KeyframeSession(ffprobe, video, cache, fake, fake);
            session.Changed += list =>
            {
                lock (snapshots) snapshots.Add(list);
            };
            session.Start();
            var full = await session.EnsureCompleteAsync();

            Assert.IsTrue(session.IsComplete);
            Assert.AreEqual(250, full.Count);
            Assert.AreEqual(24.9, full[^1], 1e-6);
            Assert.AreEqual(1, fake.StreamCalls.Count);
            Assert.AreEqual(MediaProcessPriority.BelowNormal, fake.StreamCalls[0].Priority);
            CollectionAssert.Contains(fake.StreamCalls[0].Args, KeyframeService.PacketFields);
            CollectionAssert.Contains(fake.StreamCalls[0].Args, "-threads");
            Assert.AreEqual(0, fake.Calls.Count, "后台补齐不应触发窗口探针");

            lock (snapshots)
            {
                Assert.IsTrue(snapshots.Count >= 2, $"应有增量发布，实际 {snapshots.Count} 次");
                Assert.IsTrue(snapshots[0].Count < full.Count, "首次发布应为部分结果");
                Assert.AreEqual(full.Count, snapshots[^1].Count, "末次发布应为全量");
            }

            var fi = new FileInfo(video);
            Assert.IsTrue(cache.TryGet(video, fi.Length, fi.LastWriteTimeUtc.Ticks, out var cached));
            Assert.AreEqual(250, cached.Count);

            // 再次打开同一文件：命中缓存，不启动任何 ffprobe
            var fake2 = new FakeMediaProcess
            {
                StreamHandler = (_, _, _) => throw new AssertFailedException("命中缓存时不应启动后台扫描"),
                Handler = (_, _, _) => throw new AssertFailedException("命中缓存时不应启动窗口探针"),
            };
            using var session2 = new KeyframeSession(ffprobe, video, cache, fake2, fake2);
            session2.Start();
            var again = await session2.EnsureCompleteAsync();
            Assert.IsTrue(session2.IsComplete);
            Assert.AreEqual(250, again.Count);
            Assert.AreEqual(0, fake2.StreamCalls.Count);
            Assert.AreEqual(0, fake2.Calls.Count);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task WindowProbePrefersPlayheadRangeAndSkipsCoveredIntervals()
    {
        string dir = TestPaths.NewDirectory("kfsession-window");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeMediaProcess
            {
                StreamHandler = async (_, onLine, _) =>
                {
                    onLine(Packet(0));
                    await release.Task.ConfigureAwait(false);
                    onLine(Packet(2));
                    return Ok();
                },
                Handler = (_, _, _) => Task.FromResult(Ok(Packet(4) + "\n" + Packet(6) + "\n" + "5.000000,___\n")),
            };
            using var session = new KeyframeSession(ffprobe, video, null, fake, fake);
            session.Start();
            session.RequestWindow(5.0);

            bool windowLanded = await WaitUntilAsync(() =>
            {
                var s = session.Snapshot();
                return s.Contains(4.0) && s.Contains(6.0);
            });
            Assert.IsTrue(windowLanded, "窗口探针结果应尽快合入");
            Assert.AreEqual(1, fake.Calls.Count);
            CollectionAssert.Contains(fake.Calls[0].Args, "-read_intervals");
            CollectionAssert.Contains(fake.Calls[0].Args, "0%+30"); // center 5 ±15，加 10s 余量
            Assert.IsFalse(session.IsComplete, "后台全量尚未完成");

            // 已被窗口覆盖的请求不重复探测
            session.RequestWindow(4.0);
            await Task.Delay(80);
            Assert.AreEqual(1, fake.Calls.Count);

            // 覆盖范围外的跳转触发新窗口
            session.RequestWindow(300.0);
            Assert.IsTrue(await WaitUntilAsync(() => fake.Calls.Count == 2), "跳转到未覆盖位置应发起窗口探针");
            CollectionAssert.Contains(fake.Calls[1].Args, "-read_intervals");
            CollectionAssert.Contains(fake.Calls[1].Args, "285%+40");

            release.SetResult(true);
            var full = await session.EnsureCompleteAsync();
            Assert.IsTrue(session.IsComplete);
            Assert.IsTrue(full.Contains(0.0) && full.Contains(2.0) && full.Contains(4.0) && full.Contains(6.0));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task FailedAndEmptyScansAreNotCached()
    {
        string dir = TestPaths.NewDirectory("kfsession-fail");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var cache = new KeyframeCache(Path.Combine(dir, "library.db"), AppConfig.DefaultKeyframeCacheCapacity, AppConfig.DefaultKeyframeCacheTtlDays);
            var fi = new FileInfo(video);

            var failed = new FakeMediaProcess
            {
                StreamHandler = (_, onLine, _) =>
                {
                    onLine(Packet(2));
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffprobe", ExitCode = 1, Stderr = "boom" });
                },
            };
            using (var s1 = new KeyframeSession(ffprobe, video, cache, failed, failed))
            {
                s1.Start();
                var partial = await s1.EnsureCompleteAsync();
                Assert.IsFalse(s1.IsComplete);
                Assert.AreEqual(1, partial.Count);
                Assert.AreEqual(2.0, partial[0], 1e-6);
            }
            Assert.IsFalse(cache.TryGet(video, fi.Length, fi.LastWriteTimeUtc.Ticks, out _), "失败结果不得缓存");

            var empty = new FakeMediaProcess
            {
                StreamHandler = (_, _, _) => Task.FromResult(Ok()),
            };
            using (var s2 = new KeyframeSession(ffprobe, video, cache, empty, empty))
            {
                s2.Start();
                var none = await s2.EnsureCompleteAsync();
                Assert.IsTrue(s2.IsComplete);
                Assert.AreEqual(0, none.Count);
            }
            Assert.IsFalse(cache.TryGet(video, fi.Length, fi.LastWriteTimeUtc.Ticks, out _), "空结果不得缓存");
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task WindowProbeFallsBackToDecodeProbeOnInvalidTimestamps()
    {
        string dir = TestPaths.NewDirectory("kfsession-winfb");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int handlerCalls = 0;
            var fake = new FakeMediaProcess
            {
                StreamHandler = async (_, onLine, _) =>
                {
                    onLine(Packet(0));
                    await release.Task.ConfigureAwait(false);
                    onLine(Packet(2));
                    return Ok();
                },
                Handler = (call, _, _) =>
                {
                    int n = Interlocked.Increment(ref handlerCalls);
                    bool packetPath = call.Args.Contains(KeyframeService.PacketFields);
                    if (packetPath)
                    {
                        return Task.FromResult(Ok("N/A,K__\n-0.040000,K__\n"));
                    }
                    return Task.FromResult(Ok("4.000000\n6.000000\n"));
                },
            };
            using var session = new KeyframeSession(ffprobe, video, null, fake, fake, threads: 3);
            session.Start();
            session.RequestWindow(5.0);

            bool landed = await WaitUntilAsync(() =>
            {
                var s = session.Snapshot();
                return s.Contains(4.0) && s.Contains(6.0);
            });
            Assert.IsTrue(landed, "packet 时间戳异常时应改用解码探针并合入结果");
            Assert.AreEqual(2, handlerCalls, "应先 packet 探针，再解码兜底探针");
            Assert.IsTrue(fake.Calls.Count == 2);
            var decodeArgs = fake.Calls[1].Args;
            Assert.IsTrue(decodeArgs.Contains("-skip_frame"));
            Assert.IsTrue(decodeArgs.Contains("nokey"));
            Assert.IsTrue(decodeArgs.Contains("-read_intervals"));
            Assert.IsTrue(decodeArgs.Contains("0%+30"));
            Assert.AreEqual("3", decodeArgs[decodeArgs.ToList().IndexOf("-threads") + 1]);

            release.SetResult(true);
            var full = await session.EnsureCompleteAsync();
            Assert.IsTrue(session.IsComplete);
            Assert.IsTrue(full.Contains(0.0) && full.Contains(2.0) && full.Contains(4.0) && full.Contains(6.0));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task FullScanFallsBackToDecodeWhenEmptyOrFirstKeyframeLate()
    {
        string dir = TestPaths.NewDirectory("kfsession-fullfb");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            var cache = new KeyframeCache(Path.Combine(dir, "library.db"), AppConfig.DefaultKeyframeCacheCapacity, AppConfig.DefaultKeyframeCacheTtlDays);

            // 情形 A：packet 路径首个关键帧明显偏晚（5s）→ 解码路径重扫出 0/2/4
            string videoA = TestPaths.NewFile(dir, "late.mp4");
            var fakeA = new FakeMediaProcess
            {
                StreamHandler = (call, onLine, _) =>
                {
                    if (call.Args.Contains(KeyframeService.PacketFields))
                    {
                        onLine(Packet(5));
                    }
                    else
                    {
                        onLine("0.000000");
                        onLine("2.000000");
                        onLine("4.000000");
                    }
                    return Task.FromResult(Ok());
                },
            };
            using (var sA = new KeyframeSession(ffprobe, videoA, cache, fakeA, fakeA))
            {
                sA.Start();
                var full = await sA.EnsureCompleteAsync();
                Assert.IsTrue(sA.IsComplete);
                Assert.AreEqual(2, fakeA.StreamCalls.Count, "偏晚的首关键帧应触发解码兜底重扫");
                Assert.IsTrue(fakeA.StreamCalls[0].Args.Contains(KeyframeService.PacketFields));
                Assert.IsTrue(fakeA.StreamCalls[1].Args.Contains("-skip_frame"));
                Assert.IsTrue(fakeA.StreamCalls[1].Args.Contains("nokey"));
                Assert.AreEqual(3, full.Count);
                Assert.AreEqual(0.0, full[0], 1e-6);
                Assert.AreEqual(4.0, full[2], 1e-6);
            }
            var fiA = new FileInfo(videoA);
            Assert.IsTrue(cache.TryGet(videoA, fiA.Length, fiA.LastWriteTimeUtc.Ticks, out var cachedA));
            Assert.AreEqual(3, cachedA.Count);

            // 情形 B：packet 路径失败（退出码非 0）→ 解码路径兜底成功并缓存
            string videoB = TestPaths.NewFile(dir, "failed.mp4");
            var fakeB = new FakeMediaProcess
            {
                StreamHandler = (call, onLine, _) =>
                {
                    if (call.Args.Contains(KeyframeService.PacketFields))
                    {
                        return Task.FromResult(new MediaProcessResult { ToolName = "ffprobe", ExitCode = 1, Stderr = "index broken" });
                    }
                    onLine("0.000000");
                    onLine("2.500000");
                    return Task.FromResult(Ok());
                },
            };
            using (var sB = new KeyframeSession(ffprobe, videoB, cache, fakeB, fakeB))
            {
                sB.Start();
                var full = await sB.EnsureCompleteAsync();
                Assert.IsTrue(sB.IsComplete);
                Assert.AreEqual(2, fakeB.StreamCalls.Count);
                Assert.AreEqual(2, full.Count);
                Assert.AreEqual(2.5, full[1], 1e-6);
            }
            var fiB = new FileInfo(videoB);
            Assert.IsTrue(cache.TryGet(videoB, fiB.Length, fiB.LastWriteTimeUtc.Ticks, out var cachedB));
            Assert.AreEqual(2, cachedB.Count);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task CustomWindowRadiusAndThreadsAreAppliedToProbes()
    {
        string dir = TestPaths.NewDirectory("kfsession-params");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeMediaProcess
            {
                StreamHandler = async (_, onLine, _) =>
                {
                    onLine(Packet(0));
                    await release.Task.ConfigureAwait(false);
                    return Ok();
                },
                Handler = (_, _, _) => Task.FromResult(Ok(Packet(40) + "\n")),
            };
            using var session = new KeyframeSession(ffprobe, video, null, fake, fake, windowRadiusSeconds: 30, threads: 3);
            session.Start();
            session.RequestWindow(40.0);

            Assert.IsTrue(await WaitUntilAsync(() => fake.Calls.Count == 1), "应发起窗口探针");
            var args = fake.Calls[0].Args;
            Assert.IsTrue(args.Contains("-read_intervals"));
            Assert.IsTrue(args.Contains("10%+70"), "center 40 半径 30 → 起点 10、时长 60+10=70");
            Assert.AreEqual("3", args[args.ToList().IndexOf("-threads") + 1]);
            Assert.IsTrue(await WaitUntilAsync(() => session.Snapshot().Contains(40.0)));
            Assert.AreEqual("3", fake.StreamCalls[0].Args[fake.StreamCalls[0].Args.ToList().IndexOf("-threads") + 1]);

            release.SetResult(true);
            await session.EnsureCompleteAsync();
            Assert.IsTrue(session.IsComplete);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
