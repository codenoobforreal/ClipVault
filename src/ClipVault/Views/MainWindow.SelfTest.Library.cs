using System.Diagnostics;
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
using Microsoft.Data.Sqlite;

namespace ClipVault.Views;

/// <summary>
/// M1 自测：SQLite 建表、入库与 FFprobe 自动回填、元数据增删改查、FTS5、文件状态、
/// 系统播放器边界以及媒体库界面绑定。使用独立临时数据库，不污染正式媒体库。
/// </summary>
public partial class MainWindow
{
    private LibraryWorkspace NewLibraryWorkspace(FakeLibraryWorkspaceUi ui) => new LibraryWorkspace(ui, _tools.FfprobePath);

    /// <summary>自测用界面适配器：以回调替代原生选择器与确认对话框。</summary>
    private sealed class FakeLibraryWorkspaceUi : ILibraryWorkspaceUi
    {
        public Func<Task<IReadOnlyList<string>>>? OnPickIngestFiles { get; set; }
        public Func<Task<string?>>? OnPickExportPath { get; set; }
        public Func<Task<string?>>? OnPickImportPath { get; set; }
        public Func<string, Task<string?>>? OnPickFolder { get; set; }
        public Func<string, string, Task<bool>>? OnConfirm { get; set; }
        public List<string> FolderTitles { get; } = new();
        public List<string> ConfirmMessages { get; } = new();
        public List<string> ConfirmLabels { get; } = new();
        public int ConfirmCalls { get; private set; }

        public Task<IReadOnlyList<string>> PickIngestFilesAsync()
            => OnPickIngestFiles != null ? OnPickIngestFiles() : Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<string?> PickBackupExportPathAsync()
            => OnPickExportPath != null ? OnPickExportPath() : Task.FromResult<string?>(null);

        public Task<string?> PickBackupImportPathAsync()
            => OnPickImportPath != null ? OnPickImportPath() : Task.FromResult<string?>(null);

        public Task<string?> PickFolderAsync(string title)
        {
            FolderTitles.Add(title);
            return OnPickFolder != null ? OnPickFolder(title) : Task.FromResult<string?>(null);
        }

        public Task<bool> ConfirmAsync(string message, string confirmLabel)
        {
            ConfirmCalls++;
            ConfirmMessages.Add(message);
            ConfirmLabels.Add(confirmLabel);
            return OnConfirm != null ? OnConfirm(message, confirmLabel) : Task.FromResult(true);
        }
    }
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

            testStore = new LibraryStore(tempDb);
            testStore.Initialize();

