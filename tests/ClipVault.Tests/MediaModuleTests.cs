using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>
/// 媒体进程 module 的常跑单测（不启动真实 ffmpeg/libmpv）：临时文件原子提交、
/// 探测/关键帧/代理/缩略图/剪辑经 fake adapter 的命令与清理，以及播放源状态机假 proxy 生成。
/// 真实进程进度/失败/取消保留在 --selftest-media 集成冒烟。
/// </summary>
[TestClass]
public sealed class MediaModuleTests
{
    private const string OriginalPath = @"C:\media\fake-source.mp4";
    private static readonly double[] ProgressSteps = [0.2, 0.5, 0.9];

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class FakeSourcePlayer : IPlaybackSourcePlayer
    {
        public string CurrentPath { get; private set; } = "";
        public double Position { get; set; }
        public bool IsPaused { get; set; }
        public bool EofReached { get; set; }
        public List<string> Loaded { get; } = new();
        public List<double> Seeks { get; } = new();
        public void LoadFile(string path) { CurrentPath = path; Loaded.Add(path); }
        public void SeekExact(double seconds) => Seeks.Add(seconds);
        public void SetPaused(bool paused) => IsPaused = paused;
    }

    private sealed class FakeSourceHost : IPlaybackSourceHost
    {
        public bool IsClosing { get; set; }
        public bool HasFile { get; set; }
        public string SelectedQualityKey { get; set; } = PlaybackSourceMachine.SourceKey;
        public List<string> ProxyStatuses { get; } = new();
        public List<string> Statuses { get; } = new();
        public List<string> SilentQualitySelections { get; } = new();
        public List<(bool Paused, bool Ended, double? Position)> UiStates { get; } = new();
        public int BadgeUpdates { get; private set; }
        public void PostToUi(Action action) => action();
        public void SetSelectedQualitySilently(string key) { SilentQualitySelections.Add(key); SelectedQualityKey = key; }
        public void SetProxyStatus(string text) => ProxyStatuses.Add(text);
        public void SetStatus(string text) => Statuses.Add(text);
        public void SetHasFile(bool hasFile) => HasFile = hasFile;
        public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
            => UiStates.Add((paused, ended, positionSeconds));
        public void RefreshPlaybackBadge() => BadgeUpdates++;
        public void Log(string message) { }
    }

