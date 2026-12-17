using System.Diagnostics;
using System.Globalization;
using System.Text;
using ClipVault.Editing;
using ClipVault.Media;
using ClipVault.Playback;

namespace ClipVault.Verification;

/// <summary>
/// 媒体进程 module 流程验证（无窗口）：真 adapter（ffmpeg/ffprobe 进度、失败、取消）、fake adapter
/// （探测、关键帧、代理、缩略图、剪辑单段裁剪均经 seam 注入，不启动真实工具）与播放源状态机假 player / 假 proxy。
/// 使用独立临时目录与唯一指纹，不污染正式媒体库与缓存。
/// </summary>
internal sealed class MediaVerification
{
    private readonly MediaTools _tools;
    public MediaVerification(MediaTools tools) => _tools = tools;

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public InlineProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }

    /// <summary>假播放器适配器：记录 LoadFile / Seek / SetPaused，不触发真实 mpv 事件。</summary>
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
        public void SetPaused(bool paused) { IsPaused = paused; }
    }

    /// <summary>假宿主：记录状态机回传的显示更新，不依赖窗口与视图模型。</summary>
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

    public async Task<SelfTestReport> RunAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "media";
        var total = Stopwatch.StartNew();

        string tempDir = Path.Combine(AppPaths.DataDir, $"selftest-media-{Guid.NewGuid():N}");
        var cleanupProxyPaths = new List<string>();
        var cleanupThumbPaths = new List<string>();

        try
        {
            Directory.CreateDirectory(tempDir);
            if (_tools.FfmpegPath.Length == 0 || _tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffmpeg.exe / ffprobe.exe，无法运行媒体进程自测");

            // ---------- 1. 真实 adapter：-progress pipe:1 解析 ----------
            string progressOut = Path.Combine(tempDir, "real_progress.mp4");
            var progressEvents = new List<MediaProgress>();
            var argsProgress = new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24",
                "-t", "1.2", "-c:v", "libx264", "-preset", "ultrafast",
                "-pix_fmt", "yuv420p", "-g", "24", "-an",
                "-progress", "pipe:1", "-nostats", progressOut,
            };
            var realRes = await SystemMediaProcess.Instance.RunAsync(
                _tools.FfmpegPath, argsProgress, 1.2, p => progressEvents.Add(p), CancellationToken.None);
            bool realProgressOk = realRes.ExitCode == 0 && realRes.ToolName == "ffmpeg"
                && File.Exists(progressOut) && new FileInfo(progressOut).Length > 0
                && progressEvents.Count > 0
                && progressEvents.All(p => p.Fraction >= 0 && p.Fraction <= 0.999)
                && progressEvents[^1].Fraction > 0
                && realRes.Stdout.Contains("out_time_", StringComparison.Ordinal);
            report.Metrics["real_progress_events"] = progressEvents.Count;
            report.Metrics["real_progress_last_fraction"] = progressEvents.Count > 0 ? progressEvents[^1].Fraction : 0;
            report.Metrics["real_out_seconds"] = realRes.OutSeconds;
            report.AddCheck("真实进程 adapter：ffmpeg -progress 解析并生成文件", realProgressOk,
                $"退出码={realRes.ExitCode}，工具={realRes.ToolName}，输出={new FileInfo(progressOut).Length} B，进度事件={progressEvents.Count}，末比例={(progressEvents.Count > 0 ? progressEvents[^1].Fraction : -1):0.000}，OutSeconds={realRes.OutSeconds:0.000}，stdout 含 out_time_={(realRes.Stdout.Contains("out_time_", StringComparison.Ordinal))}");

            // ---------- 2. 真实 adapter：非零退出与统一错误/尾部截断 ----------
            var badArgs = new[]
            {
                "-hide_banner", "-loglevel", "error",
                "-i", Path.Combine(tempDir, "missing-input.mp4"), "-f", "null", "-",
            };
            var badRes = await SystemMediaProcess.Instance.RunAsync(_tools.FfmpegPath, badArgs, ct: CancellationToken.None);
            string badMessage = "";
            try { badRes.EnsureSuccess(); }
            catch (InvalidOperationException ex) { badMessage = ex.Message; }
            string head = new string('h', 600);
            var longRes = new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 2, Stderr = head + "TAIL-VISIBLE" };
            string longMessage = "";
            try { longRes.EnsureSuccess(); }
            catch (InvalidOperationException ex) { longMessage = ex.Message; }
            bool failureOk = badRes.ExitCode != 0 && badRes.ToolName == "ffmpeg"
                && badMessage.Contains("ffmpeg 失败（退出码 ", StringComparison.Ordinal)
                && longMessage.Contains("TAIL-VISIBLE", StringComparison.Ordinal)
                && longMessage.Length < 440;
            report.Metrics["real_failure_exit_code"] = badRes.ExitCode;
            report.AddCheck("真实进程 adapter：非零退出统一错误并截断 stderr 尾部", failureOk,
                $"真实退出码={badRes.ExitCode}，错误=「{(badMessage.Length > 80 ? badMessage[..80] + "…" : badMessage)}」，长 stderr 错误长度={longMessage.Length}，含尾部标记={longMessage.Contains("TAIL-VISIBLE", StringComparison.Ordinal)}");

            // ---------- 3. MediaTempFile 原子提交/清理与 MediaFiles ----------
            string atomicTarget = Path.Combine(tempDir, "atomic.bin");
            byte[] atomicBytes = SelfTestSupport.MakeBytes(1500, 41);
            string atomicTempName = "";
            bool atomicSeen = false;
            using (var tmp = MediaTempFile.Beside(atomicTarget))
            {
                atomicTempName = Path.GetFileName(tmp.TempPath);
                atomicSeen = tmp.TempPath != atomicTarget && atomicTempName.StartsWith("atomic.part-", StringComparison.Ordinal);
                await File.WriteAllBytesAsync(tmp.TempPath, atomicBytes);
                tmp.Commit();
            }
            bool committedOk = File.Exists(atomicTarget)
                && File.ReadAllBytes(atomicTarget).SequenceEqual(atomicBytes)
                && !Directory.EnumerateFiles(tempDir, "atomic.part-*").Any();
            string abortedTarget = Path.Combine(tempDir, "aborted.bin");
            string abortedTempPath = "";
            using (var tmp = MediaTempFile.Beside(abortedTarget))
            {
                abortedTempPath = tmp.TempPath;
                await File.WriteAllBytesAsync(tmp.TempPath, atomicBytes);
            }
            bool abortedOk = !File.Exists(abortedTarget) && !File.Exists(abortedTempPath);
            string usablePath = Path.Combine(tempDir, "usable.bin");
            await File.WriteAllBytesAsync(usablePath, new byte[600]);
            bool usableOk = MediaFiles.IsUsable(usablePath, 500) && !MediaFiles.IsUsable(usablePath, 1024)
                && !MediaFiles.IsUsable(Path.Combine(tempDir, "nope.bin"), 500);
            MediaFiles.TryDelete(usablePath);
            string subDir = Path.Combine(tempDir, "sub");
            Directory.CreateDirectory(subDir);
            MediaFiles.TryDeleteDirectory(subDir);
            bool tempOk = atomicSeen && committedOk && abortedOk && usableOk && !Directory.Exists(subDir);
            report.AddCheck("MediaTempFile 原子提交/未提交清理与 MediaFiles 阈值", tempOk,
                $"临时名={atomicTempName}，原子提交={committedOk}，未提交清理={abortedOk}，阈值检查={usableOk}，目录清理={!Directory.Exists(subDir)}");

            // ---------- 4. MediaProbe 经 fake adapter ----------
            const string probeJson = """
                {"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"12.5","size":"1000","bit_rate":"800000"},
                 "streams":[
                   {"codec_type":"video","codec_name":"h264","profile":"High","width":1920,"height":1080,"pix_fmt":"yuv420p","avg_frame_rate":"24/1","r_frame_rate":"24/1","bit_rate":"700000"},
                   {"codec_type":"audio","codec_name":"aac","sample_rate":"48000","channels":2,"bit_rate":"100000"}
                 ]}
                """;
            var probeFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = probeJson,
                }),
            };
            var mediaInfo = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath, probeFake, default);
            bool probeSuccess = probeFake.Calls.Count == 1
                && probeFake.Calls[0].Args.Contains("-show_format")
                && probeFake.Calls[0].Args.Contains("-show_streams")
                && probeFake.Calls[0].LastArg == videoPath
                && mediaInfo.Video?.Width == 1920
                && mediaInfo.Video?.Height == 1080
                && mediaInfo.Video?.Codec == "h264"
                && mediaInfo.Audio?.Codec == "aac"
                && Math.Abs(mediaInfo.Duration - 12.5) < 0.001;
            probeFake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 2,
                Stderr = "probe-broken",
            });
            string probeErrorMessage = "";
            try { await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath, probeFake, default); }
            catch (InvalidOperationException ex) { probeErrorMessage = ex.Message; }
            bool probeErrorOk = probeErrorMessage.Contains("ffprobe 失败（退出码 2）", StringComparison.Ordinal)
                && probeErrorMessage.Contains("probe-broken", StringComparison.Ordinal);
            report.Metrics["probe_fake_args"] = string.Join(" ", probeFake.Calls[0].Args);
            report.AddCheck("MediaProbe 经 fake adapter：ffprobe JSON 解析与失败错误", probeSuccess && probeErrorOk,
                $"调用次数={probeFake.Calls.Count}，参数={string.Join(" ", probeFake.Calls[0].Args)}，解析={mediaInfo.Video?.Codec} {mediaInfo.Video?.Width}×{mediaInfo.Video?.Height} {mediaInfo.Audio?.Codec} {mediaInfo.Duration:0.0}s，失败错误=「{probeErrorMessage}」");

            // ---------- 5. ClipProbe 经 fake adapter ----------
            const string clipJson = """
                {"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"4.147"},
                 "streams":[
                   {"codec_type":"video","codec_name":"h264","profile":"High","width":1920,"height":1080,"pix_fmt":"yuv420p","r_frame_rate":"24/1","avg_frame_rate":"24000/1001","time_base":"1/12288","sample_aspect_ratio":"1:1"},
                   {"codec_type":"audio","codec_name":"aac","profile":"LC","sample_rate":"48000","channels":2,"channel_layout":"stereo"}
                 ]}
                """;
            var clipFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = clipJson,
                }),
            };
            var clipInfo = await ClipProbe.ProbeAsync(_tools.FfprobePath, videoPath, clipFake, default);
            bool clipSuccess = clipFake.Calls.Count == 1
                && clipFake.Calls[0].Args.Contains("-show_streams")
                && clipInfo.Signature == "h264|high|1920|1080|yuv420p|24/1|1/12288|1:1|a|aac|lc|48000|2|stereo"
                && Math.Abs(clipInfo.DurationSeconds - 4.147) < 0.001
                && clipInfo.HasAudio && clipInfo.AudioChannels == 2;
            clipFake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 3,
                Stderr = "clip-probe-broken",
            });
            string clipErrorMessage = "";
            try { await ClipProbe.ProbeAsync(_tools.FfprobePath, videoPath, clipFake, default); }
            catch (InvalidOperationException ex) { clipErrorMessage = ex.Message; }
            bool clipErrorOk = clipErrorMessage.Contains("ffprobe 失败（退出码 3）", StringComparison.Ordinal);
            report.Metrics["clip_signature"] = clipInfo.Signature;
            report.AddCheck("ClipProbe 经 fake adapter：剪辑签名解析与失败错误", clipSuccess && clipErrorOk,
                $"调用次数={clipFake.Calls.Count}，签名={clipInfo.Signature}，时长={clipInfo.DurationSeconds:0.000}s，失败错误=「{clipErrorMessage}」");

            // ---------- 5a. 统一探测解析：同一 JSON 投影为 MediaInfo 与 ClipTechInfo（跳过封面流、时长回退） ----------
            const string sharedJson = """
                {"format":{"format_name":"matroska,webm","size":"2048","bit_rate":"1000000"},
                 "streams":[
                   {"codec_type":"video","codec_name":"mjpeg","width":320,"height":240,"disposition":{"attached_pic":1}},
                   {"codec_type":"video","codec_name":"hevc","profile":"Main 10","width":1280,"height":720,"pix_fmt":"yuv420p10le","r_frame_rate":"30/1","avg_frame_rate":"30000/1001","time_base":"1/90000","sample_aspect_ratio":"1:1","duration":"3.5","bit_rate":"800000"},
                   {"codec_type":"audio","codec_name":"aac","profile":"LC","sample_rate":"48000","channels":2,"channel_layout":"stereo"}
                 ]}
                """;
            var sharedMedia = MediaProbe.Parse(videoPath, sharedJson);
            var sharedClip = ClipProbe.Parse(videoPath, sharedJson);
            bool sharedOk = sharedMedia.VideoStreamCount == 1 && sharedMedia.AudioStreamCount == 1
                && sharedMedia.Video is { Codec: "hevc", Width: 1280, Height: 720, PixelFormat: "yuv420p10le" }
                && sharedMedia.Audio is { Codec: "aac", SampleRate: 48000, Channels: 2 }
                && sharedMedia.ContainerText == "MKV"
                && Math.Abs(sharedMedia.Duration - 3.5) < 0.001
                && Math.Abs(sharedMedia.Video!.Fps - 30000.0 / 1001) < 0.001
                && Math.Abs(sharedClip.DurationSeconds - sharedMedia.Duration) < 0.001
                && sharedClip.Signature == "hevc|main 10|1280|720|yuv420p10le|30/1|1/90000|1:1|a|aac|lc|48000|2|stereo"
                && sharedClip.SizeBytes == new FileInfo(videoPath).Length;
            report.AddCheck("统一探测解析：同一 JSON 投影为媒体参数与剪辑签名（跳过封面流、时长回退）", sharedOk,
                $"媒体={sharedMedia.Video?.Codec} {sharedMedia.Video?.Width}×{sharedMedia.Video?.Height}，流数(视频/音频)={sharedMedia.VideoStreamCount}/{sharedMedia.AudioStreamCount}，时长={sharedMedia.Duration:0.000}s，fps={sharedMedia.Video?.Fps:0.000}；剪辑签名={sharedClip.Signature}，时长={sharedClip.DurationSeconds:0.000}s");

            // ---------- 6. KeyframeService 经 fake adapter + 纯解析 ----------
            var keyFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = "0.000000\n\n2.000000,\nN/A\n2.000000\n4.000000\n1.000000\n",
                }),
            };
            var keyframes = await KeyframeService.GetKeyframesAsync(_tools.FfprobePath, videoPath, keyFake, default);
            bool keySuccess = keyFake.Calls.Count == 1
                && keyFake.Calls[0].Args.Contains("-skip_frame")
                && keyFake.Calls[0].Args.Contains("nokey")
                && keyframes.Count == 3
                && Math.Abs(keyframes[0]) < 1e-6 && Math.Abs(keyframes[1] - 2) < 1e-6 && Math.Abs(keyframes[2] - 4) < 1e-6;
            var pureKeys = KeyframeService.Parse("0.5\n1.5\n1.5000001\n");
            keyFake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 1,
                Stderr = "keyframes-failed",
            });
            var failedKeys = await KeyframeService.GetKeyframesAsync(_tools.FfprobePath, videoPath, keyFake, default);
            bool keyFailEmpty = failedKeys.Count == 0;
            bool keyOk = keySuccess && keyFailEmpty && pureKeys.Count == 2;
            report.AddCheck("KeyframeService 经 fake adapter 与纯解析", keyOk,
                $"关键帧=[{string.Join(",", keyframes)}]，纯解析=[{string.Join(",", pureKeys)}]，非零退出返回空={keyFailEmpty}");

            // ---------- 7. ProxyService 经 fake adapter：参数、进度、原子提交、缓存 ----------
            string fpProxy = "stproxy" + Guid.NewGuid().ToString("N");
            var proxyProgress = new List<ProxyProgress>();
            var proxyFake = new FakeMediaProcess
            {
                Handler = (call, onProgress, _) =>
                {
                    foreach (var f in new[] { 0.2, 0.5, 0.9 })
                        onProgress?.Invoke(new MediaProgress { Fraction = f, OutSeconds = 10 * f, Speed = 1.5 });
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
            var proxyService = new ProxyService(_tools.FfmpegPath, proxyFake);
            string proxyOut = await proxyService.EnsureProxyAsync(
                videoPath, fpProxy, 480, 10, new InlineProgress<ProxyProgress>(proxyProgress.Add), CancellationToken.None);
            cleanupProxyPaths.Add(proxyOut);
            var proxyCall = proxyFake.Calls[0];
            bool proxyArgsOk = proxyCall.Args.Contains("-progress") && proxyCall.Args.Contains("pipe:1")
                && proxyCall.Args.Contains("-nostats") && proxyCall.Args.Contains("scale=-2:480")
                && proxyCall.LastArg.Contains(".part-", StringComparison.Ordinal)
                && proxyCall.LastArg != proxyOut
                && Math.Abs(proxyCall.ExpectedDurationSeconds - 10) < 0.001;
            bool proxyProgressOk = proxyProgress.Count == 4
                && Math.Abs(proxyProgress[0].Fraction - 0.2) < 0.001
                && Math.Abs(proxyProgress[1].Fraction - 0.5) < 0.001
                && Math.Abs(proxyProgress[2].Fraction - 0.9) < 0.001
                && Math.Abs(proxyProgress[3].Fraction - 1.0) < 0.001
                && Math.Abs(proxyProgress[3].OutSeconds - 9.8) < 0.001;
            bool proxyCommittedOk = proxyOut == ProxyService.ProxyPath(fpProxy, 480)
                && File.Exists(proxyOut) && new FileInfo(proxyOut).Length == 2048
                && Directory.EnumerateFiles(AppPaths.ProxiesDir, fpProxy + "*").All(p => p == proxyOut);
            int callsBeforeCache = proxyFake.Calls.Count;
            string proxyCached = await proxyService.EnsureProxyAsync(
                videoPath, fpProxy, 480, 10, null, CancellationToken.None);
            bool proxyCacheOk = proxyCached == proxyOut && proxyFake.Calls.Count == callsBeforeCache;
            report.Metrics["proxy_progress_fractions"] = string.Join(",", proxyProgress.Select(p => p.Fraction.ToString("0.00", CultureInfo.InvariantCulture)));
            report.AddCheck("ProxyService 经 fake adapter：命令、进度映射、原子提交与缓存命中", proxyArgsOk && proxyProgressOk && proxyCommittedOk && proxyCacheOk,
                $"参数尾={string.Join(" ", proxyCall.Args.TakeLast(5))}，进度=[{string.Join(",", proxyProgress.Select(p => p.Fraction.ToString("0.00", CultureInfo.InvariantCulture)))}]，提交={proxyCommittedOk}，缓存命中未再调用={proxyCacheOk}");

            // ---------- 8. ProxyService 经 fake adapter：失败与取消清理 ----------
            string fpFail = "stproxyfail" + Guid.NewGuid().ToString("N");
            proxyFake.Calls.Clear();
            proxyFake.Handler = (call, _, _) =>
            {
                File.WriteAllBytes(call.LastArg, new byte[2048]);
                return Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffmpeg",
                    ExitCode = 7,
                    Stderr = "proxy-broken-ERRTAIL",
                });
            };
            string proxyFailError = "";
            try { await proxyService.EnsureProxyAsync(videoPath, fpFail, 720, 10, null, CancellationToken.None); }
            catch (InvalidOperationException ex) { proxyFailError = ex.Message; }
            bool proxyFailOk = proxyFailError.Contains("ffmpeg 失败（退出码 7）", StringComparison.Ordinal)
                && proxyFailError.Contains("proxy-broken-ERRTAIL", StringComparison.Ordinal)
                && !File.Exists(ProxyService.ProxyPath(fpFail, 720))
                && !Directory.EnumerateFiles(AppPaths.ProxiesDir, fpFail + "*").Any();

            string fpCancel = "stproxycancel" + Guid.NewGuid().ToString("N");
            using var cancelCts = new CancellationTokenSource();
            proxyFake.Handler = (call, _, _) =>
            {
                File.WriteAllBytes(call.LastArg, new byte[2048]);
                cancelCts.Cancel();
                cancelCts.Token.ThrowIfCancellationRequested();
                return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
            };
            bool proxyCancelCaught = false;
            try { await proxyService.EnsureProxyAsync(videoPath, fpCancel, 480, 10, null, cancelCts.Token); }
            catch (OperationCanceledException) { proxyCancelCaught = true; }
            bool proxyCancelOk = proxyCancelCaught
                && !File.Exists(ProxyService.ProxyPath(fpCancel, 480))
                && !Directory.EnumerateFiles(AppPaths.ProxiesDir, fpCancel + "*").Any();
            report.AddCheck("ProxyService 经 fake adapter：非零退出与取消均清理临时输出", proxyFailOk && proxyCancelOk,
                $"失败错误=「{proxyFailError}」，失败后无残留={proxyFailOk}，取消捕获={proxyCancelCaught}，取消后无残留={proxyCancelOk}");

            // ---------- 9. ThumbnailService 经 fake adapter ----------
            string fpThumb = "stthumb" + Guid.NewGuid().ToString("N");
            var thumbFake = new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    File.WriteAllBytes(call.LastArg, new byte[800]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            string stripOut = await ThumbnailService.EnsureStripAsync(
                _tools.FfmpegPath, videoPath, fpThumb, 12.0, thumbFake, default);
            cleanupThumbPaths.Add(stripOut);
            var thumbCall = thumbFake.Calls[0];
            bool thumbFilterOk = thumbCall.Args.Any(a => a.Contains("tile=10x1", StringComparison.Ordinal));
            bool thumbArgsOk = thumbFilterOk
                && thumbCall.Args.Contains("-frames:v")
                && thumbCall.LastArg.Contains(".part-", StringComparison.Ordinal)
                && thumbCall.LastArg.EndsWith(".jpg", StringComparison.Ordinal)
                && thumbCall.LastArg != stripOut;
            bool thumbOutOk = stripOut == ThumbnailService.StripPath(fpThumb)
                && File.Exists(stripOut) && new FileInfo(stripOut).Length == 800
                && Directory.EnumerateFiles(AppPaths.ThumbsDir, fpThumb + "*").All(p => p == stripOut);
            int thumbCallsBefore = thumbFake.Calls.Count;
            string stripCached = await ThumbnailService.EnsureStripAsync(
                _tools.FfmpegPath, videoPath, fpThumb, 12.0, thumbFake, default);
            bool thumbCacheOk = stripCached == stripOut && thumbFake.Calls.Count == thumbCallsBefore;
            report.AddCheck("ThumbnailService 经 fake adapter：抽帧参数、原子提交与缓存命中", thumbArgsOk && thumbOutOk && thumbCacheOk,
                $"参数含 tile=10x1={thumbFilterOk}，临时输出名={Path.GetFileName(thumbCall.LastArg)}，原子提交={thumbOutOk}，缓存命中未再调用={thumbCacheOk}");

            // ---------- 10. EditService 经 fake adapter：单段裁剪（ffmpeg + ffprobe 都走 seam） ----------
            string editOut = Path.Combine(tempDir, "edit_single.mp4");
            var editProgress = new List<EditProgress>();
            var editFake = new FakeMediaProcess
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
            var singleSeg = new[]
            {
                new ClipSegment { SourcePath = videoPath, StartSeconds = 2, EndSeconds = 6, Index = 1 },
            };
            var mergeRes = await EditService.ExportSegmentsAsync(
                _tools.FfmpegPath, _tools.FfprobePath, singleSeg, editOut,
                new InlineProgress<EditProgress>(editProgress.Add), editFake, CancellationToken.None);
            bool editCallsOk = editFake.Calls.Count == 2
                && editFake.Calls[0].ExePath == _tools.FfmpegPath
                && editFake.Calls[0].Args.Contains("-ss") && editFake.Calls[0].Args.Contains("2")
                && editFake.Calls[0].Args.Contains("-to") && editFake.Calls[0].Args.Contains("6")
                && editFake.Calls[0].Args.Contains("-c") && editFake.Calls[0].Args.Contains("copy")
                && editFake.Calls[0].LastArg.Contains(".part-", StringComparison.Ordinal)
                && Math.Abs(editFake.Calls[0].ExpectedDurationSeconds - 4) < 0.001
                && editFake.Calls[1].ExePath == _tools.FfprobePath;
            bool editResultOk = mergeRes.Mode == "single-cut" && mergeRes.Lossless
                && mergeRes.OutputPath == editOut
                && File.Exists(editOut) && new FileInfo(editOut).Length == 4096
                && !Directory.EnumerateFiles(tempDir, "edit_single*").Any(p => p != editOut)
                && editProgress.Count >= 2
                && editProgress.Any(p => p.Phase == "裁剪" && p.Fraction > 0.85)
                && Math.Abs(editProgress[^1].Fraction - 1.0) < 0.001;
            report.Metrics["edit_fake_calls"] = editFake.Calls.Count;
            report.Metrics["edit_progress_fractions"] = string.Join(",", editProgress.Select(p => p.Fraction.ToString("0.00", CultureInfo.InvariantCulture)));
            report.AddCheck("EditService 经 fake adapter：单段裁剪同时注入 ffmpeg 与 ffprobe", editCallsOk && editResultOk,
                $"调用次数={editFake.Calls.Count}，裁剪尾参数={string.Join(" ", editFake.Calls[0].Args.TakeLast(6))}，模式={mergeRes.Mode}，无损={mergeRes.Lossless}，进度=[{string.Join(",", editProgress.Select(p => $"{p.Phase}:{p.Fraction:0.00}"))}]，输出={new FileInfo(editOut).Length} B");

            // ---------- 11. 真实 adapter：取消时终止进程并清理临时输出 ----------
            string cancelOut = Path.Combine(tempDir, "real_cancel.mp4");
            using var realCts = new CancellationTokenSource();
            var cancelEvents = new List<MediaProgress>();
            bool realCanceled = false;
            var swCancel = Stopwatch.StartNew();
            using (var tempOut = MediaTempFile.Beside(cancelOut))
            {
                var argsCancel = new[]
                {
                    "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                    "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30",
                    "-t", "60", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-an",
                    "-progress", "pipe:1", "-nostats", tempOut.TempPath,
                };
                try
                {
                    await SystemMediaProcess.Instance.RunAsync(_tools.FfmpegPath, argsCancel, 60, p =>
                    {
                        cancelEvents.Add(p);
                        if (p.Fraction > 0) realCts.Cancel();
                    }, realCts.Token);
                }
                catch (OperationCanceledException)
                {
                    realCanceled = true;
                }
            }
            swCancel.Stop();
            bool realCancelOk = realCanceled && swCancel.ElapsedMilliseconds < 10000
                && cancelEvents.Count > 0
                && !File.Exists(cancelOut)
                && !Directory.EnumerateFiles(tempDir, "real_cancel*").Any();
            report.Metrics["real_cancel_ms"] = swCancel.ElapsedMilliseconds;
            report.Metrics["real_cancel_events"] = cancelEvents.Count;
            report.AddCheck("真实进程 adapter：取消时终止进程树并经 MediaTempFile 清理", realCancelOk,
                $"捕获取消={realCanceled}，耗时={swCancel.ElapsedMilliseconds} ms，进度事件={cancelEvents.Count}，输出目标存在={File.Exists(cancelOut)}，无临时残留={!Directory.EnumerateFiles(tempDir, "real_cancel*").Any()}");
            // ---------- 12. 播放源状态机（假 player / 假 proxy）：按需生成代理并切换，恢复位置/暂停与切回原片 ----------
            string srcFpA = "selftest-source-" + Guid.NewGuid().ToString("N");
            string proxyA = ProxyService.ProxyPath(srcFpA, 480);
            cleanupProxyPaths.Add(proxyA);
            var proxyFakeOk = new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    File.WriteAllBytes(call.LastArg, new byte[4096]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            var proxyOk = new ProxyService(_tools.FfmpegPath, proxyFakeOk);
            var hostA = new FakeSourceHost();
            var playerA = new FakeSourcePlayer();
            var machineA = new PlaybackSourceMachine(hostA, () => proxyOk, _tools.FfmpegPath) { Player = playerA };
            machineA.BeginOpen();
            machineA.SetOpenedMedia(videoPath, srcFpA, 12.0, 1080);
            machineA.LoadOriginal();
            machineA.OnFileLoaded();
            bool initialA = hostA.HasFile && machineA.FileLoadedSeq == 1
                && SelfTestSupport.PathEquals(machineA.LastLoadedPath, Path.GetFullPath(videoPath))
                && machineA.CurrentSourceLabel == "原片" && !machineA.IsCurrentProxy;
            playerA.Position = 3.0;
            playerA.SetPaused(true);
            hostA.SelectedQualityKey = "480p";
            machineA.SelectQuality("480p");
            bool proxyLoadedA = await SelfTestSupport.WaitUntilAsync(() => playerA.Loaded.Count >= 2, 8000, 20);
            if (proxyLoadedA) machineA.OnFileLoaded();
            bool proxySwitchOk = initialA && proxyLoadedA
                && SelfTestSupport.PathEquals(playerA.Loaded[1], proxyA)
                && machineA.CurrentSourceLabel == "480p 代理" && machineA.IsCurrentProxy
                && playerA.Seeks.Count == 1 && Math.Abs(playerA.Seeks[0] - 3.0) < 0.001
                && playerA.IsPaused
                && hostA.UiStates.Count > 0 && hostA.UiStates[^1].Paused && !hostA.UiStates[^1].Ended
                && hostA.UiStates[^1].Position == 3.0
                && hostA.ProxyStatuses.Contains("480p 代理已就绪")
                && machineA.LastProxyGenMs >= 0 && !machineA.HasActiveProxyJob;
            hostA.SelectedQualityKey = "source";
            machineA.SelectQuality("source");
            bool backLoadedA = playerA.Loaded.Count >= 3;
            if (backLoadedA) machineA.OnFileLoaded();
            bool backOk = backLoadedA && SelfTestSupport.PathEquals(playerA.Loaded[2], Path.GetFullPath(videoPath))
                && machineA.CurrentSourceLabel == "原片" && !machineA.IsCurrentProxy
                && playerA.Seeks.Count == 2 && Math.Abs(playerA.Seeks[1] - 3.0) < 0.001 && playerA.IsPaused;
            report.AddCheck("播放源状态机（假 player / 假 proxy）：按需生成切换并恢复位置/暂停，切回原片", proxySwitchOk && backOk,
                $"初始={initialA}，代理加载={proxyLoadedA}（{Path.GetFileName(playerA.Loaded.ElementAtOrDefault(1) ?? "")}），代理就绪={hostA.ProxyStatuses.Contains("480p 代理已就绪")}，生成耗时 {machineA.LastProxyGenMs} ms，切回原片={backOk}，位置={playerA.Seeks.LastOrDefault():0.000}s，暂停={playerA.IsPaused}");

            // ---------- 13. 播放源状态机：代理生成失败自动回退档位到原片 ----------
            string srcFpB = "selftest-source-" + Guid.NewGuid().ToString("N");
            var proxyFailSvc = new ProxyService(_tools.FfmpegPath, new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffmpeg",
                    ExitCode = 1,
                    Stderr = "simulated proxy failure",
                }),
            });
            var hostB = new FakeSourceHost();
            var playerB = new FakeSourcePlayer();
            var machineB = new PlaybackSourceMachine(hostB, () => proxyFailSvc, _tools.FfmpegPath) { Player = playerB };
            machineB.BeginOpen();
            machineB.SetOpenedMedia(videoPath, srcFpB, 12.0, 1080);
            machineB.LoadOriginal();
            machineB.OnFileLoaded();
            hostB.SelectedQualityKey = "720p";
            machineB.SelectQuality("720p");
            bool failedB = await SelfTestSupport.WaitUntilAsync(() => hostB.SilentQualitySelections.Count > 0, 8000, 20);
            bool failBackOk = failedB
                && hostB.SelectedQualityKey == "source"
                && hostB.ProxyStatuses.Contains("代理生成失败，已回退原片")
                && hostB.Statuses.Any(s => s.Contains("代理生成失败：") && s.Contains("simulated proxy failure"))
                && playerB.Loaded.Count == 1
                && machineB.CurrentSourceLabel == "原片" && !machineB.IsCurrentProxy
                && !machineB.HasActiveProxyJob;
            report.AddCheck("播放源状态机：代理生成失败自动回退原片档位", failBackOk,
                $"回退={failedB}，档位={hostB.SelectedQualityKey}，代理状态={string.Join("|", hostB.ProxyStatuses)}，播放源={machineB.CurrentSourceLabel}，加载次数={playerB.Loaded.Count}");

            // ---------- 14. 播放源状态机：代理加载失败自动回退原片并恢复播放源 ----------
            string srcFpC = "selftest-source-" + Guid.NewGuid().ToString("N");
            string proxyC = ProxyService.ProxyPath(srcFpC, 720);
            cleanupProxyPaths.Add(proxyC);
            Directory.CreateDirectory(Path.GetDirectoryName(proxyC)!);
            File.WriteAllBytes(proxyC, new byte[4096]);
            var hostC = new FakeSourceHost();
            var playerC = new FakeSourcePlayer();
            var machineC = new PlaybackSourceMachine(hostC, () => proxyFailSvc, _tools.FfmpegPath) { Player = playerC };
            machineC.BeginOpen();
            machineC.SetOpenedMedia(videoPath, srcFpC, 12.0, 1080);
            machineC.LoadOriginal();
            machineC.OnFileLoaded();
            playerC.Position = 5.0;
            hostC.SelectedQualityKey = "720p";
            machineC.SelectQuality("720p");
            bool proxyLoadRequested = playerC.Loaded.Count == 2 && SelfTestSupport.PathEquals(playerC.Loaded[1], proxyC);
            bool handled = machineC.OnFileLoadFailed("simulated proxy load failure");
            bool fallbackRequested = playerC.Loaded.Count == 3 && SelfTestSupport.PathEquals(playerC.Loaded[2], Path.GetFullPath(videoPath));
            if (fallbackRequested) machineC.OnFileLoaded();
            bool loadFailOk = proxyLoadRequested && handled && fallbackRequested
                && hostC.SelectedQualityKey == "source"
                && hostC.ProxyStatuses.Contains("代理加载失败，已回退原片")
                && hostC.Statuses.Any(s => s.Contains("代理加载失败，已回退原片：simulated proxy load failure"))
                && machineC.CurrentSourceLabel == "原片" && !machineC.IsCurrentProxy
                && hostC.UiStates.Count > 0 && !hostC.UiStates[^1].Paused && !hostC.UiStates[^1].Ended
                && hostC.UiStates[^1].Position == 0;
            report.AddCheck("播放源状态机：代理加载失败自动回退原片", loadFailOk,
                $"请求加载代理={proxyLoadRequested}，失败被处理={handled}，回退加载原片={fallbackRequested}，档位={hostC.SelectedQualityKey}，播放源={machineC.CurrentSourceLabel}，状态={hostC.Statuses.LastOrDefault()}");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("媒体进程自测流程未中断", false, ex.Message);
            DiagLog.Write("media selftest exception: " + ex);
        }
        finally
        {
            foreach (var p in cleanupProxyPaths) MediaFiles.TryDelete(p);
            foreach (var p in cleanupThumbPaths) MediaFiles.TryDelete(p);
            try
            {
                MediaFiles.TryDeleteDirectory(tempDir);
            }
            catch (Exception ex)
            {
                DiagLog.Write("media selftest cleanup failed: " + ex.Message);
            }

            total.Stop();
            report.TotalMs = total.ElapsedMilliseconds;
            SelfTestSupport.FinalizeAndWrite(report, reportPath);
        }

        return report;
    }
}
