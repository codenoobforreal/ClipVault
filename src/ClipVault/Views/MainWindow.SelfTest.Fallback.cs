using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ClipVault.Media;
using ClipVault.Verification;
using ClipVault.ViewModels;

namespace ClipVault.Views;

/// <summary>
/// 代理失败回退自测：走真实 ComboBox 选择路径，把 ffmpeg 指向不存在的路径触发代理任务失败，
/// 验证 OnProxyJobCompleted 自动回退原片、状态提示、不切换播放源、原片继续播放并保持硬解。
/// </summary>
public partial class MainWindow
{
    private async Task RunProxyFailureSelfTestAsync(string videoPath, string reportPath)
    {
        var report = new SelfTestReport
        {
            VideoPath = videoPath,
            LibmpvPath = _tools.LibmpvPath,
        };
        int proxyHeight = _selfTestProxyHeight is 480 or 720 or 1080 ? _selfTestProxyHeight : 720;
        report.Metrics["selftest_mode"] = "proxy-failure";
        report.Metrics["requested_proxy_height"] = proxyHeight;
        var total = Stopwatch.StartNew();
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        int exitCode = 1;

        try
        {
            bool ready = await WaitUntilAsync(() => _player is { IsInitialized: true }, 8000);
            if (_player != null) report.MpvApiVersion = _player.ApiVersionText;
            report.AddCheck("libmpv 初始化", ready, ready
                ? $"client API {report.MpvApiVersion}；{_tools.LibmpvPath}"
                : "初始化失败，详见 data/clipvault.log 与状态栏");
            if (!ready) throw new InvalidOperationException("libmpv 初始化失败");

            var player = _player!;

            // 删除目标档位缓存，保证代理任务真实尝试生成（而非命中缓存直接切换）
            MediaInfo? preInfo = null;
            if (_tools.FfprobePath.Length > 0)
            {
                try { preInfo = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath); }
                catch { /* 探测失败留给后续步骤报告 */ }
            }
            string fp = Fingerprint.ComputeQuick(videoPath);
            int eh = Math.Min(proxyHeight, preInfo?.Video?.Height ?? proxyHeight);
            if ((eh & 1) != 0) eh -= 1;
            string expectedProxy = ProxyService.ProxyPath(fp, eh);
            try
            {
                if (File.Exists(expectedProxy)) File.Delete(expectedProxy);
            }
            catch (Exception ex)
            {
                DiagLog.Write("selftest(proxy-failure): failed to delete stale proxy: " + ex.Message);
            }
            report.Metrics["effective_proxy_height"] = eh;
            report.Metrics["expected_proxy_path"] = expectedProxy;

            long seqBeforeOpen = _source.FileLoadedSeq;
            var swOpen = Stopwatch.StartNew();
            await OpenFileAsync(videoPath);
            bool loaded = await WaitForFileLoadedAsync(seqBeforeOpen, 15000);
            report.AddCheck("原片加载", loaded,
                $"加载耗时 {swOpen.ElapsedMilliseconds} ms；时长 {_source.Duration:0.000}s；{MediaProbe.BuildSummary(_mediaInfo)}");
            if (!loaded) throw new InvalidOperationException("原片加载超时");

            await WaitUntilAsync(() => player.HwdecCurrent.Length > 0 && player.VideoWidth > 0, 3000);
            await Task.Delay(600);

            double p1 = player.Position;
            await Task.Delay(600);
            double p2 = player.Position;
            bool playingBefore = !player.IsPaused && p2 > p1 + 0.2;
            report.AddCheck("切换前原片正常播放", playingBefore,
                $"{p1:0.00}s → {p2:0.00}s，pause={player.IsPaused}，label={_vm.PlayPauseLabel}");

            // 注入必定失败的 ffmpeg（不存在的路径），经 ComboBox SelectionChanged 触发真实 OnQualitySelected
            _proxyService = new ProxyService(Path.Combine(Path.GetTempPath(), $"clipvault-missing-ffmpeg-{Guid.NewGuid():N}.exe"));
            long seqBeforeSelect = _source.FileLoadedSeq;
            double posBeforeSelect = player.Position;
            var opt = _vm.QualityOptions.First(o => o.Key == $"{proxyHeight}p");
            var swFallback = Stopwatch.StartNew();
            QualityBox.SelectedItem = opt;

            bool fellBack = await WaitUntilAsync(
                () => _vm.SelectedQuality?.Key == "source"
                      && _vm.ProxyStatusText.Contains("回退原片", StringComparison.Ordinal)
                      && QualityBox.SelectedItem is QualityOption q && q.Key == "source",
                20000, 30);
            long fallbackMs = swFallback.ElapsedMilliseconds;
            await Task.Delay(150);

            bool statusProxyOk = _vm.ProxyStatusText == "代理生成失败，已回退原片";
            bool statusTextOk = _vm.StatusText.StartsWith("代理生成失败：", StringComparison.Ordinal);
            bool stillOriginal = !_source.IsCurrentProxy && _source.CurrentSourceLabel == "原片"
                                 && _source.FileLoadedSeq == seqBeforeSelect
                                 && PathEquals(_source.LastLoadedPath, Path.GetFullPath(videoPath));
            bool proxyAbsent = !ProxyService.IsUsableFile(expectedProxy) && !File.Exists(expectedProxy);
            report.Metrics["fallback_ms"] = fallbackMs;
            report.Metrics["fallback_proxy_status"] = _vm.ProxyStatusText;
            report.Metrics["fallback_status_text"] = _vm.StatusText;
            report.Metrics["fallback_proxy_exists"] = File.Exists(expectedProxy);
            report.AddCheck("代理生成失败自动回退原片", fellBack && statusProxyOk && statusTextOk && stillOriginal && proxyAbsent,
                $"选择 {proxyHeight}p（经 ComboBox，ffmpeg 指向不存在的路径）→ {fallbackMs} ms 后回退；档位={_vm.SelectedQuality?.Label}，下拉选中={(QualityBox.SelectedItem as QualityOption)?.Key}，代理状态=\"{_vm.ProxyStatusText}\"，状态栏=\"{_vm.StatusText}\"，播放源={_source.CurrentSourceLabel}，播放源文件未变={_source.FileLoadedSeq == seqBeforeSelect}，代理文件={(File.Exists(expectedProxy) ? "存在" : "未生成")}");

            double r1 = player.Position;
            await Task.Delay(800);
            double r2 = player.Position;
            bool stillPlaying = !player.IsPaused && r2 > r1 + 0.2;
            string hw = player.HwdecCurrent;
            bool hwOk = hw.Length > 0 && hw != "no" && !hw.StartsWith("sw", StringComparison.OrdinalIgnoreCase);
            report.Metrics["fallback_pos_before_s"] = Math.Round(posBeforeSelect, 3);
            report.Metrics["fallback_pos_after_s"] = Math.Round(player.Position, 3);
            report.Metrics["fallback_hwdec_current"] = hw;
            report.AddCheck("回退后原片继续播放且保持硬解", stillPlaying && hwOk && player.VideoWidth >= 3840 && player.VideoHeight >= 2160,
                $"位置 {r1:0.00}s → {r2:0.00}s，pause={player.IsPaused}，渲染 {player.VideoWidth}×{player.VideoHeight}，hwdec-current={hw}，label={_vm.PlayPauseLabel}");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("回退自测流程未中断", false, ex.Message);
            DiagLog.Write("selftest(proxy-failure) exception: " + ex);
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
                    report.RelevantMpvLogs = allLogs
                        .Where(l => l.Contains("hardware", StringComparison.OrdinalIgnoreCase)
                                    || l.Contains("hwdec", StringComparison.OrdinalIgnoreCase)
                                    || l.StartsWith("[error]", StringComparison.Ordinal)
                                    || l.StartsWith("[fatal]", StringComparison.Ordinal))
                        .TakeLast(30)
                        .ToList();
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
