using System.Diagnostics;
using ClipVault.Media;

namespace ClipVault.Verification;

/// <summary>
/// 媒体进程 module 真实 adapter 集成冒烟（无窗口）：ffmpeg -progress 解析、非零退出统一错误、
/// 取消杀进程树与临时输出清理。假 adapter、探测/关键帧/代理/缩略图/剪辑命令与播放源状态机
/// 已下沉到常跑单测 MediaModuleTests，不在这里重复。
/// </summary>
internal sealed class MediaVerification
{
    private readonly MediaTools _tools;
    public MediaVerification(MediaTools tools) => _tools = tools;

    public async Task<SelfTestReport> RunAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "media-process";
        var total = Stopwatch.StartNew();
        string tempDir = Path.Combine(AppServices.Layout.DataDir, $"selftest-media-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(tempDir);
            if (_tools.FfmpegPath.Length == 0)
                throw new InvalidOperationException("未找到 ffmpeg.exe，无法运行媒体进程自测");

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

            // ---------- 3. 真实 adapter：取消时终止进程并清理临时输出 ----------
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
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("媒体进程自测流程未中断", false, ex.Message);
            DiagLog.Write("media selftest exception: " + ex);
        }
        finally
        {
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
