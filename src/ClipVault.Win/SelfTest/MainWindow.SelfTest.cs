using System.Diagnostics;
using System.Text;
using ClipVault.Playback;
using ClipVault.Verification;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace ClipVault.Win;

/// <summary>窗口壳自测公共部分：命令行参数、场景分派、报告写出与辅助等待（与 Avalonia 版同参数、同报告格式）。</summary>
public sealed partial class MainWindow
{
    private string? _selfTestVideo, _selfTestEofVideo, _selfTestMediaVideo, _selfTestLibraryVideo,
        _selfTestSearchRelocateVideo, _selfTestBackupRestoreVideo, _selfTestEditDeskVideo, _selfTestImportBenchmarkVideo;
    private string? _selfTestReportPath;
    private int _selfTestImportBenchmarkCount = 1000;
    private bool _selfTestProxyFailure;
    private int _selfTestProxyHeight = 720;

    private Func<Task<string?>>? PlayerFilePickerOverride { get; set; }
    private Func<Task<string?>>? EditExportPathOverride { get; set; }
    private Action<string>? SystemOpenLauncherOverride { get; set; }
    /// <summary>系统播放器进程观察点：归属打开链路模块，窗口与自测经此读写。</summary>
    private Process? LastSystemPlayerProcess
    {
        get => _videoOpener.LastSystemPlayerProcess;
        set => _videoOpener.LastSystemPlayerProcess = value;
    }

