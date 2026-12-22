using System.Diagnostics;
using System.Globalization;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Verification;
using ClipVault.ViewModels;
using ClipVault.Win.Views;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;

namespace ClipVault.Win;

/// <summary>
/// M1 媒体库端到端自测（窗口壳）：列表绑定/保存/重新探测、真实外部播放器进程、应用内打开、
/// 拖放落点处理器、播放器文件选择器、删除确认对话框与界面清理；无窗口核心检查见 LibraryCoreVerification。
/// </summary>
public sealed partial class MainWindow
{
    // 录入输入与界面保存后的期望值：同一份只读数组在本次 selftest 内复用（CA1861）。
    private static readonly string[] LibraryInputActors = ["演员甲", "演员乙", "演员甲", " "];
    private static readonly string[] LibraryInputDirectors = ["导演甲"];
    private static readonly string[] LibraryInputCategories = ["评测", "自测", "评测"];
    private static readonly string[] LibrarySavedActors = ["演员甲", "演员丙", "演员乙"];

    private async Task RunLibrarySelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = NewSelfTestReport(videoPath, "library");
        var total = Stopwatch.StartNew();
        int exitCode = 1;

        string tempDir = Path.Combine(AppServices.Layout.DataDir, $"selftest-library-{Guid.NewGuid():N}");
        string tempDb = Path.Combine(tempDir, "library.db");
        LibraryStore? testStore = null;
        bool restoredUi = false;

        try
        {
            Directory.CreateDirectory(tempDir);
            var selftestAssets = new AssetStore(Path.Combine(tempDir, "assets"));
            if (_tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffprobe.exe，无法运行媒体库自测");

            // ---------- 0. 无窗口核心检查（独立验证模块） ----------
            await new LibraryCoreVerification(_tools).RunAsync(videoPath, tempDir, report);

            // 窗口壳自备最小数据：界面绑定、保存、重新探测、外部播放器与删除确认
            testStore = new LibraryStore(tempDb, selftestAssets);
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
            var reopened = new LibraryStore(tempDb, selftestAssets);
            reopened.Initialize();

            // ---------- 8. 媒体库界面：列表、选中回填、保存、重新探测 ----------
            ShowLibraryView();
            LibraryView.Workspace.AttachStore(reopened);
            await LibraryView.Workspace.ReloadAsync();
            await LibraryView.Workspace.ReloadAsync(ingest.EntryId);
            var vm = LibraryView.Workspace.ViewModel;
            bool uiLoaded = PlayerRoot.Visibility != Visibility.Visible && LibraryRoot.Visibility == Visibility.Visible
                && vm.Entries.Count == 2
                && vm.SelectedEntry?.Id == ingest.EntryId
                && vm.EditDraft.GetText("Code") == "M1-UT-001"
                && vm.EditDraft.GetText("Title") == "ClipVault M1 元数据测试"
                && vm.IsOnline
                && vm.TechnicalSummary.Contains("3840×2160");
            bool libraryUiPlayerVisible = PlayerRoot.Visibility == Visibility.Visible;
            bool libraryUiLibraryVisible = LibraryRoot.Visibility == Visibility.Visible;
            int libraryUiEntryCount = vm.Entries.Count;
            string libraryUiSelectedTitle = vm.SelectedEntry?.TitleDisplay ?? "无";
            string libraryUiEditCode = vm.EditDraft.GetText("Code");
            string libraryUiEditTitle = vm.EditDraft.GetText("Title");
            string libraryUiTechnicalSummary = vm.TechnicalSummary;
            report.AddCheck("媒体库界面加载列表并回填编辑字段", uiLoaded,
                $"PlayerRoot.Visible={libraryUiPlayerVisible}，LibraryView.Visible={libraryUiLibraryVisible}，条目数={libraryUiEntryCount}，选中={libraryUiSelectedTitle}，编号框={libraryUiEditCode}，标题框={libraryUiEditTitle}，技术摘要={libraryUiTechnicalSummary}");

            bool libraryPickerCalled = false;
            var flowUi = new FakeLibraryWorkspaceUi
            {
                OnPickIngestFiles = () =>
                {
                    libraryPickerCalled = true;
                    return Task.FromResult<IReadOnlyList<string>>(new[] { videoPath });
                },
            };
            var wsFlow = new LibraryWorkspace(flowUi, _tools.FfprobePath, selftestAssets);
            wsFlow.AttachStore(reopened);
            await wsFlow.ReloadAsync();
            List<IngestResult> uiIngest = await wsFlow.PickAndIngestAsync();
            var flowVm = wsFlow.ViewModel;
            bool uiIngestOk = libraryPickerCalled && uiIngest.Count == 1 && !uiIngest[0].Created && uiIngest[0].EntryId == ingest.EntryId
                && flowVm.Entries.Count == 2 && flowVm.StatusText.Contains("已存在 1 条");
            int flowEntryCount = flowVm.Entries.Count;
            string flowStatusText = flowVm.StatusText;
            report.AddCheck("文件选择器入口：媒体库入库（已存在原片复用）", uiIngestOk,
                $"选择器被调用={libraryPickerCalled}，结果数={uiIngest.Count}，created={(uiIngest.Count > 0 ? uiIngest[0].Created.ToString() : "无")}，id={(uiIngest.Count > 0 ? uiIngest[0].EntryId : 0)}，条目数={flowEntryCount}，状态栏={flowStatusText}");
            await LibraryView.Workspace.ReloadAsync(ingest.EntryId);

            vm.EditDraft.SetText("Title", "界面保存的新标题");
            vm.EditDraft.SetText("Actors", "演员甲、演员丙；演员乙");
            bool savedUi = await LibraryView.Workspace.SaveSelectedMetadataAsync();
            var afterUiSave = reopened.GetById(ingest.EntryId)!;
            bool uiSaveOk = savedUi && afterUiSave.Title == "界面保存的新标题"
                && afterUiSave.Actors.SequenceEqual(LibrarySavedActors)
                && vm.SelectedEntry?.Title == "界面保存的新标题"
                && vm.StatusText.Contains("已保存");
            string saveStatusText = vm.StatusText;
            report.AddCheck("界面编辑并保存元数据", uiSaveOk,
                $"保存成功={savedUi}，标题={afterUiSave.Title}，演员=[{string.Join(",", afterUiSave.Actors)}]，状态栏={saveStatusText}");

            bool reprobed = await LibraryView.Workspace.ReprobeSelectedAsync();
            var afterReprobe = reopened.GetById(ingest.EntryId)!;
            bool reprobeOk = reprobed && afterReprobe.Width == probe.Video?.Width && afterReprobe.Height == probe.Video?.Height
                && afterReprobe.VideoCodec == probe.Video?.Codec && vm.StatusText.Contains("重新探测");
            string reprobeStatusText = vm.StatusText;
            report.AddCheck("界面重新探测原片并回填技术参数", reprobeOk,
                $"成功={reprobed}，{afterReprobe.Width}×{afterReprobe.Height}，{afterReprobe.VideoCodec}，状态栏={reprobeStatusText}");

            // ---------- 7b. 字段跳转范围页、面包屑与整页分页 ----------
            await LibraryView.Navigator.BrowseAsync();
            long catId = afterReprobe.CategoryIds[0];
            string catName = afterReprobe.Categories[0];
            await LibraryView.Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Category(catId, catName)));
            var scopedSnapshot = LibraryView.Navigator.Snapshot;
            int scopedCount = vm.Entries.Count;
            string scopedTitle = scopedSnapshot.Title;
            string scopedLabel = scopedSnapshot.Scope.Label;
            int crumbCount = scopedSnapshot.Breadcrumbs.Count;
            string lastCrumb = scopedSnapshot.Breadcrumbs[^1].Label;
            bool scopeOk = scopedSnapshot.Page == LibraryPage.Browse && scopedSnapshot.Scope.Kind == BrowseScopeKind.Category
                && scopedSnapshot.Scope.Id == catId && scopedCount == 1 && scopedTitle == scopedLabel
                && crumbCount == 3 && lastCrumb == scopedLabel && vm.Entries[0].Id == ingest.EntryId;
            report.AddCheck("字段跳转：类别链接进入该类别分页结果页与面包屑", scopeOk,
                $"页面={scopedSnapshot.Page}，范围={scopedLabel}，标题={scopedTitle}，条目数={scopedCount}，面包屑={crumbCount}（末级={lastCrumb}）");

