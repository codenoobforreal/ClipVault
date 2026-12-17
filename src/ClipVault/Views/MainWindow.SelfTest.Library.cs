using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using ClipVault.Verification;
using Microsoft.Data.Sqlite;

namespace ClipVault.Views;

/// <summary>
/// M1 媒体库端到端自测（窗口壳）：列表绑定/保存/重新探测、真实外部播放器进程、应用内打开、
/// 窗口拖放、播放器文件选择器、删除确认对话框与界面清理；无窗口核心检查见 LibraryCoreVerification。
/// </summary>
public partial class MainWindow
{
    // 录入输入与界面保存后的期望值：同一份只读数组在本次 selftest 内复用（CA1861）。
    private static readonly string[] LibraryInputActors = ["演员甲", "演员乙", "演员甲", " "];
    private static readonly string[] LibraryInputDirectors = ["导演甲"];
    private static readonly string[] LibraryInputCategories = ["评测", "自测", "评测"];
    private static readonly string[] LibrarySavedActors = ["演员甲", "演员丙", "演员乙"];

    private async Task RunLibrarySelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport
        {
            VideoPath = videoPath,
            LibmpvPath = _tools.LibmpvPath,
        };
        report.Metrics["selftest_mode"] = "library";
        var total = Stopwatch.StartNew();
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        int exitCode = 1;

        string tempDir = Path.Combine(AppPaths.DataDir, $"selftest-library-{Guid.NewGuid():N}");
        string tempDb = Path.Combine(tempDir, "library.db");
        LibraryStore? testStore = null;
        bool restoredUi = false;

