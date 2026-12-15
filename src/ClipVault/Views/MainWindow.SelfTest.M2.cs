using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ClipVault.Library;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Views;

/// <summary>
/// M2 自测：多条件搜索筛选（FTS5 + LIKE 兜底、关联/时长/分辨率/编码/状态、分页）与
/// 文件追踪/重定位（大小预筛 + 内容指纹比对、历史目录/指定目录、界面筛选与重定位入口）。
/// 使用独立临时数据库与临时目录，不污染正式媒体库。
/// </summary>
public partial class MainWindow
{
    private async Task RunM2SelfTestAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "m2";
        var total = Stopwatch.StartNew();
        var desktop = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        int exitCode = 1;

        string tempDir = Path.Combine(AppPaths.DataDir, $"selftest-m2-{Guid.NewGuid():N}");
        string tempDb = Path.Combine(tempDir, "m2.db");
        string videosDir = Path.Combine(tempDir, "videos");
        string relocOldDir = Path.Combine(tempDir, "reloc-old");
        string relocHistory = Path.Combine(tempDir, "reloc-history");
        string relocNewDir = Path.Combine(tempDir, "reloc-new");
        string relocWrongDir = Path.Combine(tempDir, "reloc-wrong");
        LibraryStore? store = null;

        try
        {
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(videosDir);
            Directory.CreateDirectory(relocOldDir);
            Directory.CreateDirectory(relocHistory);
            Directory.CreateDirectory(relocNewDir);
            Directory.CreateDirectory(relocWrongDir);
            if (_tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffprobe.exe，无法运行 M2 自测");

            store = new LibraryStore(tempDb);
            store.Initialize();

            // ---------- 准备测试条目 ----------
            async Task<LibraryEntry> CreateEntryAsync(string filePath, int size, int seed, MediaInfo info,
                string code, string title, string actors, string directors, string categories)
            {
                byte[] bytes = MakeBytes(size, seed);
                await File.WriteAllBytesAsync(filePath, bytes);
                info.Size = bytes.Length;
                string fp = await Task.Run(() => Fingerprint.ComputeQuick(filePath));
                var r = store!.Ingest(filePath, info, fp);
                store.UpdateMetadata(r.EntryId, code, title,
                    LibraryStore.ParseNameList(actors), LibraryStore.ParseNameList(directors), LibraryStore.ParseNameList(categories));
                return store.GetById(r.EntryId)!;
            }

            var probeA = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            string fpA = await Task.Run(() => Fingerprint.ComputeQuick(videoPath));
            var ingestA = store.Ingest(videoPath, probeA, fpA);
            store.UpdateMetadata(ingestA.EntryId, "A-4K-001", "Alpha 4K 测试片",
                LibraryStore.ParseNameList("演员甲、演员乙"),
                LibraryStore.ParseNameList("导演甲"),
                LibraryStore.ParseNameList("测试、4K"));
            var entryA = store.GetById(ingestA.EntryId)!;

            var bInfo = FakeMediaInfo(300, 1920, 1080, "hevc", "Main 10", "yuv420p10le", "", 0, 0, 8_000_000);
            var entryB = await CreateEntryAsync(Path.Combine(videosDir, "b.mp4"), 16000, 1, bInfo,
                "B-1080-002", "Bravo 1080 HEVC", "演员乙、演员丙", "导演乙", "测试、1080p");

            var cInfo = FakeMediaInfo(60, 1280, 720, "h264", "High", "yuv420p", "aac", 48000, 2, 4_000_000);
            var entryC = await CreateEntryAsync(Path.Combine(videosDir, "c.mp4"), 18000, 2, cInfo,
                "C-720-003", "Charlie 720 H264", "演员甲", "导演甲", "自测、720p");

            var dInfo = FakeMediaInfo(30, 854, 480, "av1", "Main", "yuv420p", "opus", 48000, 2, 1_500_000);
            var entryD = await CreateEntryAsync(Path.Combine(videosDir, "d.mp4"), 19000, 3, dInfo,
                "D-SD-004", "Delta 低清 AV1", "演员丁", "导演丙", "自测、SD");

            long aId = entryA.Id, bId = entryB.Id, cId = entryC.Id, dId = entryD.Id;

            File.Delete(Path.Combine(videosDir, "d.mp4"));
            store.RefreshFileStatuses();
            long totalAll = store.CountEntries();
            bool seedOk = totalAll == 4 && entryA.Actors.SequenceEqual(new[] { "演员甲", "演员乙" })
                && entryC.Categories.SequenceEqual(new[] { "自测", "720p" })
                && store.GetById(dId)!.IsOnline == false;
            report.AddCheck("M2 搜索测试数据入库（4 条条目 + 元数据，1 条丢失）", seedOk,
                $"条目总数={totalAll}，A={entryA.Code}({entryA.Actors.Count} 演员)，C 类别=[{string.Join(",", entryC.Categories)}]，D 文件状态={store.GetById(dId)!.StatusText}");

            string Codes(SearchResult r) => string.Join(",", r.Entries.OrderBy(e => e.Code).Select(e => e.Code));

            // ---------- 1. 关键词 FTS5 搜索 ----------
            var sAlpha = store.Search(new EntryQuery { Keyword = "Alpha" });
            bool alphaOk = sAlpha.TotalCount == 1 && sAlpha.Entries[0].Id == aId;
            report.AddCheck("关键词搜索（FTS5：Alpha）", alphaOk, $"命中 {sAlpha.TotalCount} 条：{Codes(sAlpha)}");

            // ---------- 2. 中文子串搜索（LIKE 兜底） ----------
            var sCn = store.Search(new EntryQuery { Keyword = "试片" });
            bool cnOk = sCn.TotalCount == 1 && sCn.Entries[0].Id == aId;
            var sPersonKeyword = store.Search(new EntryQuery { Keyword = "演员丁" });
            bool cnOk2 = sPersonKeyword.TotalCount == 1 && sPersonKeyword.Entries[0].Id == dId;
            report.AddCheck("中文关键词搜索（标题子串 + 人员名）", cnOk && cnOk2,
                $"「试片」命中：{Codes(sCn)}；「演员丁」命中：{Codes(sPersonKeyword)}");

            // ---------- 3. 演员筛选 ----------
            var sActor = store.Search(new EntryQuery { Actor = "演员乙" });
            bool actorOk = sActor.TotalCount == 2 && sActor.Entries.Select(e => e.Id).OrderBy(x => x).SequenceEqual(new[] { aId, bId }.OrderBy(x => x));
            report.AddCheck("按演员筛选", actorOk, $"演员乙 → {Codes(sActor)}");

            // ---------- 4. 导演筛选 ----------
            var sDirector = store.Search(new EntryQuery { Director = "导演甲" });
            bool dirOk = sDirector.TotalCount == 2 && sDirector.Entries.Any(e => e.Id == aId) && sDirector.Entries.Any(e => e.Id == cId);
            report.AddCheck("按导演筛选", dirOk, $"导演甲 → {Codes(sDirector)}");

            // ---------- 5. 类别筛选 ----------
            var sCat1 = store.Search(new EntryQuery { Category = "测试" });
            var sCat2 = store.Search(new EntryQuery { Category = "720p" });
            bool catOk = sCat1.TotalCount == 2 && sCat1.Entries.Any(e => e.Id == aId) && sCat1.Entries.Any(e => e.Id == bId)
                && sCat2.TotalCount == 1 && sCat2.Entries[0].Id == cId;
            report.AddCheck("按类别筛选", catOk, $"测试 → {Codes(sCat1)}；720p → {Codes(sCat2)}");

            // ---------- 6. 编号筛选 ----------
            var sCode = store.Search(new EntryQuery { Code = "002" });
            bool codeOk = sCode.TotalCount == 1 && sCode.Entries[0].Id == bId;
            report.AddCheck("按编号筛选", codeOk, $"编号包含 002 → {Codes(sCode)}");

            // ---------- 7. 时长区间筛选 ----------
            var sDur = store.Search(new EntryQuery { MinDuration = 50, MaxDuration = 100 });
            var sDurMax = store.Search(new EntryQuery { MaxDuration = 20 });
            bool durOk = sDur.TotalCount == 1 && sDur.Entries[0].Id == cId
                && sDurMax.TotalCount == 1 && sDurMax.Entries[0].Id == aId;
            report.AddCheck("按时长区间筛选", durOk, $"50–100s → {Codes(sDur)}；≤20s → {Codes(sDurMax)}");

            // ---------- 8. 分辨率筛选 ----------
            var s4k = store.Search(new EntryQuery { Resolution = "4k" });
            var s1080 = store.Search(new EntryQuery { Resolution = "1080p" });
            var sSd = store.Search(new EntryQuery { Resolution = "sd" });
            bool resOk = s4k.TotalCount == 1 && s4k.Entries[0].Id == aId
                && s1080.TotalCount == 2 && s1080.Entries.Any(e => e.Id == aId) && s1080.Entries.Any(e => e.Id == bId)
                && sSd.TotalCount == 1 && sSd.Entries[0].Id == dId;
            report.AddCheck("按分辨率筛选", resOk, $"4K → {Codes(s4k)}；1080p+ → {Codes(s1080)}；SD(<720p) → {Codes(sSd)}");

            // ---------- 9. 视频/音频编码筛选 ----------
            var sHevc = store.Search(new EntryQuery { VideoCodec = "hevc" });
            var sAv1 = store.Search(new EntryQuery { VideoCodec = "av1" });
            var sNoAudio = store.Search(new EntryQuery { AudioCodec = "none" });
            var sAac = store.Search(new EntryQuery { AudioCodec = "aac" });
            var sOpus = store.Search(new EntryQuery { AudioCodec = "opus" });
            bool codecOk = sHevc.TotalCount == 1 && sHevc.Entries[0].Id == bId
                && sAv1.TotalCount == 1 && sAv1.Entries[0].Id == dId
                && sNoAudio.TotalCount == 1 && sNoAudio.Entries[0].Id == bId
                && sAac.TotalCount == 2 && sAac.Entries.Any(e => e.Id == aId) && sAac.Entries.Any(e => e.Id == cId)
                && sOpus.TotalCount == 1 && sOpus.Entries[0].Id == dId;
            report.AddCheck("按视频/音频编码筛选", codecOk,
                $"hevc → {Codes(sHevc)}；av1 → {Codes(sAv1)}；无音频 → {Codes(sNoAudio)}；aac → {Codes(sAac)}；opus → {Codes(sOpus)}");

            // ---------- 10. 文件状态筛选 ----------
            var sMissing = store.Search(new EntryQuery { FileStatus = "missing" });
            var sOnline = store.Search(new EntryQuery { FileStatus = "online" });
            bool statusOk = sMissing.TotalCount == 1 && sMissing.Entries[0].Id == dId
                && sOnline.TotalCount == 3 && sOnline.Entries.All(e => e.IsOnline);
            report.AddCheck("按文件状态筛选（在线/丢失）", statusOk,
                $"丢失 → {Codes(sMissing)}；在线 → {sOnline.TotalCount} 条（{Codes(sOnline)}）");

            // ---------- 11. 多条件组合筛选 ----------
            var combo = new EntryQuery
            {
                Actor = "演员甲",
                Category = "720p",
                VideoCodec = "h264",
                Resolution = "720p",
                AudioCodec = "aac",
                MinDuration = 50,
                MaxDuration = 70,
                FileStatus = "online",
            };
            var sCombo = store.Search(combo);
            var combo2 = new EntryQuery { Keyword = "Charlie", Actor = "演员甲", Director = "导演甲" };
            var sCombo2 = store.Search(combo2);
            bool comboOk = sCombo.TotalCount == 1 && sCombo.Entries[0].Id == cId
                && sCombo2.TotalCount == 1 && sCombo2.Entries[0].Id == cId;
            report.AddCheck("多条件组合筛选（演员+类别+编码+分辨率+时长+状态）", comboOk,
                $"8 条件组合 → {Codes(sCombo)}；关键词+演员+导演 → {Codes(sCombo2)}");

            // ---------- 12. 分页与统计 ----------
            var page1 = store.Search(new EntryQuery(), limit: 2, offset: 0);
            var page2 = store.Search(new EntryQuery(), limit: 2, offset: 2);
            bool pageOk = page1.Entries.Count == 2 && page1.TotalCount == 4 && page1.OnlineCount == 3 && page1.MissingCount == 1
                && page1.HasMore && page2.Entries.Count == 2 && !page2.HasMore
                && page1.Entries.Select(e => e.Id).Concat(page2.Entries.Select(e => e.Id)).Distinct().Count() == 4;
            report.AddCheck("搜索分页与统计（limit/offset、在线/丢失计数）", pageOk,
                $"第1页 {page1.Entries.Count} 条 HasMore={page1.HasMore}；第2页 {page2.Entries.Count} 条 HasMore={page2.HasMore}；总 {page1.TotalCount}（在线 {page1.OnlineCount}，丢失 {page1.MissingCount}）");

            // ---------- 13. 元数据更新后 FTS 同步 ----------
            store.UpdateMetadata(cId, "C-720-003", "Zulu 720 H264", new[] { "演员甲" }, new[] { "导演甲" }, new[] { "自测", "720p" });
            var sZulu = store.Search(new EntryQuery { Keyword = "Zulu" });
            var sCharlie = store.Search(new EntryQuery { Keyword = "Charlie" });
            bool ftsSyncOk = sZulu.TotalCount == 1 && sZulu.Entries[0].Id == cId && sCharlie.TotalCount == 0;
            report.AddCheck("元数据更新后 FTS 搜索同步（新标题命中、旧标题清除）", ftsSyncOk,
                $"Zulu → {Codes(sZulu)}；Charlie → {sCharlie.TotalCount} 条");

            // ---------- 14. 界面筛选栏：多条件应用 / 空结果 / 非法时长 / 重置 ----------
            ShowLibraryView();
            LibraryView.PageSize = 200;
            LibraryView.UseStore(store);
            var vm = LibraryView.ViewModel;
            vm.FilterKeyword = "试片";
            vm.FilterActor = "演员甲";
            vm.FilterCategory = "测试";
            vm.FilterMinDuration = "10";
            vm.FilterMaxDuration = "15";
            vm.SelectedResolution = vm.ResolutionOptions.First(o => o.Key == "4k");
            vm.SelectedVideoCodec = vm.VideoCodecOptions.First(o => o.Key == "h264");
            vm.SelectedAudioCodec = vm.AudioCodecOptions.First(o => o.Key == "aac");
            vm.SelectedFileStatus = vm.FileStatusOptions.First(o => o.Key == "online");
            bool applied = LibraryView.ApplyFilter();
            bool uiFilterOk = applied && vm.Entries.Count == 1 && vm.Entries[0].Id == aId
                && vm.CountText.Contains("匹配 1 条") && vm.StatusText.Contains("已应用筛选");

            vm.FilterKeyword = "绝不存在的关键词zzz";
            vm.FilterActor = "";
            vm.FilterCategory = "";
            vm.FilterMinDuration = "";
            vm.FilterMaxDuration = "";
            vm.SelectedResolution = vm.ResolutionOptions.First(o => o.Key == "");
            vm.SelectedVideoCodec = vm.VideoCodecOptions.First(o => o.Key == "");
            vm.SelectedAudioCodec = vm.AudioCodecOptions.First(o => o.Key == "");
            vm.SelectedFileStatus = vm.FileStatusOptions.First(o => o.Key == "");
            bool emptyApplied = LibraryView.ApplyFilter();
            bool emptyOk = emptyApplied && vm.Entries.Count == 0 && vm.HasNoSelection && vm.EmptyHintText.StartsWith("没有匹配");

            vm.FilterKeyword = "";
            vm.FilterMinDuration = "abc";
            bool badApplied = LibraryView.ApplyFilter();
            vm.FilterMinDuration = "100";
            vm.FilterMaxDuration = "10";
            bool badRange = LibraryView.ApplyFilter();
            bool invalidOk = !badApplied && !badRange && vm.StatusText.Contains("筛选条件错误");

            LibraryView.ResetFilter();
            bool resetOk = vm.Entries.Count == 4 && vm.FilterKeyword == "" && vm.FilterMinDuration == ""
                && vm.SelectedResolution?.Key == "" && vm.StatusText.Contains("已重置筛选");
            report.AddCheck("界面筛选栏：多条件应用/空结果提示/非法时长拒绝/重置", uiFilterOk && emptyOk && invalidOk && resetOk,
                $"多条件应用={applied}（条数 {vm.Entries.Count} 前验证 ok={uiFilterOk}）；空结果={emptyOk}；非法时长拒绝={invalidOk}；重置={resetOk}，重置后条数={vm.Entries.Count}");

            // ---------- 15. 界面分页加载更多 ----------
            LibraryView.PageSize = 2;
            LibraryView.Reload();
            bool p1Ok = vm.Entries.Count == 2 && vm.HasMore && vm.CountText.Contains("匹配 4 条");
            LibraryView.LoadMore();
            bool pEndOk = vm.Entries.Count == 4 && !vm.HasMore && vm.Entries.Select(e => e.Id).Distinct().Count() == 4;
            LibraryView.PageSize = 200;
            LibraryView.ResetFilter();
            report.AddCheck("界面分页「加载更多」（PageSize=2 逐页追加 4 条）", p1Ok && pEndOk,
                $"首页 2 条 HasMore=true={p1Ok}；加载后 {vm.Entries.Count} 条 HasMore=false={pEndOk}");

            // ---------- 16. 文件追踪：移动/改名并标记丢失 ----------
            var relocInfo = FakeMediaInfo(10, 640, 360, "h264", "High", "yuv420p", "aac", 48000, 1, 1_000_000);
            var r1Orig = Path.Combine(relocOldDir, "r1.mp4");
            var entryR1 = await CreateEntryAsync(r1Orig, 30000, 11, relocInfo,
                "R-RELOC-001", "Reloc One", "", "", "");
            var r2Orig = Path.Combine(relocOldDir, "r2.mp4");
            var entryR2 = await CreateEntryAsync(r2Orig, 31000, 12, relocInfo,
                "R-RELOC-002", "Reloc Two", "", "", "");
            var r3Orig = Path.Combine(relocHistory, "r3.mp4");
            var entryR3 = await CreateEntryAsync(r3Orig, 32000, 13, relocInfo,
                "R-RELOC-003", "Reloc Three", "", "", "");
            long r1Id = entryR1.Id, r2Id = entryR2.Id, r3Id = entryR3.Id;

            string r1Renamed = Path.Combine(relocOldDir, "r1-renamed.mp4");
            string r1Decoy = Path.Combine(relocOldDir, "r1-decoy.mp4");
            await File.WriteAllBytesAsync(r1Decoy, MakeBytes(30000, 99)); // 同大小但内容不同
            File.Move(r1Orig, r1Renamed);

            Directory.CreateDirectory(Path.Combine(relocNewDir, "nested"));
            Directory.CreateDirectory(Path.Combine(relocNewDir, "top"));
            string r2Moved = Path.Combine(relocNewDir, "nested", "r2-moved-v2.mp4");
            File.Move(r2Orig, r2Moved);
            string r3Moved = Path.Combine(relocNewDir, "top", "r3-new.mp4");
            File.Move(r3Orig, r3Moved);
            Directory.Delete(relocHistory, true); // 原历史目录消失

            await File.WriteAllBytesAsync(Path.Combine(relocWrongDir, "r2-decoy.mp4"), MakeBytes(31000, 88)); // 同大小不同内容
            await File.WriteAllBytesAsync(Path.Combine(relocWrongDir, "decoy.txt"), MakeBytes(777, 5));

            int changed = store.RefreshFileStatuses();
            var missingBefore = store.Search(new EntryQuery { FileStatus = "missing" });
            bool trackOk = changed == 3 && store.CountEntries() == 7 && missingBefore.TotalCount == 4
                && missingBefore.Entries.Any(e => e.Id == dId) && missingBefore.Entries.Any(e => e.Id == r1Id)
                && missingBefore.Entries.Any(e => e.Id == r2Id) && missingBefore.Entries.Any(e => e.Id == r3Id)
                && store.GetById(r1Id)!.FilePath == r1Orig;
            report.AddCheck("文件追踪：移动/改名后刷新标记丢失条目", trackOk,
                $"状态变更 {changed} 条；丢失={Codes(missingBefore)}；R1 仍指向旧路径={store.GetById(r1Id)!.FilePath == r1Orig}");

            // ---------- 17. 历史媒体目录重定位（同目录改名 + 诱饵过滤 + 不存在目录容错） ----------
            var svc = new RelocationService();
            var histDirs = store.GetHistoricalDirectories();
            var histRes = await Task.Run(() => svc.Relocate(store, histDirs));
            var r1After = store.GetById(r1Id)!;
            bool histOk = histRes.Relocated.Count == 1
                && histRes.Relocated[0].EntryId == r1Id
                && string.Equals(r1After.FilePath, Path.GetFullPath(r1Renamed), StringComparison.OrdinalIgnoreCase)
                && r1After.IsOnline
                && histRes.SizeCandidates >= 2 // r1-decoy + r1-renamed
                && histRes.MissingRemaining == 3
                && histRes.Errors.Any(e => e.Contains("目录不存在"))
                && !histRes.ScannedDirectories.Any(d => d.Contains("reloc-history", StringComparison.OrdinalIgnoreCase));
            report.AddCheck("历史媒体目录重定位（改名命中、同大小诱饵不误配、缺失目录容错）", histOk,
                $"扫描 {histRes.ScannedFiles} 个文件，大小候选 {histRes.SizeCandidates}，重定位 {histRes.Relocated.Count} 条，仍丢失 {histRes.MissingRemaining}；R1 新路径={r1After.FilePath}；容错={string.Join("|", histRes.Errors.Take(2))}");

            // ---------- 18. 指定目录不误配同大小不同内容文件 ----------
            var wrongRes = await Task.Run(() => svc.Relocate(store, new[] { relocWrongDir }));
            var r2Still = store.GetById(r2Id)!;
            bool wrongOk = wrongRes.Relocated.Count == 0 && wrongRes.SizeCandidates >= 1
                && wrongRes.ScannedFiles >= 2 && !r2Still.IsOnline
                && string.Equals(r2Still.FilePath, r2Orig, StringComparison.OrdinalIgnoreCase)
                && wrongRes.MissingRemaining == 3;
            report.AddCheck("重定位按内容指纹比对：同大小不同内容不误配", wrongOk,
                $"扫描 {wrongRes.ScannedFiles} 文件，大小候选 {wrongRes.SizeCandidates}，重定位 {wrongRes.Relocated.Count}，R2 仍丢失={!r2Still.IsOnline}");

            // ---------- 19. 界面「重定位目录…」：选中丢失条目定向重定位 ----------
            ShowLibraryView();
            LibraryView.PageSize = 200;
            LibraryView.UseStore(store); // 重置筛选条件
            vm = LibraryView.ViewModel;
            LibraryView.ReloadSelecting(r2Id);
            bool pickerCalled = false;
            LibraryView.FolderPickerOverride = () =>
            {
                pickerCalled = true;
                return Task.FromResult<string?>(relocNewDir);
            };
            RelocationResult? pickRes;
            try { pickRes = await LibraryView.PickAndRelocateDirectoryAsync(); }
            finally { LibraryView.FolderPickerOverride = null; }
            var r2After = store.GetById(r2Id)!;
            bool pickOk = pickerCalled && pickRes != null && pickRes.Relocated.Count == 1
                && pickRes.Relocated[0].EntryId == r2Id
                && string.Equals(r2After.FilePath, Path.GetFullPath(r2Moved), StringComparison.OrdinalIgnoreCase)
                && r2After.IsOnline
                && vm.SelectedEntry?.Id == r2Id
                && vm.DetailMessage.Contains("已重定位")
                && vm.StatusText.Contains("重定位完成")
                && pickRes.MissingRemaining == 2; // D 与 R3 仍丢失（本次只定向 R2）
            report.AddCheck("界面重定位指定目录：选中丢失条目按指纹找回", pickOk,
                $"选择器调用={pickerCalled}，重定位 {(pickRes?.Relocated.Count ?? 0)} 条：{r2After.FilePath}；状态={vm.StatusText}；详情={vm.DetailMessage}");

            // ---------- 20. 界面「重定位目录…」：选中在线条目时重定位其余丢失条目 ----------
            LibraryView.ReloadSelecting(aId);
            pickerCalled = false;
            LibraryView.FolderPickerOverride = () =>
            {
                pickerCalled = true;
                return Task.FromResult<string?>(relocNewDir);
            };
            RelocationResult? pickAllRes;
            try { pickAllRes = await LibraryView.PickAndRelocateDirectoryAsync(); }
            finally { LibraryView.FolderPickerOverride = null; }
            var r3After = store.GetById(r3Id)!;
            var dAfter = store.GetById(dId)!;
            bool pickAllOk = pickerCalled && pickAllRes != null && pickAllRes.Relocated.Count == 1
                && pickAllRes.Relocated[0].EntryId == r3Id
                && string.Equals(r3After.FilePath, Path.GetFullPath(r3Moved), StringComparison.OrdinalIgnoreCase)
                && r3After.IsOnline && !dAfter.IsOnline
                && pickAllRes.MissingRemaining == 1
                && vm.SelectedEntry?.Id == r3Id
                && vm.CountText.Contains("丢失 1");
            report.AddCheck("界面重定位指定目录：多缺失条目全部扫描并更新界面", pickAllOk,
                $"重定位 {(pickAllRes?.Relocated.Count ?? 0)} 条：{r3After.FilePath}；仍丢失 {pickAllRes?.MissingRemaining}（D 状态={dAfter.StatusText}）；界面计数={vm.CountText}");

            // ---------- 21. 界面按丢失状态筛选 ----------
            vm.SelectedFileStatus = vm.FileStatusOptions.First(o => o.Key == "missing");
            bool appliedMissing = LibraryView.ApplyFilter();
            bool finalFilterOk = appliedMissing && vm.Entries.Count == 1 && vm.Entries[0].Id == dId
                && vm.CountText.Contains("匹配 1 条") && vm.CountText.Contains("丢失 1");
            report.AddCheck("界面按丢失状态筛选（重定位后仅剩 D 丢失）", finalFilterOk,
                $"应用={appliedMissing}，条目数={vm.Entries.Count}，计数={vm.CountText}");
            LibraryView.ResetFilter();
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("m2 selftest exception: " + ex);
        }
        finally
        {
            try
            {
                LibraryView.FolderPickerOverride = null;
                LibraryView.PageSize = 200;
                LibraryView.UseStore(AppServices.Library);
                ShowPlayerView();
            }
            catch (Exception ex)
            {
                DiagLog.Write("m2 selftest restore ui failed: " + ex.Message);
            }
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
            catch (Exception ex)
            {
                DiagLog.Write("m2 selftest cleanup failed: " + ex.Message);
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
            Console.WriteLine($"[SELFTEST] RESULT {(report.Passed ? "PASS" : "FAIL")} checks={passed}/{report.Checks.Count} total={report.TotalMs} ms");
            Console.Out.Flush();
            exitCode = report.Passed ? 0 : 1;
        }

        Dispatcher.UIThread.Post(() => desktop?.Shutdown(exitCode));
    }

    private static byte[] MakeBytes(int length, int seed)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
            bytes[i] = (byte)((i * 31 + seed * 17 + (i >> 3)) % 251);
        return bytes;
    }

    private static MediaInfo FakeMediaInfo(double duration, int width, int height,
        string videoCodec, string videoProfile, string pixFmt,
        string audioCodec, int sampleRate, int channels, long bitRate)
    {
        return new MediaInfo
        {
            FormatName = "mov,mp4,m4a,3gp,3g2,mj2",
            Duration = duration,
            Size = 0,
            BitRate = bitRate,
            Video = new VideoStreamInfo
            {
                Codec = videoCodec,
                Profile = videoProfile,
                Width = width,
                Height = height,
                Fps = 30,
                PixelFormat = pixFmt,
                BitRate = bitRate,
            },
            Audio = audioCodec.Length == 0 ? null : new AudioStreamInfo
            {
                Codec = audioCodec,
                SampleRate = sampleRate,
                Channels = channels,
                BitRate = 128000,
            },
        };
    }
}