            var crumbBack = scopedSnapshot.Breadcrumbs[1].Target;
            if (crumbBack is not null)
                await LibraryView.Navigator.GoToBreadcrumbAsync(crumbBack);
            var crumbSnapshot = LibraryView.Navigator.Snapshot;
            int afterCrumbCount = vm.Entries.Count;
            int afterCrumbCrumbs = crumbSnapshot.Breadcrumbs.Count;
            bool crumbOk = crumbBack != null && crumbSnapshot.Page == LibraryPage.Browse && crumbSnapshot.Scope.IsAll
                && crumbSnapshot.Title == "全部条目" && afterCrumbCount == 2 && afterCrumbCrumbs == 2;
            report.AddCheck("面包屑：回到上级全部条目并截断历史", crumbOk,
                $"页面={crumbSnapshot.Page}，标题={crumbSnapshot.Title}，范围全部={crumbSnapshot.Scope.IsAll}，条目数={afterCrumbCount}，面包屑={afterCrumbCrumbs}");

            LibraryView.Workspace.PageSize = 1;
            await LibraryView.Workspace.ReloadAsync();
            string page1Text = vm.PageInfoText;
            int page1Count = vm.Entries.Count;
            bool page1HasMore = vm.HasMore;
            long page1FirstId = page1Count > 0 ? vm.Entries[0].Id : 0;
            await LibraryView.Workspace.GoToPageAsync(1);
            string page2Text = vm.PageInfoText;
            int page2Count = vm.Entries.Count;
            bool page2HasPrev = vm.HasPrev;
            bool page2HasMore = vm.HasMore;
            long page2FirstId = page2Count > 0 ? vm.Entries[0].Id : 0;
            bool pagerOk = page1Count == 1 && page1HasMore && page1Text.StartsWith("第 1 / 2 页", StringComparison.Ordinal)
                && page2Count == 1 && page2HasPrev && !page2HasMore && page2Text.StartsWith("第 2 / 2 页", StringComparison.Ordinal)
                && page2FirstId != page1FirstId;
            report.AddCheck("整页分页：上一页/下一页与分页信息", pagerOk,
                $"第1页 {page1Count} 条（{page1Text}，HasMore={page1HasMore}）；第2页 {page2Count} 条（{page2Text}，HasPrev={page2HasPrev}，HasMore={page2HasMore}）；不同条目={page2FirstId != page1FirstId}");
            LibraryView.Workspace.PageSize = LibraryWorkspace.DefaultPageSize;
            await LibraryView.Navigator.BrowseAsync();
            await LibraryView.Workspace.ReloadAsync(ingest.EntryId);

