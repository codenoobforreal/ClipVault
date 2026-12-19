using System.Diagnostics;
using System.Text;
using ClipVault.Verification;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace ClipVault.Win;

/// <summary>
/// 窗口壳自测公共部分：命令行参数、场景分派、报告写出与辅助等待。
/// 与 Avalonia 版 selftest 同参数、同报告格式，便于 control_clipvault 校验。
/// </summary>
public sealed partial class MainWindow
{
    private string? _selfTestVideo;
    private string? _selfTestEofVideo;
    private string? _selfTestMediaVideo;
    private string? _selfTestLibraryVideo;
    private string? _selfTestM2Video;
    private string? _selfTestM3Video;
    private string? _selfTestM4Video;
    private string? _selfTestM5Video;
    private int _selfTestM5Count = 1000;
    private string? _selfTestReportPath;
    private bool _selfTestProxyFailure;
    private int _selfTestProxyHeight = 720;

    /// <summary>同程序集自测可替换播放器文件选择器来源；生产为 null 时使用 WinUI 原生文件选择器。</summary>
    private Func<Task<string?>>? PlayerFilePickerOverride { get; set; }

    /// <summary>自测可替换剪辑导出路径选择器来源；生产为 null 时使用 WinUI 原生保存文件选择器。</summary>
    private Func<Task<string?>>? EditExportPathOverride { get; set; }

    /// <summary>自测可替换系统播放器启动器，仅用于观察自动兜底是否触发。</summary>
    private Action<string>? SystemOpenLauncherOverride { get; set; }

    /// <summary>最近一次通过「系统播放器打开」启动的进程（自测观察与清理用）。</summary>
    private Process? LastSystemPlayerProcess { get; set; }