    private bool TryDispatchSelfTest()
    {
        string? video;
        string mode, defaultReport;
        Func<string, string, Task> runner;
        if (_selfTestEofVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestEofVideo, "eof-replay", "selftest-eof-replay-report.json", RunEofSelfTestAsync);
        }
        else if (_selfTestMediaVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestMediaVideo, "media-process", "selftest-media-process-report.json", RunMediaSelfTestAsync);
        }
        else if (_selfTestImportBenchmarkVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestImportBenchmarkVideo, "import-benchmark", "selftest-import-benchmark-report.json", RunImportBenchmarkSelfTestAsync);
        }
        else if (_selfTestEditDeskVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestEditDeskVideo, "edit-desk", "selftest-edit-desk-report.json", RunEditDeskSelfTestAsync);
        }
        else if (_selfTestBackupRestoreVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestBackupRestoreVideo, "backup-restore", "selftest-backup-restore-report.json", RunBackupRestoreSelfTestAsync);
        }
        else if (_selfTestSearchRelocateVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestSearchRelocateVideo, "search-relocate", "selftest-search-relocate-report.json", RunSearchRelocateSelfTestAsync);
        }
        else if (_selfTestLibraryVideo != null)
        {
            (video, mode, defaultReport, runner) = (_selfTestLibraryVideo, "library", "selftest-library-report.json", RunLibrarySelfTestAsync);
        }
        else if (_selfTestVideo != null)
        {
            (video, mode, defaultReport, runner) = (
                _selfTestVideo,
                _selfTestProxyFailure ? "proxy-failure" : "playback",
                "selftest-report.json",
                _selfTestProxyFailure ? RunProxyFailureSelfTestAsync : RunSelfTestAsync);
        }
        else
        {
            return false;
        }
        string reportPath = _selfTestReportPath ?? Path.Combine(AppServices.Layout.Root, defaultReport);
        DiagLog.Write($"selftest dispatch: mode={mode} video={video} report={reportPath}");
        _ = runner(video, reportPath);
        return true;
    }

    // ---------------------------------------------------------------- 无窗口验证模块分派（与 Avalonia 版一致）

    private async Task RunMediaSelfTestAsync(string videoPath, string reportPath)
        => ShutdownSelfTest((await new MediaVerification(_tools).RunAsync(videoPath, reportPath)).Passed);

    private async Task RunImportBenchmarkSelfTestAsync(string videoPath, string reportPath)
        => ShutdownSelfTest((await new ImportBenchmarkVerification(_tools, _selfTestImportBenchmarkCount).RunAsync(videoPath, reportPath)).Passed);

    private async Task RunBackupRestoreSelfTestAsync(string videoPath, string reportPath)
        => ShutdownSelfTest((await new BackupVerification(_tools).RunAsync(videoPath, reportPath)).Passed);

    private async Task RunSearchRelocateSelfTestAsync(string videoPath, string reportPath)
        => ShutdownSelfTest((await new SearchVerification(_tools).RunAsync(videoPath, reportPath)).Passed);

    private void ShutdownSelfTest(bool passed)
    {
        App.ExitCode = passed ? 0 : 1;
        DiagLog.Write($"selftest shutdown: close window code={App.ExitCode}");
        _dispatcher.TryEnqueue(() =>
        {
            // 走正常窗口关闭路径：Application.Exit() 触发的关闭会让 mpv_terminate_destroy 与子 HWND 消息互相等待而卡死
            try
            {
                Close();
            }
            catch (Exception ex)
            {
                DiagLog.Write("selftest shutdown: Close failed " + ex);
            }
        });
    }

    private async Task<IPlaybackSourcePlayer> InitSelfTestPlayerAsync(SelfTestReport report, string failureDetail)
    {
        ShowPlayerView();
        bool ready = await _playerController.EnsureReadyAsync() && _player is { IsInitialized: true };
        if (_player != null) report.MpvApiVersion = _player.ApiVersionText;
        report.AddCheck("libmpv 初始化", ready, ready ? $"client API {report.MpvApiVersion}；{_tools.LibmpvPath}" : failureDetail);
        if (!ready) throw new InvalidOperationException("libmpv 初始化失败");
        return _player!;
    }

    private void FinishSelfTestReport(SelfTestReport report, string reportPath, Stopwatch total, string suffix = "", bool includeMpvErrors = true)
    {
        total.Stop();
        report.TotalMs = total.ElapsedMilliseconds;
        if (includeMpvErrors) AddMpvErrorCheck(report);
        report.Passed = report.Errors.Count == 0 && report.Checks.Count > 0 && report.Checks.All(c => c.Passed);
        WriteSelfTestReport(report, reportPath, suffix);
    }

    private static bool IsHardwareHwdec(string hw) => hw.Length > 0 && hw != "no" && !hw.StartsWith("sw", StringComparison.OrdinalIgnoreCase);

    private static void SetMetrics(SelfTestReport report, params (string Key, object? Value)[] items)
    {
        foreach (var (key, value) in items)
            report.Metrics[key] = value;
    }

    private Task<bool> WaitForFileLoadedAsync(long seqBefore, int timeoutMs, string? requirePath = null)
        => WaitUntilAsync(
            () => _source.FileLoadedSeq > seqBefore && (requirePath == null || PathEquals(_source.LastLoadedPath, requirePath)),
            timeoutMs,
            30);

    private async Task<bool> WaitSeekSettledAsync(double target, double tolerance, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        int stable = 0;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            stable = _player != null && Math.Abs(_player.Position - target) <= tolerance ? stable + 1 : 0;
            if (stable >= 3) return true;
            await Task.Delay(40); // 固定等待：状态轮询间隔
        }
        return false;
    }

    /// <summary>触发与 KeyboardAccelerator 回调相同的处理函数（WinUI 无法进程内构造按键路由事件；快捷键绑定由 Phase 1 v2 SendInput 覆盖）。</summary>
    private void RaiseWindowKey(VirtualKey key)
    {
        bool editing = _edit.IsEditing && !_vm.IsExporting;
        switch (key)
        {
            case VirtualKey.Space:
                _playerController.TogglePlayPause();
                break;
            case VirtualKey.Left:
                _playerController.HandleRelativeSeek(-5);
                break;
            case VirtualKey.Right:
                _playerController.HandleRelativeSeek(5);
                break;
            case VirtualKey.M:
                _playerController.ToggleMute();
                break;
            case VirtualKey.Up:
                _playerController.StepVolume(5);
                break;
            case VirtualKey.Down:
                _playerController.StepVolume(-5);
                break;
            case VirtualKey.I when editing:
                _edit.SetStartFromPlayhead();
                break;
            case VirtualKey.O when editing:
                _edit.SetEndFromPlayhead();
                break;
            case VirtualKey.S when editing:
                _edit.SplitAtPlayhead();
                break;
            case VirtualKey.Escape when _edit.IsEditing:
                _edit.ClearSelection();
                break;
            case VirtualKey.Delete when editing:
                _edit.RemoveSelectedSegment();
                break;
            case VirtualKey.Z:
                OnCtrlZ();
                break;
            case VirtualKey.Y:
                OnCtrlY();
                break;
        }
    }

    private void SimulateTimelineClick(double seconds)
    {
        _playerController.HandleScrubStarted(seconds);
        _playerController.HandleScrubCompleted(seconds);
    }

    /// <summary>经真实的画质下拉控件选择档位（触发 SelectionChanged → OnQualitySelectionChanged）。</summary>
    private bool SelectQualityInCombo(string key)
    {
        for (int i = 0; i < QualityBox.Items.Count; i++)
        {
            if (QualityBox.Items[i] is ComboBoxItem { Tag: QualityOption opt } && opt.Key == key)
            {
                QualityBox.SelectedIndex = i;
                return true;
            }
        }
        return false;
    }

    private string SelectedQualityComboKey() => QualityBox.SelectedItem is ComboBoxItem { Tag: QualityOption opt } ? opt.Key : "";

    private SelfTestReport NewSelfTestReport(string videoPath, string mode)
    {
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = mode;
        return report;
    }

    private void AddMpvErrorCheck(SelfTestReport report)
    {
        if (_player == null) return;
        try
        {
            var allLogs = _player.GetRecentLogs(500);
            var errors = allLogs
                .Where(l => l.StartsWith("[fatal]", StringComparison.Ordinal) || l.StartsWith("[error]", StringComparison.Ordinal))
                .ToList();
            SetMetrics(report, ("mpv_error_log_count", errors.Count));
            report.AddCheck("mpv 运行日志无 error/fatal", errors.Count == 0, errors.Count == 0 ? "0 条错误日志" : string.Join(" | ", errors.Take(5)));
            report.RelevantMpvLogs = allLogs
                .Where(l => l.Contains("hardware", StringComparison.OrdinalIgnoreCase) || l.Contains("hwdec", StringComparison.OrdinalIgnoreCase)
                    || l.StartsWith("[error]", StringComparison.Ordinal) || l.StartsWith("[fatal]", StringComparison.Ordinal))
                .TakeLast(30)
                .ToList();
        }
        catch
        {
            /* 忽略 */
        }
    }

    private static void WriteSelfTestReport(SelfTestReport report, string reportPath, string suffix = "")
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            File.WriteAllText(reportPath, report.ToJson(), new UTF8Encoding(false));
            Console.WriteLine($"[SELFTEST] report -> {reportPath}");
        }
        catch (Exception ex)
        {
            Console.WriteLine("[SELFTEST] failed to write report: " + ex.Message);
        }
        int passed = report.Checks.Count(c => c.Passed);
        Console.WriteLine($"[SELFTEST] RESULT {(report.Passed ? "PASS" : "FAIL")} checks={passed}/{report.Checks.Count} total={report.TotalMs} ms{suffix}");
        Console.Out.Flush();
    }
}
