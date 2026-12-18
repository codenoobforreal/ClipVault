using System.Diagnostics;
using ClipVault.Backup;
using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Verification;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;

namespace ClipVault.Win;

public sealed partial class Phase1ValidationWindow
{
    private static readonly string[] CoreTestActors = ["演员甲"];
    private static readonly string[] CoreTestDirectors = ["导演乙"];
    private static readonly string[] CoreTestCategories = ["类别丙"];

    private async Task RunPhase1ValidationAsync(string outDir)
    {
        var total = Stopwatch.StartNew();
        var report = new SelfTestReport
        {
            App = "ClipVault.Win Phase 1 小验证",
            VideoPath = VideoPath,
            LibmpvPath = AppServices.Tools.LibmpvPath,
        };
        bool aot = !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;
        report.Metrics["runtime_aot"] = aot;
        report.Metrics["runtime"] = aot ? "NativeAOT" : "JIT";
        try
        {
            await EnsureMainHwndAsync();
            await WaitUntilAsync(() => Toolbar.ActualHeight > 0, 3000);

            if (Wants("v3"))
            {
                await ValidateMpvAsync(report);
            }
            if (Wants("v1"))
            {
                await ValidatePopupsOverVideoAsync(report, outDir);
            }
            if (Wants("v2"))
            {
                await ValidateInputAndPickersAsync(report);
            }
            if (Wants("v4"))
            {
                await ValidateCoreAotDependenciesAsync(report);
            }
            if (Wants("v5"))
            {
                await ValidateDpiAsync(report);
            }
            if (Wants("v6"))
            {
                await ValidateTimelineRenderingAsync(report, outDir);
            }
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("验证流程未中断", false, ex.Message);
        }

        total.Stop();
        report.TotalMs = total.ElapsedMilliseconds;
        bool passed = report.Errors.Count == 0 && report.Checks.Count > 0 && report.Checks.All(c => c.Passed);
        report.Passed = passed;

        try
        {
            Directory.CreateDirectory(outDir);
            string reportPath = Path.Combine(outDir, "phase1-validation.json");
            File.WriteAllText(reportPath, report.ToJson(), new System.Text.UTF8Encoding(false));
            StatusText.Text = passed
                ? $"Phase 1 验证 PASS（{report.Checks.Count} 项）→ {reportPath}"
                : $"Phase 1 验证 FAIL（{report.Checks.Count(c => !c.Passed)}/{report.Checks.Count} 项失败）→ {reportPath}";
        }
        catch (Exception ex)
        {
            report.Errors.Add("report write failed: " + ex);
            StatusText.Text = "Phase 1 验证报告写入失败：" + ex.Message;
        }

        // 固定等待：给窗口一帧时间显示结果状态栏后再关闭
        await Task.Delay(120);
        FinishWindow(passed ? 0 : 1);
    }