    private bool TryDispatchSelfTest()
    {
        string? video = null;
        Func<string, string, Task>? runner = null;
        string mode = "default";
        string defaultReport = "selftest-report.json";
        if (_selfTestEofVideo != null)
        {
            video = _selfTestEofVideo;
            mode = "eof";
            defaultReport = "selftest-eof-report.json";
            runner = RunEofSelfTestAsync;
        }
        else if (_selfTestMediaVideo != null)
        {
            video = _selfTestMediaVideo;
            mode = "media";
            defaultReport = "selftest-media-report.json";
            runner = RunMediaSelfTestAsync;
        }
        else if (_selfTestM5Video != null)
        {
            video = _selfTestM5Video;
            mode = "m5";
            defaultReport = "selftest-m5-report.json";
            runner = RunM5SelfTestAsync;
        }
        else if (_selfTestM4Video != null)
        {
            video = _selfTestM4Video;
            mode = "m4";
            defaultReport = "selftest-m4-report.json";
            runner = RunM4SelfTestAsync;
        }
        else if (_selfTestM3Video != null)
        {
            video = _selfTestM3Video;
            mode = "m3";
            defaultReport = "selftest-m3-report.json";
            runner = RunM3SelfTestAsync;
        }
        else if (_selfTestM2Video != null)
        {
            video = _selfTestM2Video;
            mode = "m2";
            defaultReport = "selftest-m2-report.json";
            runner = RunM2SelfTestAsync;
        }
        else if (_selfTestLibraryVideo != null)
        {
            video = _selfTestLibraryVideo;
            mode = "library";
            defaultReport = "selftest-library-report.json";
            runner = RunLibrarySelfTestAsync;
        }
        else if (_selfTestVideo != null)
        {
            video = _selfTestVideo;
            mode = _selfTestProxyFailure ? "proxy-failure" : "default";
            defaultReport = "selftest-report.json";
            runner = _selfTestProxyFailure ? RunProxyFailureSelfTestAsync : RunSelfTestAsync;
        }
        if (video == null || runner == null)
        {
            return false;
        }
        string reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, defaultReport);
        DiagLog.Write($"selftest dispatch: mode={mode} video={video} report={reportPath}");
        _ = runner(video, reportPath);
        return true;
    }

    // ---------------------------------------------------------------- 无窗口验证模块分派（与 Avalonia 版一致）

    private async Task RunMediaSelfTestAsync(string videoPath, string reportPath)
    {
        var report = await new MediaVerification(_tools).RunAsync(videoPath, reportPath);
        ShutdownSelfTest(report.Passed);
    }

    private async Task RunM5SelfTestAsync(string videoPath, string reportPath)
    {
        var report = await new ImportBenchmarkVerification(_tools, _selfTestM5Count).RunAsync(videoPath, reportPath);
        ShutdownSelfTest(report.Passed);
    }

    private async Task RunM3SelfTestAsync(string videoPath, string reportPath)
    {
        var report = await new BackupVerification(_tools).RunAsync(videoPath, reportPath);
        ShutdownSelfTest(report.Passed);
    }

    private async Task RunM2SelfTestAsync(string videoPath, string reportPath)
    {
        var report = await new SearchVerification(_tools).RunAsync(videoPath, reportPath);
        ShutdownSelfTest(report.Passed);
    }

    // ---------------------------------------------------------------- 公共辅助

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

    private async Task<bool> WaitForFileLoadedAsync(long seqBefore, int timeoutMs, string? requirePath = null)
    {
        return await WaitUntilAsync(
            () => _source.FileLoadedSeq > seqBefore && (requirePath == null || PathEquals(_source.LastLoadedPath, requirePath)),
            timeoutMs,
            30);
    }

    private async Task<bool> WaitSeekSettledAsync(double target, double tolerance, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        int stable = 0;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (_player != null && Math.Abs(_player.Position - target) <= tolerance)
            {
                if (++stable >= 3)
                {
                    return true;
                }
            }
            else
            {
                stable = 0;
            }
            await Task.Delay(40); // 固定等待：状态轮询间隔
        }
        return false;
    }

    /// <summary>
    /// 触发与 KeyboardAccelerator 回调相同的处理函数（WinUI 无法在进程内构造按键路由事件；
    /// 快捷键绑定本身由 Phase 1 小验证 v2 的真实 SendInput 注入覆盖）。
    /// </summary>
    private void RaiseWindowKey(VirtualKey key)
    {
        switch (key)
        {
            case VirtualKey.Space:
                TogglePlayPause();
                break;
            case VirtualKey.Left:
                HandleRelativeSeek(-5);
                break;
            case VirtualKey.Right:
                HandleRelativeSeek(5);
                break;
            case VirtualKey.M:
                ToggleMute();
                break;
            case VirtualKey.Up:
                StepVolume(5);
                break;
            case VirtualKey.Down:
                StepVolume(-5);
                break;
            case VirtualKey.I:
                if (_edit.IsEditing && !_vm.IsExporting) _edit.SetStartFromPlayhead();
                break;
            case VirtualKey.O:
                if (_edit.IsEditing && !_vm.IsExporting) _edit.SetEndFromPlayhead();
                break;
            case VirtualKey.S:
                if (_edit.IsEditing && !_vm.IsExporting) _edit.SplitAtPlayhead();
                break;
            case VirtualKey.Escape:
                if (_edit.IsEditing) _edit.ClearSelection();
                break;
            case VirtualKey.Delete:
                if (_edit.IsEditing && !_vm.IsExporting) _edit.RemoveSelectedSegment();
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
        HandleTimelineScrubStarted(seconds);
        HandleTimelineScrubCompleted(seconds);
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

    /// <summary>当前画质下拉选中的档位 key（Avalonia 版为 QualityOption，WinUI 侧包在 ComboBoxItem.Tag）。</summary>
    private string SelectedQualityComboKey()
        => QualityBox.SelectedItem is ComboBoxItem { Tag: QualityOption opt } ? opt.Key : "";

    private SelfTestReport NewSelfTestReport(string videoPath, string mode)
    {
        var report = new SelfTestReport
        {
            VideoPath = videoPath,
            LibmpvPath = _tools.LibmpvPath,
        };
        report.Metrics["selftest_mode"] = mode;
        return report;
    }

    private void AddMpvErrorCheck(SelfTestReport report)
    {
        if (_player == null)
        {
            return;
        }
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

    private static void WriteSelfTestReport(SelfTestReport report, string reportPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            var json = report.ToJson();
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
    }
}