    [TestMethod]
    public void MediaTempFileCommitsAtomicallyAndCleansAborted()
    {
        string dir = NewTempDir();
        try
        {
            string target = Path.Combine(dir, "atomic.bin");
            byte[] bytes = SelfTestSupport.MakeBytes(1500, 41);
            string tempName = "";
            bool seen = false;
            using (var tmp = MediaTempFile.Beside(target))
            {
                tempName = Path.GetFileName(tmp.TempPath);
                seen = tmp.TempPath != target && tempName.StartsWith("atomic.part-", StringComparison.Ordinal);
                File.WriteAllBytes(tmp.TempPath, bytes);
                tmp.Commit();
            }
            Assert.IsTrue(seen);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(target));
            Assert.IsFalse(Directory.EnumerateFiles(dir, "atomic.part-*").Any());

            string aborted = Path.Combine(dir, "aborted.bin");
            string abortedTemp;
            using (var tmp = MediaTempFile.Beside(aborted))
            {
                abortedTemp = tmp.TempPath;
                File.WriteAllBytes(tmp.TempPath, bytes);
            }
            Assert.IsFalse(File.Exists(aborted));
            Assert.IsFalse(File.Exists(abortedTemp));

            string usable = Path.Combine(dir, "usable.bin");
            File.WriteAllBytes(usable, new byte[600]);
            Assert.IsTrue(MediaFiles.IsUsable(usable, 500));
            Assert.IsFalse(MediaFiles.IsUsable(usable, 1024));
            Assert.IsFalse(MediaFiles.IsUsable(Path.Combine(dir, "nope.bin"), 500));
            MediaFiles.TryDelete(usable);
            Assert.IsFalse(File.Exists(usable));
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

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
        string ffprobe = NewExistingFile("ffprobe.exe");
        string video = NewExistingFile("video.mp4", 1500);
        string dir = Path.GetDirectoryName(ffprobe)!;
        try
        {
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
            Assert.IsTrue(probeFake.Calls[0].Args.Contains("-show_format"));
            Assert.IsTrue(probeFake.Calls[0].Args.Contains("-show_streams"));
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
            Assert.IsTrue(clipFake.Calls[0].Args.Contains("-show_streams"));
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
            DeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void UnifiedProbeParseSkipsAttachedCoverAndFallsBackDuration()
    {
        string dir = NewTempDir();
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
            DeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task KeyframeServiceFakeAdapterAndPureParse()
    {
        string ffprobe = NewExistingFile("ffprobe.exe");
        string video = NewExistingFile("video.mp4");
        string dir = Path.GetDirectoryName(ffprobe)!;
        try
        {
            var fake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = "0.000000\n\n2.000000,\nN/A\n2.000000\n4.000000\n1.000000\n",
                }),
            };
            var keys = await KeyframeService.GetKeyframesAsync(ffprobe, video, fake);
            Assert.AreEqual(1, fake.Calls.Count);
            Assert.IsTrue(fake.Calls[0].Args.Contains("-skip_frame"));
            Assert.IsTrue(fake.Calls[0].Args.Contains("nokey"));
            Assert.AreEqual(3, keys.Count);
            Assert.AreEqual(0.0, keys[0], 1e-6);
            Assert.AreEqual(2.0, keys[1], 1e-6);
            Assert.AreEqual(4.0, keys[2], 1e-6);

            var pure = KeyframeService.Parse("0.5\n1.5\n1.5000001\n");
            Assert.AreEqual(2, pure.Count);

            fake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 1,
                Stderr = "keyframes-failed",
            });
            Assert.AreEqual(0, (await KeyframeService.GetKeyframesAsync(ffprobe, video, fake)).Count);
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task ProxyServiceFakeAdapterGeneratesCommitsCachesAndCleansFailures()
    {
        string ffmpeg = NewExistingFile("ffmpeg.exe");
        string video = NewExistingFile("video.mp4");
        string dir = Path.GetDirectoryName(ffmpeg)!;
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
            Assert.IsTrue(call.Args.Contains("-progress"));
            Assert.IsTrue(call.Args.Contains("pipe:1"));
            Assert.IsTrue(call.Args.Contains("-nostats"));
            Assert.IsTrue(call.Args.Contains("scale=-2:480"));
            Assert.IsTrue(call.LastArg.Contains(".part-", StringComparison.Ordinal));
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
            StringAssert.Contains(failError, "ffmpeg 失败（退出码 7）");
            StringAssert.Contains(failError, "proxy-broken-ERRTAIL");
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
            DeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task ThumbnailServiceFakeAdapterCommitsAndCaches()
    {
        string ffmpeg = NewExistingFile("ffmpeg.exe");
        string video = NewExistingFile("video.mp4");
        string dir = Path.GetDirectoryName(ffmpeg)!;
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
            Assert.IsTrue(call.Args.Contains("-frames:v"));
            Assert.IsTrue(call.LastArg.Contains(".part-", StringComparison.Ordinal));
            Assert.IsTrue(call.LastArg.EndsWith(".jpg", StringComparison.Ordinal));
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
            DeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task EditServiceFakeAdapterSingleCutInjectsFfmpegAndFfprobe()
    {
        string dir = NewTempDir();
        try
        {
            string ffmpeg = Path.Combine(dir, "ffmpeg.exe");
            string ffprobe = Path.Combine(dir, "ffprobe.exe");
            string source = Path.Combine(dir, "source.mp4");
            File.WriteAllBytes(ffmpeg, new byte[64]);
            File.WriteAllBytes(ffprobe, new byte[64]);
            File.WriteAllBytes(source, new byte[64]);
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
            Assert.IsTrue(fake.Calls[0].Args.Contains("-ss"));
            Assert.IsTrue(fake.Calls[0].Args.Contains("2"));
            Assert.IsTrue(fake.Calls[0].Args.Contains("-to"));
            Assert.IsTrue(fake.Calls[0].Args.Contains("6"));
            Assert.IsTrue(fake.Calls[0].Args.Contains("-c"));
            Assert.IsTrue(fake.Calls[0].Args.Contains("copy"));
            Assert.IsTrue(fake.Calls[0].LastArg.Contains(".part-", StringComparison.Ordinal));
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
            DeleteDirectory(dir);
        }
    }

    [TestMethod]
    public async Task PlaybackSourceMachineGeneratesSwitchBackAndFallsBackOnProxyFailure()
    {
        string ffmpeg = NewExistingFile("ffmpeg.exe");
        string ffmpegDir = Path.GetDirectoryName(ffmpeg)!;
        string proxyFp = "machinesrc" + Guid.NewGuid().ToString("N");
        string proxyPath = ProxyService.ProxyPath(proxyFp, 480);
        try
        {
            var proxyOk = new ProxyService(ffmpeg, new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    File.WriteAllBytes(call.LastArg, new byte[4096]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            });
            var host = new FakeSourceHost();
            var player = new FakeSourcePlayer();
            var machine = new PlaybackSourceMachine(host, () => proxyOk, ffmpeg) { Player = player };
            machine.BeginOpen();
            machine.SetOpenedMedia(OriginalPath, proxyFp, 12.0, 1080);
            machine.LoadOriginal();
            machine.OnFileLoaded();
            Assert.IsTrue(host.HasFile);
            Assert.AreEqual(1, machine.FileLoadedSeq);
            Assert.AreEqual(OriginalPath, machine.LastLoadedPath);
            Assert.AreEqual("原片", machine.CurrentSourceLabel);
            Assert.IsFalse(machine.IsCurrentProxy);

            player.Position = 3.0;
            player.SetPaused(true);
            host.SelectedQualityKey = "480p";
            machine.SelectQuality("480p");
            bool loaded = await SelfTestSupport.WaitUntilAsync(() => player.Loaded.Count >= 2, 8000, 20);
            Assert.IsTrue(loaded);
            machine.OnFileLoaded();
            Assert.AreEqual(proxyPath, player.Loaded[1]);
            Assert.AreEqual("480p 代理", machine.CurrentSourceLabel);
            Assert.IsTrue(machine.IsCurrentProxy);
            Assert.AreEqual(1, player.Seeks.Count);
            Assert.AreEqual(3.0, player.Seeks[0], 1e-9);
            Assert.IsTrue(player.IsPaused);
            Assert.IsTrue(host.ProxyStatuses.Contains("480p 代理已就绪"));
            Assert.IsFalse(machine.HasActiveProxyJob);

            host.SelectedQualityKey = "source";
            machine.SelectQuality("source");
            Assert.IsTrue(player.Loaded.Count >= 3);
            machine.OnFileLoaded();
            Assert.AreEqual(OriginalPath, player.Loaded[2]);
            Assert.AreEqual("原片", machine.CurrentSourceLabel);
            Assert.IsFalse(machine.IsCurrentProxy);
            Assert.AreEqual(2, player.Seeks.Count);
            Assert.AreEqual(3.0, player.Seeks[1], 1e-9);
            Assert.IsTrue(player.IsPaused);

            var proxyFail = new ProxyService(ffmpeg, new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffmpeg",
                    ExitCode = 1,
                    Stderr = "simulated proxy failure",
                }),
            });
            var failHost = new FakeSourceHost();
            var failPlayer = new FakeSourcePlayer();
            var failing = new PlaybackSourceMachine(failHost, () => proxyFail, ffmpeg) { Player = failPlayer };
            failing.BeginOpen();
            failing.SetOpenedMedia(OriginalPath, "machinefail" + Guid.NewGuid().ToString("N"), 12.0, 1080);
            failing.LoadOriginal();
            failing.OnFileLoaded();
            failHost.SelectedQualityKey = "720p";
            failing.SelectQuality("720p");
            bool fellBack = await SelfTestSupport.WaitUntilAsync(() => failHost.SilentQualitySelections.Count > 0, 8000, 20);
            Assert.IsTrue(fellBack);
            Assert.AreEqual("source", failHost.SelectedQualityKey);
            Assert.IsTrue(failHost.ProxyStatuses.Contains("代理生成失败，已回退原片"));
            Assert.IsTrue(failHost.Statuses.Any(s => s.Contains("代理生成失败：") && s.Contains("simulated proxy failure")));
            Assert.AreEqual(1, failPlayer.Loaded.Count);
            Assert.AreEqual("原片", failing.CurrentSourceLabel);
            Assert.IsFalse(failing.IsCurrentProxy);
            Assert.IsFalse(failing.HasActiveProxyJob);
        }
        finally
        {
            MediaFiles.TryDelete(proxyPath);
            DeleteDirectory(ffmpegDir);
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

    private static string NewTempDir()
    {
        string dir = Path.Combine(TestEnvironment.Root, "media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string NewExistingFile(string name, int size = 64)
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private static void DeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // 清理失败不影响断言
        }
    }
}