    private bool Wants(string key)
    {
        if (string.IsNullOrWhiteSpace(_only))
        {
            return true;
        }
        return _only.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Any(k => string.Equals(k.Trim(), key, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition())
                {
                    return true;
                }
            }
            catch
            {
                // 忽略瞬时异常
            }
            await Task.Delay(pollMs);
        }
        try
        {
            return condition();
        }
        catch
        {
            return false;
        }
    }

    private static string RectText(Win32.Rect rect)
        => $"[{rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top}]";

    // ---------------------------------------------------------------- 11.3-3 mpv

    private async Task ValidateMpvAsync(SelfTestReport report)
    {
        var initSw = Stopwatch.StartNew();
        bool init;
        try
        {
            init = await EnsureMpvAsync();
        }
        catch (Exception ex)
        {
            report.AddCheck("mpv 初始化（WinUI 壳 + libmpv DllImportResolver）", false, ex.Message);
            return;
        }
        initSw.Stop();
        var player = _player;
        bool initOk = init && player is not null;
        report.AddCheck("mpv 初始化（WinUI 壳 + libmpv DllImportResolver）", initOk,
            initOk
                ? $"client API {player!.ApiVersionText}，耗时 {initSw.ElapsedMilliseconds} ms，libmpv={AppServices.Tools.LibmpvPath}"
                : "MpvPlayer 初始化失败（检查 libmpv-2.dll）");
        if (!initOk)
        {
            return;
        }
        player = _player!;
        if (!File.Exists(VideoPath))
        {
            report.AddCheck("测试视频存在", false, "缺少 " + VideoPath);
            return;
        }

        var loadSw = Stopwatch.StartNew();
        player.LoadFile(VideoPath);
        bool loaded = await WaitUntilAsync(() => player.Duration > 0 && player.VideoWidth > 0, 15000);
        await WaitUntilAsync(() => player.HwdecCurrent.Length > 0, 5000);
        loadSw.Stop();
        report.Metrics["mpv_load_ms"] = loadSw.ElapsedMilliseconds;
        report.Metrics["mpv_hwdec"] = player.HwdecCurrent;
        report.Metrics["mpv_video_size"] = $"{player.VideoWidth}x{player.VideoHeight}";
        report.Metrics["mpv_codec"] = player.VideoCodec;
        report.AddCheck("4K 视频加载与硬解", loaded && player.VideoWidth > 0 && player.HwdecCurrent.Length > 0,
            $"加载 {loadSw.ElapsedMilliseconds} ms；{player.VideoWidth}×{player.VideoHeight}；hwdec={player.HwdecCurrent}；codec={player.VideoCodec}");

        double startPos = player.Position;
        bool advanced = await WaitUntilAsync(() => player.Position - startPos > 0.2, 3000);
        double delta = player.Position - startPos;
        report.Metrics["mpv_play_delta"] = Math.Round(delta, 3);
        report.AddCheck("播放推进", advanced, $"起点 {startPos:0.00}s → {player.Position:0.00}s（Δ={delta:0.00}s）");

        player.SetPaused(true);
        var seekSw = Stopwatch.StartNew();
        player.SeekExact(2.0);
        bool seeked = await WaitUntilAsync(() => Math.Abs(player.Position - 2.0) < 0.5, 5000);
        seekSw.Stop();
        report.Metrics["mpv_seek_ms"] = seekSw.ElapsedMilliseconds;
        report.AddCheck("精确 seek 与暂停", seeked,
            $"目标 2.000s，落点 {player.Position:0.000}s，耗时 {seekSw.ElapsedMilliseconds} ms，pause={player.IsPaused}");
        // 固定等待：等暂停帧渲染完成，供后续弹层截图取证
        await Task.Delay(250);
    }

    // ---------------------------------------------------------------- 11.3-1 弹层悬于视频之上

    private async Task ValidatePopupsOverVideoAsync(SelfTestReport report, string outDir)
    {
        if (_player is null)
        {
            bool init = await EnsureMpvAsync();
            if (!init)
            {
                report.AddCheck("弹层悬于视频之上", false, "mpv 未初始化，无法构造视频子窗口");
                return;
            }
        }
        var player = _player!;
        if (player.VideoWidth == 0)
        {
            player.LoadFile(VideoPath);
            bool loaded = await WaitUntilAsync(() => player.VideoWidth > 0, 15000);
            if (loaded)
            {
                player.SetPaused(true);
                player.SeekExact(2.0);
                await WaitUntilAsync(() => Math.Abs(player.Position - 2.0) < 0.5, 5000);
            }
        }
        // 固定等待：等暂停帧上屏后再截图
        await Task.Delay(200);
        RepositionChild();
        Win32.MakeTopMost(_mainHwnd);
        // 固定等待：确保验证窗口位于最前再打开弹层取证
        await Task.Delay(120);

        uint pid = (uint)Environment.ProcessId;
        Win32.GetWindowRect(_mainHwnd, out var mainRect);
        Win32.GetClientRect(_mainHwnd, out var client);
        var origin = new Win32.Point();
        Win32.ClientToScreen(_mainHwnd, ref origin);
        double scale = Win32.GetDpiForWindow(_mainHwnd) / 96.0;
        int toolbarPx = (int)Math.Round(Toolbar.ActualHeight * scale);
        var videoRect = new Win32.Rect
        {
            Left = origin.X,
            Top = origin.Y + toolbarPx,
            Right = origin.X + client.Right,
            Bottom = origin.Y + client.Bottom,
        };

        // ---- Flyout：截图探针色像素统计 ----
        _probeFlyout.Hide();
        // 固定等待：收起旧弹层
        await Task.Delay(60);
        _probeFlyout.ShowAt(FlyoutButton);
        List<Win32.PopupWindowInfo> flyoutPopups = [];
        bool flyoutFound = await WaitUntilAsync(() =>
        {
            flyoutPopups = Win32.FindProcessPopupWindows(pid, _mainHwnd, mainRect);
            return flyoutPopups.Any(p => p.Rect.Right - p.Rect.Left >= 180 && p.Rect.Bottom - p.Rect.Top >= 60);
        }, 4000);
        // 固定等待：弹层首帧渲染
        await Task.Delay(180);
        string flyoutShot = Path.Combine(outDir, "phase1-v1-flyout.png");
        string? flyoutShotPath = ScreenCapture.CaptureClient(_mainHwnd, flyoutShot);
        int probePixels = flyoutShotPath is null ? 0 : ScreenCapture.CountColor(flyoutShotPath, 249, 0, 214, 10);
        var flyoutPopup = flyoutPopups
            .OrderByDescending(p => (long)(p.Rect.Right - p.Rect.Left) * (p.Rect.Bottom - p.Rect.Top))
            .FirstOrDefault();
        bool flyoutOverVideo = flyoutPopup is not null && Win32.RectIntersects(flyoutPopup.Rect, videoRect);
        int expectedPixels = (int)(360 * 120 * scale * scale * 0.4);
        bool flyoutPass = flyoutFound && flyoutOverVideo && probePixels >= Math.Max(4000, expectedPixels);
        report.Metrics["v1_flyout_class"] = flyoutPopup?.ClassName ?? "";
        report.Metrics["v1_flyout_probe_pixels"] = probePixels;
        report.Metrics["v1_flyout_screenshot"] = flyoutShot;
        report.AddCheck("Flyout 弹层悬在视频子窗口之上（像素取证）", flyoutPass,
            $"弹层窗口={(flyoutPopup is null ? "未找到" : $"{flyoutPopup.ClassName} {RectText(flyoutPopup.Rect)}")}；与视频区相交={flyoutOverVideo}；探针像素={probePixels}；截图={flyoutShot}");
        _probeFlyout.Hide();
        // 固定等待：收起 Flyout 后再测 ComboBox
        await Task.Delay(80);

        // ---- ComboBox：下拉命中测试 + 截图取证 ----
        ProbeCombo.IsDropDownOpen = true;
        List<Win32.PopupWindowInfo> comboPopups = [];
        bool comboFound = await WaitUntilAsync(() =>
        {
            comboPopups = Win32.FindProcessPopupWindows(pid, _mainHwnd, mainRect);
            return comboPopups.Any(p => p.Rect.Right - p.Rect.Left >= 100 && p.Rect.Bottom - p.Rect.Top >= 60);
        }, 4000);
        // 固定等待：下拉首帧渲染
        await Task.Delay(180);
        string comboShot = Path.Combine(outDir, "phase1-v1-combobox.png");
        ScreenCapture.CaptureClient(_mainHwnd, comboShot);
        var comboPopup = comboPopups
            .OrderByDescending(p => (long)(p.Rect.Right - p.Rect.Left) * (p.Rect.Bottom - p.Rect.Top))
            .FirstOrDefault();
        bool comboOverVideo = comboPopup is not null && Win32.RectIntersects(comboPopup.Rect, videoRect);
        bool comboTopMost = false;
        string hitInfo = "";
        if (comboPopup is not null)
        {
            var center = new Win32.Point
            {
                X = (comboPopup.Rect.Left + comboPopup.Rect.Right) / 2,
                Y = (comboPopup.Rect.Top + comboPopup.Rect.Bottom) / 2,
            };
            IntPtr hit = Win32.WindowFromPoint(center);
            IntPtr root = Win32.GetAncestor(hit, Win32.GaRoot);
            comboTopMost = hit != IntPtr.Zero
                && Win32.IsWindowOwnedByProcess(hit, pid)
                && root == comboPopup.Hwnd
                && root != _mainHwnd
                && root != _mpvHwnd;
            hitInfo = $"命中类={Win32.GetWindowClassName(hit)} 根={root.ToInt64():X}";
        }
        bool comboPass = comboFound && comboOverVideo && comboTopMost;
        report.Metrics["v1_combo_class"] = comboPopup?.ClassName ?? "";
        report.Metrics["v1_combo_screenshot"] = comboShot;
        report.AddCheck("ComboBox 下拉弹层悬在视频子窗口之上（命中测试）", comboPass,
            $"下拉窗口={(comboPopup is null ? "未找到" : $"{comboPopup.ClassName} {RectText(comboPopup.Rect)}")}；与视频区相交={comboOverVideo}；顶层命中={comboTopMost}；{hitInfo}；截图={comboShot}");
        ProbeCombo.IsDropDownOpen = false;
        // 固定等待：收起下拉
        await Task.Delay(80);
    }

    // ---------------------------------------------------------------- 11.3-2 拖放 / 选择器 / 快捷键 / 中文输入

    private async Task ValidateInputAndPickersAsync(SelfTestReport report)
    {
        report.AddCheck("窗口拖放接线（AllowDrop + DragOver/Drop）", DropConfigured,
            $"AllowDrop={Root.AllowDrop}，DragOver已挂={DragOverWired}，Drop已挂={DropHandlerWired}（真实 Explorer 拖放仍需人工确认）");

        bool foreground = Win32.SetForegroundWindow(_mainHwnd);
        // 固定等待：等待窗口成为前台
        await Task.Delay(150);
        ResetShortcutTriggered();
        Win32.SendKeyWithCtrl(Win32.VkL);
        bool shortcut = await WaitUntilAsync(() => ShortcutTriggered, 2000);
        if (!shortcut)
        {
            Win32.SetForegroundWindow(_mainHwnd);
            // 固定等待：前台切换重试
            await Task.Delay(150);
            Win32.SendKeyWithCtrl(Win32.VkL);
            shortcut = await WaitUntilAsync(() => ShortcutTriggered, 2000);
        }
        report.Metrics["v2_shortcut_ctrl_l"] = shortcut;
        report.AddCheck("键盘快捷键（注入 Ctrl+L 触发 KeyboardAccelerator）", shortcut,
            $"前台切换={foreground}，已触发={shortcut}，状态栏=「{StatusText.Text}」");

        InputBox.Text = "";
        Win32.SetForegroundWindow(_mainHwnd);
        InputBox.Focus(FocusState.Programmatic);
        // 固定等待：等待 TextBox 获得键盘焦点
        await Task.Delay(150);
        Win32.SendUnicodeText("中文输入");
        bool chineseTyped = await WaitUntilAsync(
            () => string.Equals(InputBox.Text, "中文输入", StringComparison.Ordinal), 2500);
        report.Metrics["v2_textbox_text"] = InputBox.Text;
        report.Metrics["v2_textbox_focus"] = InputBox.FocusState.ToString();
        report.AddCheck("中文文本输入（Unicode 注入 TextBox）", chineseTyped,
            $"输入框结果=「{InputBox.Text}」，焦点={InputBox.FocusState}（真实输入法组合过程需人工确认）");

        bool pickerOk = false;
        string pickerDetail;
        try
        {
            var picker = CreatePicker();
            pickerOk = picker is not null;
            pickerDetail = $"FileOpenPicker 构造 + InitializeWithWindow 成功，过滤器数={picker!.FileTypeFilter.Count}（真实对话框交互需人工确认）";
        }
        catch (Exception ex)
        {
            pickerDetail = "异常：" + ex.Message;
        }
        report.AddCheck("现代文件选择器（WinAppSDK FileOpenPicker + 窗口初始化）", pickerOk, pickerDetail);
    }

    // ---------------------------------------------------------------- 11.3-4 核心依赖 AOT 兼容

    private async Task ValidateCoreAotDependenciesAsync(SelfTestReport report)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "clipvault-p1-core-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // SQLite：建库、写手工条目、查询
            var store = new LibraryStore(Path.Combine(tempDir, "core.db"));
            store.Initialize();
            var entry = store.CreateManual("AOT-001", "AOT 验证条目",
                CoreTestActors, CoreTestDirectors, CoreTestCategories);
            int hits = store.Search(new EntryQuery { Keyword = "AOT" }).TotalCount;
            bool sqliteOk = entry.Id > 0 && store.CountEntries() == 1 && hits == 1;
            report.AddCheck("核心依赖 · SQLite（e_sqlite3 建库 / 写入 / FTS 查询）", sqliteOk,
                $"条目 id={entry.Id} 编号={entry.Code} 标题={entry.Title}，库内总数={store.CountEntries()}，关键词命中={hits}");

            // System.IO.Hashing：快速指纹
            string fingerprint = Fingerprint.ComputeQuick(VideoPath);
            bool hashOk = fingerprint.Length >= 10 && fingerprint.Contains('-');
            report.AddCheck("核心依赖 · System.IO.Hashing（快速指纹 XxHash64）", hashOk,
                $"指纹={fingerprint}，视频={Path.GetFileName(VideoPath)}");

            // System.Text.Json source-gen：AppConfig 读写
            string configPath = Path.Combine(tempDir, "config.json");
            var cfg = AppConfig.LoadOrCreate(configPath);
            bool configOk = File.Exists(configPath)
                && cfg.DefaultQuality == "source"
                && File.ReadAllText(configPath).Contains("defaultQuality", StringComparison.Ordinal);
            report.AddCheck("核心依赖 · System.Text.Json 源生成（AppConfig 读写）", configOk,
                $"文件存在={File.Exists(configPath)}，defaultQuality={cfg.DefaultQuality}");

            // .mblib 备份导出/导入（BackupManifest + BackupLibrary 源生成）
            string backupPath = Path.Combine(tempDir, "aot-check.mblib");
            var export = BackupService.Export(store, backupPath);
            var rebuilt = new LibraryStore(Path.Combine(tempDir, "rebuilt.db"));
            rebuilt.Initialize();
            var import = BackupService.Import(rebuilt, backupPath, ImportMode.Replace);
            var restored = rebuilt.Search(new EntryQuery { Code = "AOT-001" }).Entries.FirstOrDefault();
            bool backupOk = export.EntryCount == 1
                && import.Created == 1
                && rebuilt.CountEntries() == 1
                && restored is not null
                && restored.Title == "AOT 验证条目"
                && restored.Actors.Count == 1
                && restored.Actors[0] == "演员甲";
            report.AddCheck("核心依赖 · 备份源生成（.mblib 导出 / 导入往返）", backupOk,
                $"导出 {export.EntryCount} 条；导入新建 {import.Created} 条；重建库总数={rebuilt.CountEntries()}；还原标题={restored?.Title} 演员=[{string.Join(",", restored?.Actors ?? new List<string>())}]");
        }
        catch (Exception ex)
        {
            report.Errors.Add("core-aot: " + ex);
            report.AddCheck("核心依赖 AOT 验证未中断", false, ex.Message);
        }
        finally
        {
            try
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, true);
                }
            }
            catch
            {
                // 清理失败不影响结论
            }
        }
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------- 11.3-5 混合 DPI 多屏

    private async Task ValidateDpiAsync(SelfTestReport report)
    {
        var monitors = Win32.GetMonitors();
        int awareness = Win32.GetDpiAwareness();
        uint windowDpi = _mainHwnd != IntPtr.Zero ? Win32.GetDpiForWindow(_mainHwnd) : 0;
        var distinct = monitors.Select(m => m.DpiX).Distinct().OrderBy(d => d).ToList();
        report.Metrics["v5_monitor_count"] = monitors.Count;
        report.Metrics["v5_monitor_dpis"] = string.Join(" | ", monitors.Select(
            m => $"{m.DpiX}x{m.DpiY}@{(m.Primary ? "primary" : "secondary")} {m.Monitor.Left},{m.Monitor.Top} {m.Monitor.Right - m.Monitor.Left}x{m.Monitor.Bottom - m.Monitor.Top}"));
        report.Metrics["v5_dpi_awareness"] = awareness;
        report.Metrics["v5_window_dpi"] = windowDpi;
        bool perMonitor = awareness == 2;
        bool windowDpiMatches = monitors.Any(m => Math.Abs(m.DpiX - windowDpi) <= 1);
        string detail = $"显示器 {monitors.Count} 台，DPI=[{string.Join(",", distinct)}]，线程感知等级={awareness}（2=PerMonitor），主窗口 DPI={windowDpi}（{windowDpi / 96.0:0.00}x）";

        if (distinct.Count >= 2 && _mainHwnd != IntPtr.Zero)
        {
            var target = monitors.FirstOrDefault(m => Math.Abs(m.DpiX - windowDpi) > 1);
            bool moved = false;
            uint newDpi = windowDpi;
            if (target is not null)
            {
                int cx = (target.Monitor.Left + target.Monitor.Right) / 2 - 400;
                int cy = (target.Monitor.Top + target.Monitor.Bottom) / 2 - 300;
                try
                {
                    AppWindow.Move(new Windows.Graphics.PointInt32(cx, cy));
                }
                catch
                {
                    // 移动失败按未通过处理
                }
                moved = await WaitUntilAsync(() =>
                {
                    newDpi = Win32.GetDpiForWindow(_mainHwnd);
                    return Math.Abs(newDpi - target.DpiX) <= 1;
                }, 3000);
                RepositionChild();
                report.Metrics["v5_cross_dpi_target"] = target.DpiX;
                report.Metrics["v5_cross_dpi_after"] = newDpi;
            }
            report.AddCheck("混合 DPI 多屏（PerMonitorV2 + 跨屏 DPI 切换）", perMonitor && windowDpiMatches && moved,
                $"{detail}；跨屏移动={moved}，切换后窗口 DPI={newDpi}");
        }
        else
        {
            report.AddCheck("PerMonitorV2 DPI 感知与当前缩放", perMonitor && windowDpiMatches && windowDpi > 0,
                $"{detail}；环境限制：当前机器无不同 DPI 的显示器，跨屏混合 DPI 切换待真机补验");
        }
    }
}
