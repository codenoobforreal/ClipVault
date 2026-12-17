using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Views;

/// <summary>
/// 片尾状态与重播自测：验证播放到片尾时界面进入明确的「重播 / 已播放完毕」状态，
/// 并通过真实窗口空格快捷键与播放按钮处理器从头恢复播放。
/// </summary>
public partial class MainWindow
{
    private async Task RunEofSelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "eof";
        var total = Stopwatch.StartNew();
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        int exitCode = 1;

        try
        {
            bool ready = await WaitUntilAsync(() => _player is { IsInitialized: true }, 8000);
            if (_player != null) report.MpvApiVersion = _player.ApiVersionText;
            report.AddCheck("libmpv 初始化", ready,
                ready ? $"client API {report.MpvApiVersion}；{_tools.LibmpvPath}" : "初始化失败");
            if (!ready) throw new InvalidOperationException("libmpv 初始化失败");
            var player = _player!;
            ShowPlayerView();

            long seqBeforeOpen = _source.FileLoadedSeq;
            var swOpen = Stopwatch.StartNew();
            await OpenFileAsync(videoPath);
            bool loaded = await WaitForFileLoadedAsync(seqBeforeOpen, 15000, videoPath);
            if (loaded)
                await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 4000);
            report.AddCheck("原片加载", loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {_source.Duration:0.000}s；{MediaProbe.BuildSummary(_mediaInfo)}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");
            double dur = _source.Duration;
            if (dur <= 1.0) throw new InvalidOperationException($"视频过短（{dur:0.000}s），无法测试片尾重播");

            // ---------- 1. 播放到自然片尾：明确结束态（重播按钮 + 已播放完毕徽标 + 进度停在总时长） ----------
            player.SetPaused(false);
            ApplyPlaybackUi(false, false);
            double seekAt = Math.Max(0, dur - 0.65);
            var swEof = Stopwatch.StartNew();
            player.SeekExact(seekAt);
            bool endedUiOk = await WaitUntilAsync(
                () => player.EofReached && player.IsPaused && _vm.IsEnded
                      && _vm.PlayPauseLabel == "重播"
                      && Math.Abs(_vm.PositionSeconds - dur) <= 0.03
                      && _vm.PlaybackBadge.Contains("已播放完毕"),
                6000, 25);
            long eofMs = swEof.ElapsedMilliseconds;
            string labelAtEof = _vm.PlayPauseLabel;
            string badgeAtEof = _vm.PlaybackBadge;
            double posAtEof = _vm.PositionSeconds;
            report.Metrics["eof_reached_ms"] = eofMs;
            report.Metrics["eof_label"] = labelAtEof;
            report.Metrics["eof_badge"] = badgeAtEof;
            report.Metrics["eof_display_position_s"] = Math.Round(posAtEof, 3);
            report.AddCheck("播放到片尾：停在末帧并显示「重播 / 已播放完毕」", endedUiOk,
                $"seek {seekAt:0.000}s 后 {eofMs} ms 到片尾；eof={player.EofReached}，mpv pause={player.IsPaused}，vm.IsEnded={_vm.IsEnded}，按钮={labelAtEof}，进度={posAtEof:0.000}/{dur:0.000}s，徽标=「{badgeAtEof}」");

            // ---------- 2. 片尾按空格：从头重播并推进 ----------
            RaiseWindowKey(Key.Space);
            bool replaySpaceOk = await WaitUntilAsync(
                () => !player.IsPaused && !player.EofReached && !_vm.IsEnded
                      && _vm.PlayPauseLabel == "暂停"
                      && player.Position > 0.02 && player.Position < Math.Max(1.5, dur * 0.35),
                5000, 25);
            double p1 = player.Position;
            await Task.Delay(450);
            double p2 = player.Position;
            bool advancing = p2 > p1 + 0.12;
            report.Metrics["eof_replay_space_position_s"] = Math.Round(p2, 3);
            report.AddCheck("片尾按空格重播：回到开头并恢复播放", replaySpaceOk && advancing,
                $"按空格后 pause={player.IsPaused}，eof={player.EofReached}，IsEnded={_vm.IsEnded}，按钮={_vm.PlayPauseLabel}，位置 {p1:0.000}s → {p2:0.000}s（推进={advancing}）");

            // ---------- 3. 再由自然片尾点击播放按钮（TogglePlayPause）：从头重播 ----------
            player.SetPaused(false);
            ApplyPlaybackUi(false, false);
            player.SeekExact(Math.Max(0, dur - 0.45));
            bool endedAgain = await WaitUntilAsync(
                () => player.EofReached && player.IsPaused && _vm.IsEnded && _vm.PlayPauseLabel == "重播",
                6000, 25);
            string labelAgain = _vm.PlayPauseLabel;
            TogglePlayPause();
            bool replayClickOk = await WaitUntilAsync(
                () => !player.IsPaused && !player.EofReached && !_vm.IsEnded
                      && _vm.PlayPauseLabel == "暂停"
                      && player.Position >= 0 && player.Position < Math.Max(1.5, dur * 0.35),
                5000, 25);
            double c1 = player.Position;
            await Task.Delay(350);
            double c2 = player.Position;
            report.Metrics["eof_replay_click_position_s"] = Math.Round(c2, 3);
            report.AddCheck("片尾点击播放按钮重播：回到开头并恢复播放", endedAgain && replayClickOk && c2 > c1 + 0.08,
                $"二次到片尾={endedAgain}（按钮={labelAgain}），点击后 pause={player.IsPaused}，eof={player.EofReached}，IsEnded={_vm.IsEnded}，按钮={_vm.PlayPauseLabel}，位置 {c1:0.000}s → {c2:0.000}s，耗时 {swEof.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("selftest(eof) exception: " + ex);
        }
        finally
        {
            total.Stop();
            report.TotalMs = total.ElapsedMilliseconds;
            if (_player != null)
            {
                try
                {
                    var allLogs = _player.GetRecentLogs(500);
                    var errors = allLogs
                        .Where(l => l.StartsWith("[fatal]", StringComparison.Ordinal) || l.StartsWith("[error]", StringComparison.Ordinal))
                        .ToList();
                    report.Metrics["mpv_error_log_count"] = errors.Count;
                    report.AddCheck("mpv 运行日志无 error/fatal", errors.Count == 0,
                        errors.Count == 0 ? "0 条错误日志" : string.Join(" | ", errors.Take(5)));
                }
                catch
                {
                    // 忽略
                }
            }
            report.Passed = report.Errors.Count == 0 && report.Checks.Count > 0 && report.Checks.All(c => c.Passed);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
                var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                });
                File.WriteAllText(reportPath, json, new UTF8Encoding(false));
                Console.WriteLine($"[SELFTEST] report -> {reportPath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[SELFTEST] failed to write report: " + ex.Message);
            }
            int passed = report.Checks.Count(c => c.Passed);
            Console.WriteLine($"[SELFTEST] RESULT {(report.Passed ? "PASS" : "FAIL")} checks={passed}/{report.Checks.Count} total={report.TotalMs} ms");
            Console.Out.Flush();
            exitCode = report.Passed ? 0 : 1;
        }

        Dispatcher.UIThread.Post(() => desktop?.Shutdown(exitCode));
    }
}