            // ---------- 1. 建表 / WAL / FTS5 ----------
            var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long userVersion = 0;
            string journalMode = "";
            using (var conn = new SqliteConnection($"Data Source={tempDb}"))
            {
                conn.Open();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' AND name NOT LIKE 'entries_fts_%'";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) tables.Add(r.GetString(0));
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA user_version";
                    userVersion = Convert.ToInt64(cmd.ExecuteScalar());
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA journal_mode";
                    journalMode = Convert.ToString(cmd.ExecuteScalar()) ?? "";
                }
            }
            string[] expectedTables = { "entries", "people", "categories", "entry_people", "entry_categories", "entries_fts" };
            bool schemaOk = expectedTables.All(tables.Contains) && userVersion == LibraryStore.SchemaVersion
                && string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase);
            report.Metrics["schema_tables"] = string.Join(",", tables.OrderBy(t => t));
            report.Metrics["schema_user_version"] = userVersion;
            report.Metrics["journal_mode"] = journalMode;
            report.AddCheck("SQLite 建表（entries/people/categories/关联表/FTS5，WAL）", schemaOk,
                $"表={string.Join(",", expectedTables.Where(tables.Contains))}；user_version={userVersion}；journal_mode={journalMode}");

            // ---------- 2. 入库 + FFprobe 自动回填 ----------
            var probe = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            string fp = await Task.Run(() => Fingerprint.ComputeQuick(videoPath));
            var swIngest = Stopwatch.StartNew();
            var ingest = await Task.Run(() => testStore.Ingest(videoPath, probe, fp));
            swIngest.Stop();
            var entry = ingest.Entry;
            bool backfillOk = ingest.Created
                && Math.Abs(entry.DurationSeconds - probe.Duration) < 0.01
                && entry.Width == probe.Video?.Width && entry.Height == probe.Video?.Height
                && entry.VideoCodec == probe.Video?.Codec
                && entry.Container.Length > 0
                && entry.FileSize == probe.Size
                && entry.BitRate > 0
                && entry.Fingerprint == fp
                && entry.FileStatus == LibraryStore.StatusOnline
                && (probe.Audio == null || entry.AudioCodec == probe.Audio.Codec);
            report.Metrics["ingest_entry_id"] = ingest.EntryId;
            report.Metrics["ingest_ms"] = swIngest.ElapsedMilliseconds;
            report.Metrics["ingest_technical"] = entry.TechnicalSummary;
            report.AddCheck("入库并自动回填技术参数（FFprobe）", backfillOk,
                $"id={ingest.EntryId}，耗时 {swIngest.ElapsedMilliseconds} ms；时长 {entry.DurationSeconds:0.000}s，{entry.Width}×{entry.Height}，{entry.VideoCodec}，{entry.Container}，{MediaProbe.FormatSize(entry.FileSize)}，指纹 {entry.Fingerprint}");

            // ---------- 3. 重复打开不重复创建 ----------
            var again = await Task.Run(() => testStore.Ingest(videoPath, probe, fp));
            long countAfterDup = testStore.CountEntries();
            report.AddCheck("重复打开同一原片不重复创建条目",
                !again.Created && again.EntryId == ingest.EntryId && countAfterDup == 1,
                $"再次入库 created={again.Created}，id={again.EntryId}（首次 {ingest.EntryId}），条目总数={countAfterDup}");

            // ---------- 4. 内容指纹识别改名后的同一原片 ----------
            string smallA = Path.Combine(tempDir, "rename-a.mp4");
            string smallB = Path.Combine(tempDir, "rename-b.mp4");
            await File.WriteAllBytesAsync(smallA, Enumerable.Range(0, 8192).Select(i => (byte)(i % 251)).ToArray());
            string smallFp = Fingerprint.ComputeQuick(smallA);
            var fakeInfo = new MediaInfo { Path = smallA, FormatName = "mov,mp4,m4a,3gp,3g2,mj2", Duration = 2.0, Size = 8192, BitRate = 32768 };
            var smallIngest = testStore.Ingest(smallA, fakeInfo, smallFp);
            File.Move(smallA, smallB);
            var movedIngest = testStore.Ingest(smallB, fakeInfo, smallFp);
            bool movedOk = movedIngest.Created == false && movedIngest.EntryId == smallIngest.EntryId
                && string.Equals(movedIngest.Entry.FilePath, Path.GetFullPath(smallB), StringComparison.OrdinalIgnoreCase)
                && testStore.CountEntries() == 2;
            report.AddCheck("按内容指纹识别改名后的同一原片", movedOk,
                $"改名前后 id={smallIngest.EntryId}→{movedIngest.EntryId}，created={(movedIngest.Created ? "是" : "否")}，路径={movedIngest.Entry.FilePath}，条目总数={testStore.CountEntries()}");

            // ---------- 5. 元数据更新 + 关联 + FTS ----------
            testStore.UpdateMetadata(ingest.EntryId, "M1-UT-001", "ClipVault M1 元数据测试",
                new[] { "演员甲", "演员乙", "演员甲", " " },
                new[] { "导演甲" },
                new[] { "评测", "自测", "评测" });
            var updated = testStore.GetById(ingest.EntryId)!;
            string ftsText = "";
            long ftsMatchCount = 0;
            long actorRows = 0, directorRows = 0, categoryRows = 0;
            using (var conn = new SqliteConnection($"Data Source={tempDb}"))
            {
                conn.Open();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT code || ' | ' || title || ' | ' || people || ' | ' || categories FROM entries_fts WHERE rowid=$id";
                    cmd.Parameters.AddWithValue("$id", ingest.EntryId);
                    ftsText = Convert.ToString(cmd.ExecuteScalar()) ?? "";
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM entries_fts WHERE entries_fts MATCH 'ClipVault'";
                    ftsMatchCount = Convert.ToInt64(cmd.ExecuteScalar());
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM people WHERE role='actor'";
                    actorRows = Convert.ToInt64(cmd.ExecuteScalar());
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM people WHERE role='director'";
                    directorRows = Convert.ToInt64(cmd.ExecuteScalar());
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM categories";
                    categoryRows = Convert.ToInt64(cmd.ExecuteScalar());
                }
            }
            bool metadataOk = updated.Code == "M1-UT-001"
                && updated.Title == "ClipVault M1 元数据测试"
                && updated.Actors.SequenceEqual(new[] { "演员甲", "演员乙" })
                && updated.Directors.SequenceEqual(new[] { "导演甲" })
                && updated.Categories.SequenceEqual(new[] { "评测", "自测" })
                && actorRows == 2 && directorRows == 1 && categoryRows == 2
                && ftsText.Contains("M1-UT-001") && ftsText.Contains("ClipVault M1 元数据测试")
                && ftsText.Contains("演员甲") && ftsText.Contains("自测")
                && ftsMatchCount == 1;
            report.Metrics["fts_text"] = ftsText;
            report.AddCheck("录入并更新元数据（编号/标题/演员/导演/类别 + FTS 同步）", metadataOk,
                $"编号={updated.Code}，标题={updated.Title}，演员=[{string.Join(",", updated.Actors)}]，导演=[{string.Join(",", updated.Directors)}]，类别=[{string.Join(",", updated.Categories)}]；people(演员/导演)={actorRows}/{directorRows}，categories={categoryRows}；FTS={ftsText}；MATCH ClipVault={ftsMatchCount}");

            // ---------- 6. 编号唯一约束 ----------
            string dupMsg = "";
            bool dupRejected = false;
            try
            {
                testStore.UpdateMetadata(smallIngest.EntryId, "M1-UT-001", "冲突编号", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
            }
            catch (InvalidOperationException ex)
            {
                dupRejected = true;
                dupMsg = ex.Message;
            }
            var smallAfterDup = testStore.GetById(smallIngest.EntryId)!;
            report.AddCheck("编号唯一约束", dupRejected && smallAfterDup.Code == "" && dupMsg.Contains("编号已存在"),
                $"重复编号被拒绝={dupRejected}，提示=「{dupMsg}」，另一条目编号保持为空={smallAfterDup.Code == ""}");

            // ---------- 7. 持久化：重新打开数据库 ----------
            var reopened = new LibraryStore(tempDb);
            reopened.Initialize();
            var persisted = reopened.GetById(ingest.EntryId);
            bool persistOk = persisted != null && persisted.Code == updated.Code && persisted.Title == updated.Title
                && persisted.Actors.SequenceEqual(updated.Actors) && persisted.Categories.SequenceEqual(updated.Categories)
                && persisted.FilePath == updated.FilePath;
            report.AddCheck("重新打开数据库后元数据持久化", persistOk,
                persisted == null ? "未读到条目" : $"id={persisted.Id}，编号={persisted.Code}，标题={persisted.Title}，演员={persisted.Actors.Count}，类别={persisted.Categories.Count}");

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
            var wsFlow = NewLibraryWorkspace(flowUi);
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
                && afterUiSave.Actors.SequenceEqual(new[] { "演员甲", "演员丙", "演员乙" })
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
                    await Task.Delay(900);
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
#pragma warning disable CS0618 // Avalonia 11.3 仍支持 IDataObject；自测用它构造真实拖放事件数据
            if (storageFile != null)
            {
                var dragData = new DataObject();
                dragData.Set(DataFormats.Files, new IStorageItem[] { storageFile });
                var overArgs = new DragEventArgs(DragDrop.DragOverEvent, dragData, this, new Point(200, 200), KeyModifiers.None);
                RaiseEvent(overArgs);
                overCopy = overArgs.DragEffects == DragDropEffects.Copy;
                var dropArgs = new DragEventArgs(DragDrop.DropEvent, dragData, this, new Point(200, 200), KeyModifiers.None);
                RaiseEvent(dropArgs);
                dropRaised = true;
            }
#pragma warning restore CS0618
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

            // ---------- 9. 文件状态：在线 / 丢失 ----------
            File.Delete(smallB);
            int changedToMissing = reopened.RefreshFileStatuses();
            var missingEntry = reopened.GetById(smallIngest.EntryId)!;
            await File.WriteAllBytesAsync(smallB, new byte[8192]);
            int changedToOnline = reopened.RefreshFileStatuses();
            var onlineEntry = reopened.GetById(smallIngest.EntryId)!;
            bool statusOk = changedToMissing >= 1 && !missingEntry.IsOnline && missingEntry.StatusText == "丢失"
                && changedToOnline >= 1 && onlineEntry.IsOnline && onlineEntry.StatusText == "在线";
            report.AddCheck("文件状态标记在线/丢失并自动恢复", statusOk,
                $"删除文件后→{missingEntry.StatusText}（变更 {changedToMissing}），恢复文件后→{onlineEntry.StatusText}（变更 {changedToOnline}）");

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

            // ---------- 10c. 入库模块：探测失败 / 指纹失败 / 重复入库 ----------
            var intakeStore = new LibraryStore(Path.Combine(tempDir, "intake.db"));
            intakeStore.Initialize();
            string fakeFfprobe = Path.Combine(tempDir, "fake-ffprobe.exe");
            await File.WriteAllTextAsync(fakeFfprobe, "fake");
            string intakeFileA = Path.Combine(tempDir, "intake-a.mp4");
            await File.WriteAllBytesAsync(intakeFileA, Encoding.UTF8.GetBytes("intake-a-" + new string('x', 512)));

            var probeFailFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 1,
                    Stderr = "simulated probe failure",
                }),
            };
            var probeFailIntake = new LibraryIntake(intakeStore, fakeFfprobe, probeFailFake);
            var probeFailOutcome = await probeFailIntake.IngestAsync(new[] { intakeFileA });
            var probeFailItem = probeFailOutcome.Items.Count == 1 ? probeFailOutcome.Items[0] : null;
            bool probeFailOk = probeFailItem != null && probeFailItem.Ingested && probeFailItem.Created
                && probeFailItem.Entry != null && probeFailItem.Entry.Width == 0 && probeFailItem.Entry.VideoCodec == ""
                && probeFailItem.Error.Contains("探测失败")
                && probeFailOutcome.CreatedCount == 1 && probeFailOutcome.ExistingCount == 0
                && intakeStore.CountEntries() == 1;
            report.AddCheck("入库模块：探测失败仍入库并记录错误", probeFailOk,
                $"ingested={probeFailItem?.Ingested}，created={probeFailItem?.Created}，id={probeFailItem?.EntryId}，错误=「{probeFailItem?.Error}」，条目数={intakeStore.CountEntries()}");

            string lockedFile = Path.Combine(tempDir, "intake-locked.mp4");
            await File.WriteAllBytesAsync(lockedFile, Encoding.UTF8.GetBytes("intake-locked-" + new string('y', 512)));
            var okFake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = "{\"format\":{\"duration\":\"1.500000\"},\"streams\":[]}",
                }),
            };
            IngestOutcome lockedOutcome;
            using (var hold = new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                lockedOutcome = await new LibraryIntake(intakeStore, fakeFfprobe, okFake).IngestAsync(new[] { lockedFile });
            }
            var lockedItem = lockedOutcome.Items.Count == 1 ? lockedOutcome.Items[0] : null;
            bool lockedOk = lockedItem != null && !lockedItem.Ingested && lockedItem.Error.Length > 0
                && lockedOutcome.CreatedCount == 0 && lockedOutcome.ExistingCount == 0
                && intakeStore.CountEntries() == 1;
            report.AddCheck("入库模块：内容指纹计算失败不入库并报错", lockedOk,
                $"ingested={lockedItem?.Ingested}，错误=「{lockedItem?.Error}」，条目数保持={intakeStore.CountEntries()}");

            var dupOutcome = await new LibraryIntake(intakeStore, fakeFfprobe, okFake).IngestAsync(new[] { intakeFileA });
            var dupItem = dupOutcome.Items.Count == 1 ? dupOutcome.Items[0] : null;
            bool dupOk = dupItem != null && dupItem.Ingested && !dupItem.Created
                && probeFailItem != null && dupItem.EntryId == probeFailItem.EntryId
                && dupOutcome.ExistingCount == 1 && dupOutcome.CreatedCount == 0
                && intakeStore.CountEntries() == 1;
            report.AddCheck("入库模块：重复入库复用已有条目", dupOk,
                $"ingested={dupItem?.Ingested}，created={dupItem?.Created}，id={dupItem?.EntryId}（首次 {probeFailItem?.EntryId}），条目数={intakeStore.CountEntries()}");

            // ---------- 11. 系统默认播放器边界 ----------
            string launchedPath = "";
            string? openErr = SystemPlayer.Open(videoPath, p => launchedPath = p);
            string missingPath = Path.Combine(tempDir, "not-exist.mp4");
            bool notLaunched = false;
            string? missingErr = SystemPlayer.Open(missingPath, _ => notLaunched = true);
            bool sysOk = openErr == null
                && string.Equals(launchedPath, Path.GetFullPath(videoPath), StringComparison.OrdinalIgnoreCase)
                && missingErr != null && !notLaunched;
            report.AddCheck("系统默认播放器打开（Shell 边界）", sysOk,
                openErr == null
                    ? $"已调用 Shell 打开 {launchedPath}；缺失文件提示=「{missingErr}」且未触发启动={!notLaunched}"
                    : "打开失败：" + openErr);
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
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}