        try
        {
            Directory.CreateDirectory(tempDir);
            if (_tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffprobe.exe，无法运行媒体库自测");

            // ---------- 0. 无窗口核心检查（独立验证模块） ----------
            await new LibraryCoreVerification(_tools).RunAsync(videoPath, tempDir, report);

            // 窗口壳自备最小数据：界面绑定、保存、重新探测、外部播放器与删除确认
            testStore = new LibraryStore(tempDb);
            testStore.Initialize();
            var probe = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            string fp = await Task.Run(() => Fingerprint.ComputeQuick(videoPath));
            var ingest = await Task.Run(() => testStore.Ingest(videoPath, probe, fp));
            testStore.UpdateMetadata(ingest.EntryId, "M1-UT-001", "ClipVault M1 元数据测试",
                LibraryInputActors,
                LibraryInputDirectors,
                LibraryInputCategories);

            string smallA = Path.Combine(tempDir, "rename-a.mp4");
            string smallB = Path.Combine(tempDir, "rename-b.mp4");
            await File.WriteAllBytesAsync(smallA, Enumerable.Range(0, 8192).Select(i => (byte)(i % 251)).ToArray());
            string smallFp = Fingerprint.ComputeQuick(smallA);
            var fakeInfo = new MediaInfo { Path = smallA, FormatName = "mov,mp4,m4a,3gp,3g2,mj2", Duration = 2.0, Size = 8192, BitRate = 32768 };
            var smallIngest = testStore.Ingest(smallA, fakeInfo, smallFp);
            File.Move(smallA, smallB);
            var reopened = new LibraryStore(tempDb);
            reopened.Initialize();

            // ---------- 8. 媒体库界面：列表、选中回填、保存、重新探测 ----------
            ShowLibraryView();
            LibraryView.Workspace.UseStore(reopened);
            LibraryView.Workspace.ReloadSelecting(ingest.EntryId);
            var vm = LibraryView.Workspace.ViewModel;
            bool uiLoaded = !PlayerRoot.IsVisible && LibraryView.IsVisible
                && vm.Entries.Count == 2
                && vm.SelectedEntry?.Id == ingest.EntryId
                && vm.EditCode == "M1-UT-001"
                && vm.EditTitle == "ClipVault M1 元数据测试"
                && vm.IsOnline
                && vm.TechnicalSummary.Contains("3840×2160");
            report.AddCheck("媒体库界面加载列表并回填编辑字段", uiLoaded,
                $"PlayerRoot.Visible={PlayerRoot.IsVisible}，LibraryView.Visible={LibraryView.IsVisible}，条目数={vm.Entries.Count}，选中={(vm.SelectedEntry?.TitleDisplay ?? "无")}，编号框={vm.EditCode}，标题框={vm.EditTitle}，技术摘要={vm.TechnicalSummary}");

            bool libraryPickerCalled = false;
            var flowUi = new FakeLibraryWorkspaceUi
            {
                OnPickIngestFiles = () =>
                {
                    libraryPickerCalled = true;
                    return Task.FromResult<IReadOnlyList<string>>(new[] { videoPath });
                },
            };
            var wsFlow = new LibraryWorkspace(flowUi, _tools.FfprobePath);
            wsFlow.UseStore(reopened);
            List<IngestResult> uiIngest = await wsFlow.PickAndIngestAsync();
            var flowVm = wsFlow.ViewModel;
            bool uiIngestOk = libraryPickerCalled && uiIngest.Count == 1 && !uiIngest[0].Created && uiIngest[0].EntryId == ingest.EntryId
                && flowVm.Entries.Count == 2 && flowVm.StatusText.Contains("已存在 1 条");
            report.AddCheck("文件选择器入口：媒体库入库（已存在原片复用）", uiIngestOk,
                $"选择器被调用={libraryPickerCalled}，结果数={uiIngest.Count}，created={(uiIngest.Count > 0 ? uiIngest[0].Created.ToString() : "无")}，id={(uiIngest.Count > 0 ? uiIngest[0].EntryId : 0)}，条目数={flowVm.Entries.Count}，状态栏={flowVm.StatusText}");
            LibraryView.Workspace.ReloadSelecting(ingest.EntryId);

            vm.EditTitle = "界面保存的新标题";
            vm.EditActors = "演员甲、演员丙；演员乙";
            bool savedUi = LibraryView.Workspace.SaveSelectedMetadata();
            var afterUiSave = reopened.GetById(ingest.EntryId)!;
            bool uiSaveOk = savedUi && afterUiSave.Title == "界面保存的新标题"
                && afterUiSave.Actors.SequenceEqual(LibrarySavedActors)
                && vm.SelectedEntry?.Title == "界面保存的新标题"
                && vm.StatusText.Contains("已保存");
            report.AddCheck("界面编辑并保存元数据", uiSaveOk,
                $"保存成功={savedUi}，标题={afterUiSave.Title}，演员=[{string.Join(",", afterUiSave.Actors)}]，状态栏={vm.StatusText}");

            bool reprobed = await LibraryView.Workspace.ReprobeSelectedAsync();
            var afterReprobe = reopened.GetById(ingest.EntryId)!;
            bool reprobeOk = reprobed && afterReprobe.Width == probe.Video?.Width && afterReprobe.Height == probe.Video?.Height
                && afterReprobe.VideoCodec == probe.Video?.Codec && vm.StatusText.Contains("重新探测");
            report.AddCheck("界面重新探测原片并回填技术参数", reprobeOk,
                $"成功={reprobed}，{afterReprobe.Width}×{afterReprobe.Height}，{afterReprobe.VideoCodec}，状态栏={vm.StatusText}");

            // ---------- 8a. 真实外部播放器进程启动（系统默认播放器） ----------
            LibraryView.Workspace.ReloadSelecting(ingest.EntryId);
            LastSystemPlayerProcess = null;
            OpenEntryWithSystemPlayer(afterReprobe);
            var ext = LastSystemPlayerProcess;
            int extPid = 0;
            string extName = "", extExe = "", extTitle = "";
            bool extAlive = false;
            if (ext != null)
            {
                try
                {
                    await Task.Delay(900); // 固定等待：系统外部播放器进程起来后刷新枚举
                    ext.Refresh();
                    extPid = ext.Id;
                    extAlive = !ext.HasExited;
                    if (extAlive)
                    {
                        extName = ext.ProcessName;
                        try { extExe = ext.MainModule?.FileName ?? ""; } catch { /* 权限不足忽略 */ }
                        try { extTitle = ext.MainWindowTitle ?? ""; } catch { /* 忽略 */ }
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Write("external player inspect failed: " + ex.Message);
                }
            }
            bool extCleanupKilled = false;
            if (ext != null)
            {
                try
                {
                    ext.Refresh();
                    if (!ext.HasExited && ext.Id != Environment.ProcessId &&
                        !new[] { "explorer", "System", "Idle", "csrss", "services", "wininit", "lsass", "svchost" }
                            .Contains(extName, StringComparer.OrdinalIgnoreCase))
                    {
                        ext.Kill(entireProcessTree: true);
                        extCleanupKilled = true;
                        await WaitUntilAsync(() =>
                        {
                            try { ext.Refresh(); return ext.HasExited; }
                            catch { return true; }
                        }, 4000);
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Write("external player cleanup failed: " + ex.Message);
                }
            }
            bool extExited = false;
            try { ext?.Refresh(); extExited = ext == null || ext.HasExited; }
            catch { extExited = true; }
            bool externalOk = string.IsNullOrEmpty(vm.DetailMessage) && ext != null && extPid > 0
                && extName.Length > 0 && (extAlive || extExited) && extExited
                && vm.StatusText.Contains("已用系统默认播放器打开");
            report.Metrics["external_player_pid"] = extPid;
            report.Metrics["external_player_process"] = extName;
            report.Metrics["external_player_exe"] = extExe;
            report.Metrics["external_player_title"] = extTitle;
            report.Metrics["external_player_cleaned"] = extCleanupKilled && extExited;
            report.AddCheck("真实外部播放器进程启动（系统默认播放器）", externalOk,
                $"pid={extPid}，进程={extName}，可执行={extExe}，标题=「{extTitle}」，启动后存活={extAlive}，已清理退出={extExited}，状态栏={vm.StatusText}");

            // ---------- 8b. 从媒体库打开条目进入应用内播放器 ----------
            long seqBeforePlayer = _source.FileLoadedSeq;
            await OpenEntryInPlayerAsync(afterReprobe);
            bool playerLoaded = await WaitForFileLoadedAsync(seqBeforePlayer, 10000, videoPath);
            bool playerViewOk = playerLoaded && PlayerRoot.IsVisible && !LibraryView.IsVisible
                && _player is { IsInitialized: true };
            report.AddCheck("从媒体库打开条目进入应用内播放器", playerViewOk,
                $"加载完成={playerLoaded}，PlayerRoot.Visible={PlayerRoot.IsVisible}，LibraryView.Visible={LibraryView.IsVisible}，mpv 初始化={_player?.IsInitialized}");

            // ---------- 8c. 窗口拖放：真实 DragOver / Drop 路由事件 ----------
            ShowLibraryView();
            long seqBeforeDrop = _source.FileLoadedSeq;
            bool overCopy = false, dropRaised = false;
            var storageFile = await TopLevel.GetTopLevel(this)!.StorageProvider.TryGetFileFromPathAsync(videoPath);
            if (storageFile != null)
            {
                // Avalonia 12：用 DataTransfer 构造真实拖放事件数据
                var dragData = new DataTransfer();
                dragData.Add(DataTransferItem.Create(DataFormat.File, storageFile));
                var overArgs = new DragEventArgs(DragDrop.DragOverEvent, dragData, this, new Point(200, 200), KeyModifiers.None);
                RaiseEvent(overArgs);
                overCopy = overArgs.DragEffects == DragDropEffects.Copy;
                var dropArgs = new DragEventArgs(DragDrop.DropEvent, dragData, this, new Point(200, 200), KeyModifiers.None);
                RaiseEvent(dropArgs);
                dropRaised = true;
            }
            bool dropLoaded = await WaitForFileLoadedAsync(seqBeforeDrop, 10000, videoPath);
            bool dropOk = storageFile != null && overCopy && dropRaised && dropLoaded && PlayerRoot.IsVisible && !LibraryView.IsVisible;
            report.AddCheck("窗口拖放视频：DragOver 接受并加载到播放器", dropOk,
                $"拖放文件项={storageFile?.Name ?? "未创建"}，DragOver 效果={(overCopy ? "Copy" : "未接受")}，Drop 后加载完成={dropLoaded}，PlayerRoot.Visible={PlayerRoot.IsVisible}，LibraryView.Visible={LibraryView.IsVisible}");

            // ---------- 8d. 播放器「打开视频」文件选择器路径 ----------
            long seqBeforePick = _source.FileLoadedSeq;
            bool playerPickerCalled = false;
            PlayerFilePickerOverride = () =>
            {
                playerPickerCalled = true;
                return Task.FromResult<string?>(videoPath);
            };
            try { await PickAndOpenAsync(); }
            finally { PlayerFilePickerOverride = null; }
            bool pickLoaded = await WaitForFileLoadedAsync(seqBeforePick, 10000, videoPath);
            bool pickOk = playerPickerCalled && pickLoaded && PlayerRoot.IsVisible;
            report.AddCheck("文件选择器入口：播放器打开视频", pickOk,
                $"选择器被调用={playerPickerCalled}，加载完成={pickLoaded}，PlayerRoot.Visible={PlayerRoot.IsVisible}");

            ShowLibraryView();
            LibraryView.Workspace.ReloadSelecting(ingest.EntryId);

            // ---------- 10a. 删除确认对话框：取消保留条目 ----------
            ShowLibraryView();
            LibraryView.Workspace.ReloadSelecting(smallIngest.EntryId);
            string dialogMessage = "", dialogConfirmLabel = "";
            ConfirmDialog.OpenedHook = d =>
            {
                dialogMessage = d.Message;
                dialogConfirmLabel = d.ConfirmLabel;
                Dispatcher.UIThread.Post(() => d.ClickCancel(), DispatcherPriority.Background);
            };
            bool cancelDeleted;
            try { cancelDeleted = await LibraryView.Workspace.RequestDeleteSelectedAsync(); }
            finally { ConfirmDialog.OpenedHook = null; }
            bool cancelOk = !cancelDeleted && reopened.GetById(smallIngest.EntryId) != null
                && dialogMessage.Contains("确定删除条目") && dialogConfirmLabel == "删除";
            report.AddCheck("删除确认对话框：取消保留条目", cancelOk,
                $"对话框文案=「{dialogMessage}」，确认按钮=「{dialogConfirmLabel}」，返回={cancelDeleted}，条目仍存在={reopened.GetById(smallIngest.EntryId) != null}");

            // ---------- 10b. 删除确认对话框：确认后删除并级联清理 ----------
            LibraryView.Workspace.ReloadSelecting(ingest.EntryId);
            string confirmMessage = "";
            ConfirmDialog.OpenedHook = d =>
            {
                confirmMessage = d.Message;
                Dispatcher.UIThread.Post(() => d.ClickConfirm(), DispatcherPriority.Background);
            };
            bool deletedUi;
            try { deletedUi = await LibraryView.Workspace.RequestDeleteSelectedAsync(); }
            finally { ConfirmDialog.OpenedHook = null; }
            long entriesLeft = reopened.CountEntries();
            long peopleLeft = Scalar(reopened.DbPath, "SELECT COUNT(*) FROM people");
            long catsLeft = Scalar(reopened.DbPath, "SELECT COUNT(*) FROM categories");
            long linksLeft = Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entry_people")
                           + Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entry_categories");
            long ftsLeft = Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entries_fts");
            bool videoStillExists = File.Exists(videoPath);
            bool deleteOk = deletedUi && confirmMessage.Contains("界面保存的新标题") && entriesLeft == 1 && peopleLeft == 0 && catsLeft == 0
                && linksLeft == 0 && ftsLeft == 1 && videoStillExists;
            report.AddCheck("删除确认对话框：确认删除并级联清理（保留原片）", deleteOk,
                $"对话框文案=「{confirmMessage}」，确认删除={deletedUi}；剩余条目={entriesLeft}，people={peopleLeft}，categories={catsLeft}，关联={linksLeft}，FTS行={ftsLeft}，原片仍在={videoStillExists}");

            reopened.Delete(smallIngest.EntryId);
            bool allGone = reopened.CountEntries() == 0
                && Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entries_fts") == 0
                && Scalar(reopened.DbPath, "SELECT COUNT(*) FROM people") == 0;
            report.Metrics["final_entry_count"] = reopened.CountEntries();
            report.AddCheck("清空后无残留条目/FTS/人员", allGone,
                $"条目={reopened.CountEntries()}，FTS={Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entries_fts")}，people={Scalar(reopened.DbPath, "SELECT COUNT(*) FROM people")}");

        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("library selftest exception: " + ex);
        }
        finally
        {
            try
            {
                LibraryView.Workspace.UseStore(AppServices.Library);
                ShowPlayerView();
                restoredUi = true;
            }
            catch (Exception ex)
            {
                DiagLog.Write("library selftest restore ui failed: " + ex.Message);
            }
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
            catch (Exception ex)
            {
                DiagLog.Write("library selftest cleanup failed: " + ex.Message);
            }

            total.Stop();
            report.TotalMs = total.ElapsedMilliseconds;
            report.Passed = report.Errors.Count == 0 && report.Checks.Count > 0 && report.Checks.All(c => c.Passed);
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
            Console.WriteLine($"[SELFTEST] RESULT {(report.Passed ? "PASS" : "FAIL")} checks={passed}/{report.Checks.Count} total={report.TotalMs} ms (uiRestored={restoredUi})");
            Console.Out.Flush();
            exitCode = report.Passed ? 0 : 1;
        }

        Dispatcher.UIThread.Post(() => desktop?.Shutdown(exitCode));
    }

    private static long Scalar(string dbPath, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