            // ---------- 8a. 真实外部播放器进程启动（系统默认播放器） ----------
            await LibraryView.Workspace.ReloadAsync(ingest.EntryId);
            LastSystemPlayerProcess = null;
            _videoOpener.OpenEntryWithSystemPlayer(afterReprobe);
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
                            try
                            {
                                ext.Refresh();
                                return ext.HasExited;
                            }
                            catch
                            {
                                return true;
                            }
                        }, 4000);
                    }
                }
                catch (Exception ex)
                {
                    DiagLog.Write("external player cleanup failed: " + ex.Message);
                }
            }
            bool extExited = false;
            try
            {
                ext?.Refresh();
                extExited = ext == null || ext.HasExited;
            }
            catch
            {
                extExited = true;
            }
            bool externalOk = string.IsNullOrEmpty(vm.DetailMessage) && ext != null && extPid > 0
                && extName.Length > 0 && (extAlive || extExited) && extExited
                && vm.StatusText.Contains("已用系统默认播放器打开");
            report.Metrics["external_player_pid"] = extPid;
            report.Metrics["external_player_process"] = extName;
            report.Metrics["external_player_exe"] = extExe;
            report.Metrics["external_player_title"] = extTitle;
            report.Metrics["external_player_cleaned"] = extCleanupKilled && extExited;
            string externalStatusText = vm.StatusText;
            report.AddCheck("真实外部播放器进程启动（系统默认播放器）", externalOk,
                $"pid={extPid}，进程={extName}，可执行={extExe}，标题=「{extTitle}」，启动后存活={extAlive}，已清理退出={extExited}，状态栏={externalStatusText}");

            // ---------- 8b. 从媒体库打开条目进入应用内播放器 ----------
            long seqBeforePlayer = _source.FileLoadedSeq;
            await _videoOpener.OpenEntryInPlayerAsync(afterReprobe);
            bool playerLoaded = await WaitForFileLoadedAsync(seqBeforePlayer, 10000, videoPath);
            bool playerViewOk = playerLoaded && PlayerRoot.Visibility == Visibility.Visible && LibraryRoot.Visibility != Visibility.Visible
                && _player is { IsInitialized: true };
            bool playerEntryPlayerVisible = PlayerRoot.Visibility == Visibility.Visible;
            bool playerEntryLibraryVisible = LibraryRoot.Visibility == Visibility.Visible;
            bool? playerEntryMpvInitialized = _player?.IsInitialized;
            ShellPage playerPage = _nav.Page;
            Visibility playerPageEditPanelVisibility = EditPanel.Visibility, playerPageQualityVisibility = QualityPanel.Visibility;
            bool playerPageOk = playerPage == ShellPage.Player && playerPageEditPanelVisibility != Visibility.Visible
                && playerPageQualityVisibility == Visibility.Visible;
            report.AddCheck("从媒体库打开条目进入应用内播放器", playerViewOk,
                $"加载完成={playerLoaded}，PlayerRoot.Visible={playerEntryPlayerVisible}，LibraryView.Visible={playerEntryLibraryVisible}，mpv 初始化={playerEntryMpvInitialized}");
            report.AddCheck("应用内播放落到播放页（非剪辑台），画质档位在播放页可见", playerPageOk,
                $"页面={playerPage}，EditPanel.Visible={playerPageEditPanelVisibility}，QualityPanel.Visible={playerPageQualityVisibility}");

            // ---------- 8b2. 导航矩阵：媒体库/播放页/剪辑台显式跳转与来源页返回 ----------
            ShowLibraryView();
            ShellPage libraryPage = _nav.Page;
            Visibility libraryQualityVisibility = QualityPanel.Visibility;
            bool libQualityHidden = libraryQualityVisibility != Visibility.Visible;
            bool libraryClean = libraryPage == ShellPage.Library && libQualityHidden
                && PlayerRoot.Visibility != Visibility.Visible && LibraryRoot.Visibility == Visibility.Visible;
            LibraryView.Workspace.ViewModel.SetEditField("Rating", "4");
            string oldRatingText = LibraryView.Workspace.ViewModel.EditDraft.GetText("Rating");
            LibraryView.SimulateRatingClickForSelfTest(3 * 34 + 20); // 第 4 颗星右半 → 8 分
            string starRatingText = LibraryView.Workspace.ViewModel.EditDraft.GetText("Rating");
            LibraryView.SimulateRatingClickForSelfTest(3 * 34 + 20); // 再点同一位置清空
            string clearedRatingText = LibraryView.Workspace.ViewModel.EditDraft.GetText("Rating");
            bool starsOk = oldRatingText == "4" && starRatingText == "8" && clearedRatingText == "";
            LibraryView.Workspace.ViewModel.SetEditField("Rating", "");
            bool hasActivityList = LibraryView.HasNamedControl("ActivityList"), hasRecentEntries = LibraryView.HasNamedControl("RecentEntriesList");
            bool hasFavoriteCheck = LibraryView.HasNamedControl("FavoriteCheck"), hasRatingBox = LibraryView.HasNamedControl("RatingBox");
            bool hasRatingStars = LibraryView.HasNamedControl("RatingStars");
            bool homeClean = !hasActivityList && hasRecentEntries;
            bool favoriteRemovedInUi = !hasFavoriteCheck && !hasRatingBox && hasRatingStars;
            report.AddCheck("媒体库页面：画质档位隐藏、主页无最近活动、收藏移除、评分星星可点可清空",
                libQualityHidden && libraryClean && starsOk && homeClean && favoriteRemovedInUi,
                $"QualityPanel.Visible={libraryQualityVisibility}，页面={libraryPage}，评分旧值=「{oldRatingText}」点星后=「{starRatingText}」再点清空=「{clearedRatingText}」，" +
                $"ActivityList存在={hasActivityList}，RecentEntries存在={hasRecentEntries}，" +
                $"FavoriteCheck存在={hasFavoriteCheck}，RatingBox存在={hasRatingBox}，RatingStars存在={hasRatingStars}");

            // ---------- 8b3. 新建条目页与详情页共用同一份元数据表单 ----------
            int metadataFieldCount = EntryMetadataDraft.Fields.Count;
            int formFieldCount = LibraryView.MetadataFormFieldCount;
            report.AddCheck("新建条目页与详情页共用同一份元数据表单（全部字段可填）",
                formFieldCount == metadataFieldCount,
                $"字段表={metadataFieldCount}，表单接线={formFieldCount}");

            // ---------- 8b2. 媒体库为根：播放选中/返回媒体库/剪辑当前视频/编辑布局 ----------
            await _videoOpener.PlaySelectedEntryAsync(afterReprobe);
            await WaitUntilAsync(() => _nav.Page == ShellPage.Player && _player is { IsInitialized: true, IsPaused: false }, 5000, 30);
            ShellPage playSamePage = _nav.Page;
            Visibility playSameBack = BackToLibraryButton.Visibility, playSameEditBtn = EditCurrentVideoButton.Visibility;
            Visibility playSameQuality = QualityPanel.Visibility;
            bool sameEntryResume = playSamePage == ShellPage.Player && PlayerRoot.Visibility == Visibility.Visible
                && LibraryRoot.Visibility != Visibility.Visible && playSameBack == Visibility.Visible
                && playSameEditBtn == Visibility.Visible && playSameQuality == Visibility.Visible
                && _player is { IsPaused: false };
            // 证据要能定位失败字段：之前只打印了四个控件可见性，PlayerRoot/LibraryRoot/暂停态缺失，
            // 失败时只能看到「播放中=False」却不知道是哪一项挂的。
            var (playSamePlayerRoot, playSameLibraryRoot, playSamePaused) = (
                PlayerRoot.Visibility, LibraryRoot.Visibility, _player?.IsPaused);
            OnBackToLibraryClick(this, new RoutedEventArgs());
            ShellPage backLibPage = _nav.Page;
            Visibility backLibPlayer = PlayerRoot.Visibility, backLibQuality = QualityPanel.Visibility;
            bool backToLibraryOk = backLibPage == ShellPage.Library && backLibPlayer != Visibility.Visible
                && LibraryRoot.Visibility == Visibility.Visible && backLibQuality != Visibility.Visible
                && _player is { IsPaused: true };
            report.AddCheck("媒体库「播放选中」同条目回播放页继续播放；返回媒体库暂停并保存进度、隐藏画质档位",
                sameEntryResume && backToLibraryOk,
                $"同条目播放：页面={playSamePage}，BackToLibrary={playSameBack}，EditCurrentVideo={playSameEditBtn}，QualityPanel={playSameQuality}，" +
                $"PlayerRoot={playSamePlayerRoot}，LibraryRoot={playSameLibraryRoot}，IsPaused={playSamePaused}，播放中={sameEntryResume}；" +
                $"返回媒体库：页面={backLibPage}，PlayerRoot={backLibPlayer}，QualityPanel={backLibQuality}，已暂停={backToLibraryOk}");

            await OpenEntryInEditorAsync(afterReprobe);
            await WaitUntilAsync(() => _edit.IsEditing, 8000, 30);
            ShellPage editLibPage = _nav.Page;
            Visibility editLibBack = BackToLibraryButton.Visibility, editLibQuality = QualityPanel.Visibility;
            double editLibHeight = Timeline.Height;
            bool editFromLibraryOk = editLibPage == ShellPage.Edit && editLibBack != Visibility.Visible
                && editLibQuality == Visibility.Visible && editLibHeight == 110;
            ExitEditMode();
            ShellPage exitLibPage = _nav.Page;
            bool exitToLibraryOk = !_edit.IsEditing && exitLibPage == ShellPage.Library && PlayerRoot.Visibility != Visibility.Visible;
            report.AddCheck("媒体库「剪辑选中」进剪辑台（返回按钮隐藏、画质可见），退出回媒体库",
                editFromLibraryOk && exitToLibraryOk,
                $"进入剪辑：页面={editLibPage}，BackToLibrary={editLibBack}，QualityPanel={editLibQuality}，Timeline.Height={editLibHeight}；退出后页面={exitLibPage}");

            await _videoOpener.PlaySelectedEntryAsync(afterReprobe);
            OnEditCurrentVideoClick(this, new RoutedEventArgs());
            await WaitUntilAsync(() => _edit.IsEditing, 8000, 30);
            ShellPage editFromPlayerPage = _nav.Page, editOrigin = _nav.EditReturnPage;
            Visibility editPlayerQuality = QualityPanel.Visibility;
            bool editFromPlayerOk = editFromPlayerPage == ShellPage.Edit && editOrigin == ShellPage.Player
                && editPlayerQuality == Visibility.Visible;
            ExitEditMode();
            ShellPage exitPlayerPage = _nav.Page;
            Visibility exitPlayerPanel = EditPanel.Visibility;
            bool exitToPlayerOk = !_edit.IsEditing && exitPlayerPage == ShellPage.Player && exitPlayerPanel != Visibility.Visible;
            report.AddCheck("播放页「剪辑当前视频」进剪辑台，退出回播放页",
                editFromPlayerOk && exitToPlayerOk,
                $"进入剪辑：页面={editFromPlayerPage}，来源页={editOrigin}，QualityPanel={editPlayerQuality}；退出后页面={exitPlayerPage}，EditPanel={exitPlayerPanel}");

            ShowLibraryView();
            await LibraryView.Workspace.ReloadAsync(afterReprobe.Id);
            await LibraryView.Navigator.GoAsync(LibraryNavTarget.Entry(afterReprobe.Id));
            await LibraryView.Navigator.SetEditingAsync(true);
            await WaitUntilAsync(() => LibraryView.EntryEditHeaderVisibleInEdit, 3000, 20);
            bool editHeaderOk = LibraryView.EntryEditHeaderVisibleInEdit;
            double editScrollOffset = LibraryView.DetailEditScrollOffset;
            string editHeaderSummary = LibraryView.Workspace.ViewModel.SelectedEntry?.TitleDisplay ?? "";
            bool detailEditLayoutOk = editHeaderOk && Math.Abs(editScrollOffset) < 0.5 && editHeaderSummary.Length > 0;
            await LibraryView.Navigator.SetEditingAsync(false);
            report.AddCheck("编辑模式：固定标题栏含保存/取消，进入编辑滚动复位到顶部",
                detailEditLayoutOk,
                $"标题栏可见={editHeaderOk}，滚动偏移={editScrollOffset:0.0}，摘要=「{editHeaderSummary}」");
            ShowLibraryView();

            // ---------- 8c. 窗口拖放：AllowDrop + 落点处理器 ----------
            ShowLibraryView();
            long seqBeforeDrop = _source.FileLoadedSeq;
            bool overCopy = Root.AllowDrop;
            await _videoOpener.HandleDroppedPathsAsync(new[] { videoPath });
            bool dropLoaded = await WaitForFileLoadedAsync(seqBeforeDrop, 10000, videoPath);
            bool dropOk = overCopy && dropLoaded && PlayerRoot.Visibility == Visibility.Visible && LibraryRoot.Visibility != Visibility.Visible;
            bool dropPlayerVisible = PlayerRoot.Visibility == Visibility.Visible;
            bool dropLibraryVisible = LibraryRoot.Visibility == Visibility.Visible;
            report.AddCheck("窗口拖放视频：DragOver 接受并加载到播放器", dropOk,
                $"AllowDrop={overCopy}（WinUI 无法进程内构造 DragEventArgs，经 OnDrop 同一落点处理器验证），Drop 后加载完成={dropLoaded}，PlayerRoot.Visible={dropPlayerVisible}，LibraryView.Visible={dropLibraryVisible}");

            // ---------- 8d. 播放器「打开视频」文件选择器路径 ----------
            long seqBeforePick = _source.FileLoadedSeq;
            bool playerPickerCalled = false;
            PlayerFilePickerOverride = () =>
            {
                playerPickerCalled = true;
                return Task.FromResult<string?>(videoPath);
            };
            try { await _videoOpener.PickAndOpenAsync(); }
            finally { PlayerFilePickerOverride = null; }
            bool pickLoaded = await WaitForFileLoadedAsync(seqBeforePick, 10000, videoPath);
            bool pickOk = playerPickerCalled && pickLoaded && PlayerRoot.Visibility == Visibility.Visible;
            bool pickPlayerVisible = PlayerRoot.Visibility == Visibility.Visible;
            report.AddCheck("文件选择器入口：播放器打开视频", pickOk,
                $"选择器被调用={playerPickerCalled}，加载完成={pickLoaded}，PlayerRoot.Visible={pickPlayerVisible}");

            ShowLibraryView();
            await LibraryView.Workspace.ReloadAsync(ingest.EntryId);

            // ---------- 10a. 删除确认对话框：取消保留条目 ----------
            ShowLibraryView();
            await LibraryView.Workspace.ReloadAsync(smallIngest.EntryId);
            string dialogMessage = "", dialogConfirmLabel = "";
            ConfirmDialog.OpenedHook = d =>
            {
                dialogMessage = d.Message;
                dialogConfirmLabel = d.ConfirmLabel;
                d.ClickCancel();
            };
            bool cancelDeleted;
            try { cancelDeleted = await LibraryView.Workspace.RequestDeleteSelectedAsync(); }
            finally { ConfirmDialog.OpenedHook = null; }
            bool cancelOk = !cancelDeleted && reopened.GetById(smallIngest.EntryId) != null
                && dialogMessage.Contains("确定删除条目") && dialogConfirmLabel == "删除";
            report.AddCheck("删除确认对话框：取消保留条目", cancelOk,
                $"对话框文案=「{dialogMessage}」，确认按钮=「{dialogConfirmLabel}」，返回={cancelDeleted}，条目仍存在={reopened.GetById(smallIngest.EntryId) != null}");

            // ---------- 10b. 删除确认对话框：确认后删除并级联清理 ----------
            await LibraryView.Workspace.ReloadAsync(ingest.EntryId);
            string confirmMessage = "";
            ConfirmDialog.OpenedHook = d =>
            {
                confirmMessage = d.Message;
                d.ClickConfirm();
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
            bool deleteOk = deletedUi && confirmMessage.Contains("界面保存的新标题") && entriesLeft == 1 && peopleLeft == 0 && catsLeft == 2
                && linksLeft == 0 && ftsLeft == 1 && videoStillExists;
            report.AddCheck("删除确认对话框：确认删除并级联清理（保留原片）", deleteOk,
                $"对话框文案=「{confirmMessage}」，确认删除={deletedUi}；剩余条目={entriesLeft}，people={peopleLeft}，categories={catsLeft}（类别目录保留），关联={linksLeft}，FTS行={ftsLeft}，原片仍在={videoStillExists}");

            reopened.Delete(smallIngest.EntryId);
            bool allGone = reopened.CountEntries() == 0
                && Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entries_fts") == 0
                && Scalar(reopened.DbPath, "SELECT COUNT(*) FROM people") == 0;
            report.Metrics["final_entry_count"] = reopened.CountEntries();
            report.AddCheck("清空后无残留条目/FTS/人员", allGone,
                $"条目={reopened.CountEntries()}，FTS={Scalar(reopened.DbPath, "SELECT COUNT(*) FROM entries_fts")}，people={Scalar(reopened.DbPath, "SELECT COUNT(*) FROM people")}");

            // ---------- 11. 切换条目后播放：点「播放选中」载入新条目而不是保留上次视频 ----------
            string hevcPath = Path.Combine(Path.GetDirectoryName(videoPath)!, "clip_4k_hevc10.mp4");
            if (!File.Exists(hevcPath)) throw new InvalidOperationException("缺少切换条目测试视频：" + hevcPath);
            var probeA = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            string fpA = await Task.Run(() => Fingerprint.ComputeQuick(videoPath));
            var entryA = reopened.Ingest(videoPath, probeA, fpA);
            var metaA = EntryMetadata.FromEntry(reopened.GetById(entryA.EntryId)!);
            metaA.Actors = ["响应式演员"];
            metaA.Categories = ["响应式类别"];
            reopened.UpdateMetadata(entryA.EntryId, metaA);
            var probeB = await MediaProbe.ProbeAsync(_tools.FfprobePath, hevcPath);
            string fpB = await Task.Run(() => Fingerprint.ComputeQuick(hevcPath));
            var entryB = reopened.Ingest(hevcPath, probeB, fpB);
            await LibraryView.Workspace.ReloadAsync();
            ShowLibraryView();
            await LibraryView.Workspace.ReloadAsync(entryB.EntryId);
            long seqB = _source.FileLoadedSeq;
            await _videoOpener.PlaySelectedEntryAsync(reopened.GetById(entryB.EntryId)!);
            bool loadedB = await WaitForFileLoadedAsync(seqB, 15000, hevcPath);
            OnBackToLibraryClick(this, new RoutedEventArgs());
            await LibraryView.Workspace.ReloadAsync(entryA.EntryId);
            long seqA = _source.FileLoadedSeq;
            await _videoOpener.PlaySelectedEntryAsync(reopened.GetById(entryA.EntryId)!);
            bool loadedA = await WaitForFileLoadedAsync(seqA, 15000, videoPath);
            string switchedSource = _source.OriginalPath ?? "";
            ShellPage switchedPage = _nav.Page;
            bool switchedOk = loadedA && loadedB && PathEquals(switchedSource, videoPath)
                && _player is not null && PathEquals(_player.CurrentPath, videoPath) && switchedPage == ShellPage.Player;
            report.AddCheck("切换条目后「播放选中」载入新条目（不保留上次视频）",
                switchedOk,
                $"先播放={loadedB}（{Path.GetFileName(hevcPath)}），切换条目后加载={loadedA}，播放源=「{switchedSource}」，期望=「{videoPath}」，页面={switchedPage}");
            ShowLibraryView();

            // ---------- 12. 响应式最大宽度：960/1280 撑满可用宽度，1920 到达上限后居中 ----------
            await LibraryView.Workspace.ReloadAsync();
            await LibraryView.Navigator.HomeAsync();
            var originalSize = AppWindow.Size;
            double uiScale = ClipVault.Win.Native.Win32.GetDpiForWindow(_mainHwnd) / 96.0;
            if (uiScale <= 0) uiScale = 1.0;
            var fillRatios = new List<string>();
            bool fillOk = true, playbackBarOk = false;
            string playbackBarDetail = "未测量";
            var entryForLayout = reopened.GetById(entryA.EntryId)!;
            foreach (var (rw, rh) in new[] { (960, 600), (1280, 800), (1920, 1080) })
            {
                AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Round(rw * uiScale), (int)Math.Round(rh * uiScale)));
                await WaitUntilAsync(() => Math.Abs(LibraryView.ActualWidth - rw) < 100, 3000, 20);
                double libW = LibraryView.ActualWidth;
                double margin = libW < 1080 ? 12 : libW >= 1440 ? 24 : 20;
                double codeAvail = Math.Max(0, libW - margin * 2);
                double Expected(double vp, double maxW) => Math.Min(Math.Max(0, vp - margin * 2), maxW);

                await LibraryView.Navigator.HomeAsync();
                await WaitUntilAsync(() => Math.Abs(LibraryView.HomeContentWidth - Math.Min(Math.Max(0, LibraryView.HomeViewportWidth - margin * 2), 1600)) <= 2
                    && LibraryView.HomeCenterError < 2, 3000, 20);
                double homeW = LibraryView.HomeContentWidth, homeVp = LibraryView.HomeViewportWidth;
                double homeExp = Expected(homeVp, 1600), homeErr = LibraryView.HomeCenterError;
                int statCols = LibraryView.HomeStatColumns, filterCols = LibraryView.FilterFieldColumns;

                await LibraryView.Navigator.GoAsync(LibraryNavTarget.Entry(entryA.EntryId));
                await WaitUntilAsync(() => Math.Abs(LibraryView.DetailContentWidth - Math.Min(Math.Max(0, LibraryView.DetailViewportWidth - margin * 2), 1440)) <= 2
                    && LibraryView.DetailCenterError < 2, 3000, 20);
                double detailW = LibraryView.DetailContentWidth, detailVp = LibraryView.DetailViewportWidth;
                double detailExp = Expected(detailVp, 1440), detailErr = LibraryView.DetailCenterError;
                int cardCols = LibraryView.EntryViewCardColumns;

                double personW = 0, personVp = 0, personErr = 0;
                if (entryForLayout.ActorIds.Count > 0)
                {
                    await LibraryView.Navigator.GoAsync(LibraryNavTarget.Person(entryForLayout.ActorIds[0]));
                    await WaitUntilAsync(() => Math.Abs(LibraryView.PersonContentWidth - Math.Min(Math.Max(0, LibraryView.PersonViewportWidth - margin * 2), 1280)) <= 2
                        && LibraryView.PersonCenterError < 2, 3000, 20);
                    personW = LibraryView.PersonContentWidth;
                    personVp = LibraryView.PersonViewportWidth;
                    personErr = LibraryView.PersonCenterError;
                }
                double personExp = personVp > 0 ? Expected(personVp, 1280) : 0;

                double entityW = 0, entityVp = 0, entityErr = 0;
                if (entryForLayout.CategoryIds.Count > 0)
                {
                    await LibraryView.Navigator.GoAsync(LibraryNavTarget.Entity(LibraryStore.EntityCategory, entryForLayout.CategoryIds[0]));
                    await WaitUntilAsync(() => Math.Abs(LibraryView.EntityContentWidth - Math.Min(Math.Max(0, LibraryView.EntityViewportWidth - margin * 2), 1280)) <= 2
                        && LibraryView.EntityCenterError < 2, 3000, 20);
                    entityW = LibraryView.EntityContentWidth;
                    entityVp = LibraryView.EntityViewportWidth;
                    entityErr = LibraryView.EntityCenterError;
                }
                double entityExp = entityVp > 0 ? Expected(entityVp, 1280) : 0;

                int expStats = Math.Min(codeAvail, 1600) < 1000 ? 2 : 5;
                int expFilter = Math.Min(codeAvail, 1600) < 1000 ? 2 : 5;
                int expCards = Math.Min(codeAvail, 1440) < 1000 ? 1 : Math.Min(codeAvail, 1440) >= 1400 ? 3 : 2;
                int expWorks = Math.Min(codeAvail, 1280) < 1000 ? 1 : 2;
                bool homeOk = Math.Abs(homeW - homeExp) <= 2 && homeErr < 2;
                bool detailOk = Math.Abs(detailW - detailExp) <= 2 && detailErr < 2;
                bool personOk = personVp <= 0 || (Math.Abs(personW - personExp) <= 2 && personErr < 2);
                bool entityOk = entityVp <= 0 || (Math.Abs(entityW - entityExp) <= 2 && entityErr < 2);
                bool colsOk = statCols == expStats && filterCols == expFilter && cardCols == expCards
                    && (personVp <= 0 || LibraryView.PersonWorksColumns == expWorks);
                bool sizeOk = libW <= rw + 20 && homeOk && detailOk && personOk && entityOk && colsOk;
                fillOk &= sizeOk;
                fillRatios.Add($"{rw}: 视口={libW:0} 主页={homeW:0}/{homeExp:0}(偏差{homeErr:0.0}) 详情={detailW:0}/{detailExp:0}(偏差{detailErr:0.0}) " +
                    $"人员={personW:0}/{personExp:0}(偏差{personErr:0.0}) 实体={entityW:0}/{entityExp:0}(偏差{entityErr:0.0}) 列={statCols}/{filterCols}/{cardCols}");

                if (rw == 1920)
                {
                    ShowPlayerView();
                    await WaitUntilAsync(() =>
                    {
                        double expectedBar = Math.Min(Math.Max(0, PlaybackBar.ActualWidth - PlaybackBar.Padding.Left - PlaybackBar.Padding.Right), 1600);
                        return PlaybackBar.ActualWidth > 0 && expectedBar >= 1600
                            && Math.Abs(PlaybackBarContent.ActualWidth - expectedBar) <= 2;
                    }, 3000, 20);
                    double barW = PlaybackBarContent.ActualWidth;
                    double barLeft = PlaybackBarContent.TransformToVisual(PlaybackBar).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
                    double barRight = PlaybackBar.ActualWidth - barLeft - barW;
                    playbackBarOk = Math.Abs(barW - 1600) <= 2 && Math.Abs(barLeft - barRight) <= 2;
                    playbackBarDetail = $"播放条内容宽度={barW:0}（期望 1600），左距={barLeft:0.0}，右距={barRight:0.0}";
                    ShowLibraryView();
                }
            }
            double restoreScale = ClipVault.Win.Native.Win32.GetDpiForWindow(_mainHwnd) / 96.0;
            if (restoreScale <= 0) restoreScale = 1.0;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(
                (int)Math.Round(originalSize.Width / uiScale * restoreScale), (int)Math.Round(originalSize.Height / uiScale * restoreScale)));
            await WaitUntilAsync(() => Math.Abs(LibraryView.ActualWidth - 1200) < 200, 2000, 20);
            ShowLibraryView();
            bool noHScroll = LibraryView.PageHorizontalScrollDisabled;
            report.AddCheck("响应式最大宽度与居中：960/1280 撑满可用宽度，1920 主页 1600 / 详情 1440 / 人员实体 1280 居中", fillOk, string.Join("；", fillRatios));
            report.AddCheck("播放条内容最大宽度 1600 并在宽屏居中", playbackBarOk, playbackBarDetail);
            report.AddCheck("库页面横向滚动条全部禁用（预览图/人员照片自动换行面板）", noHScroll, $"横向滚动均为 Disabled={noHScroll}");

            // ---------- 8b4. 新建条目页：填写元数据后创建并进入详情查看态 ----------
            LibraryView.Workspace.ViewModel.EditDraft.Load(LibraryView.Workspace.ViewModel.SelectedEntry);
            await LibraryView.Navigator.GoAsync(LibraryNavTarget.Create);
            var createVm = LibraryView.Workspace.ViewModel;
            bool createPageOk = LibraryView.Navigator.CurrentPage == LibraryPage.EntryCreate
                && LibraryView.Navigator.Snapshot.IsCreating
                && LibraryView.Workspace.IsCreatingEntry
                && createVm.EditDraft.GetText("Title") == "";
            createVm.SetEditField("Code", "NEW-UI-001");
            createVm.SetEditField("Title", "界面新建条目");
            createVm.SetEditField("Rating", "7");
            createVm.SetEditField("Series", "界面系列");
            createVm.SetEditField("Actors", "演员丁");
            createVm.SetEditFlag("Watched", true);
            bool savedNew = await LibraryView.Navigator.SaveEntryMetadataAsync();
            var newEntry = LibraryView.Workspace.ViewModel.SelectedEntry;
            bool createOk = createPageOk && savedNew
                && LibraryView.Navigator.CurrentPage == LibraryPage.EntryDetail
                && !LibraryView.Navigator.Snapshot.IsEditing
                && newEntry is { } createdEntry
                && createdEntry.Code == "NEW-UI-001" && createdEntry.Title == "界面新建条目"
                && createdEntry.Rating == 7 && createdEntry.SeriesName == "界面系列" && createdEntry.Watched
                && createdEntry.Actors.Contains("演员丁")
                && reopened.GetById(createdEntry.Id) != null;
            LibraryPage createPageAfter = LibraryView.Navigator.CurrentPage;
            bool createEditingAfter = LibraryView.Navigator.Snapshot.IsEditing;
            report.AddCheck("新建条目页：填写元数据后创建条目并进入详情查看态", createOk,
                $"进入新建页={createPageOk}，保存={savedNew}，页面={createPageAfter}，编辑中={createEditingAfter}，" +
                $"编号=「{newEntry?.Code}」，标题=「{newEntry?.Title}」，评分={newEntry?.Rating}，系列=「{newEntry?.SeriesName}」，" +
                $"已看过={newEntry?.Watched}，演员=「{string.Join('、', newEntry?.Actors ?? [])}」");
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
                LibraryView.Workspace.AttachStore(AppServices.Library);
                await LibraryView.Workspace.ReloadAsync();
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
                File.WriteAllText(reportPath, json, new System.Text.UTF8Encoding(false));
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

        ShutdownSelfTest(exitCode == 0);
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
