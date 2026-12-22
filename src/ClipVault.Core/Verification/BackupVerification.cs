using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using Microsoft.Data.Sqlite;

namespace ClipVault.Verification;

/// <summary>
/// M3 流程验证（无窗口）：.mblib 导出（manifest.json + library.json）、重建导入（空库/清空非空库）、
/// 合并导入（编号/指纹去重与元数据并集）、坏包校验、缺失标记、导入时目标目录自动重绑定，
/// 以及工作台导出/导入/确认对话框流程。使用独立临时数据库与目录。
/// </summary>
internal sealed class BackupVerification
{
    // 断言期望值：同一份只读数组在本次 selftest 内复用，避免每次比较重新分配（CA1861）。
    private static readonly string[] SourceActorsA = ["演员甲", "演员乙"];
    private static readonly string[] SourceDirectorsA = ["导演甲"];
    private static readonly string[] SourceCategoriesA = ["测试", "备份"];
    private static readonly string[] MergedActorsA = ["演员甲", "本地演员", "演员乙"];
    private static readonly string[] MergedDirectorsA = ["导演甲"];
    private static readonly string[] MergedCategoriesA = ["本地类别", "测试", "备份"];
    private static readonly string[] MergedActorsB = ["本地演员B", "演员乙"];
    private static readonly string[] MergedCategoriesB = ["本地分类B", "备份", "1080p"];

    private readonly MediaTools _tools;
    public BackupVerification(MediaTools tools) => _tools = tools;

    public async Task<SelfTestReport> RunAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "backup-restore";
        var total = Stopwatch.StartNew();

        string tempDir = Path.Combine(AppServices.Layout.DataDir, $"selftest-backup-restore-{Guid.NewGuid():N}");
        string sourceMediaDir = Path.Combine(tempDir, "source-media");
        string targetDir = Path.Combine(tempDir, "target-media");
        string backupDir = Path.Combine(tempDir, "backup");

        try
        {
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(sourceMediaDir);
            Directory.CreateDirectory(targetDir);
            Directory.CreateDirectory(backupDir);
            var assets = new AssetStore(Path.Combine(tempDir, "assets"));
            if (_tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffprobe.exe，无法运行 M3 自测");

            // ---------- 源媒体库与备份包 ----------
            var source = new LibraryStore(Path.Combine(tempDir, "source.db"), assets);
            source.Initialize();
            var probeA = await MediaProbe.ProbeAsync(_tools.FfprobePath, videoPath);
            string fpA = await Task.Run(() => Fingerprint.ComputeQuick(videoPath));
            var ingestA = source.Ingest(videoPath, probeA, fpA);
            source.UpdateMetadata(ingestA.EntryId, "A-4K-001", "备份条目 A",
                LibraryStore.ParseNameList("演员甲、演员乙"),
                LibraryStore.ParseNameList("导演甲"),
                LibraryStore.ParseNameList("测试、备份"));

            string bFile = Path.Combine(sourceMediaDir, "b.mp4");
            byte[] bBytes = SelfTestSupport.MakeBytes(24000, 21);
            await File.WriteAllBytesAsync(bFile, bBytes);
            var bInfo = SelfTestSupport.FakeMediaInfo(120, 1920, 1080, "hevc", "Main", "yuv420p", "aac", 48000, 2, 6_000_000);
            bInfo.Size = bBytes.Length;
            string fpB = await Task.Run(() => Fingerprint.ComputeQuick(bFile));
            var ingestB = source.Ingest(bFile, bInfo, fpB);
            source.UpdateMetadata(ingestB.EntryId, "B-1080-002", "备份条目 B",
                LibraryStore.ParseNameList("演员乙"),
                LibraryStore.ParseNameList("导演乙"),
                LibraryStore.ParseNameList("备份、1080p"));

            string backupPath = Path.Combine(backupDir, "source.mblib");
            var exportRes = await Task.Run(() => BackupService.Export(source, backupPath, assets));
            var archive = BackupService.ReadArchive(backupPath);
            using (var zip = ZipFile.OpenRead(backupPath))
            {
                bool onlyJson = zip.Entries.Count == 2
                    && zip.Entries.Any(e => e.FullName == "manifest.json")
                    && zip.Entries.Any(e => e.FullName == "library.json")
                    && !zip.Entries.Any(e => e.FullName.Contains(".mp4", StringComparison.OrdinalIgnoreCase));
                bool manifestOk = archive.Manifest.Format == "ClipVault.mblib"
                    && archive.Manifest.SchemaVersion == BackupManifest.SupportedSchemaVersion
                    && archive.Manifest.AssetCount == 0
                    && archive.Manifest.EntryCount == 2
                    && archive.Manifest.PeopleCount == 4
                    && archive.Manifest.CategoryCount == 3
                    && archive.Manifest.AppVersion.Length > 0
                    && DateTimeOffset.TryParse(archive.Manifest.ExportedAt, out _);
                var libA = archive.Library.Entries.FirstOrDefault(e => e.Code == "A-4K-001");
                var libB = archive.Library.Entries.FirstOrDefault(e => e.Code == "B-1080-002");
                bool libOk = libA != null && libA.Fingerprint == fpA && libA.Actors.SequenceEqual(SourceActorsA)
                    && libA.Directors.SequenceEqual(SourceDirectorsA)
                    && libA.Categories.SequenceEqual(SourceCategoriesA)
                    && libA.Width == 3840 && libA.Height == 2160
                    && libB != null && libB.Fingerprint == fpB && libB.Width == 1920 && libB.FileSize == 24000
                    && archive.Library.People.Count == 4 && archive.Library.Categories.Count == 3;

                var empty = new LibraryStore(Path.Combine(tempDir, "empty.db"), assets);
                empty.Initialize();
                string emptyPath = Path.Combine(backupDir, "empty.mblib");
                var emptyRes = BackupService.Export(empty, emptyPath, assets);
                var emptyArchive = BackupService.ReadArchive(emptyPath);
                bool emptyOk = emptyRes.EntryCount == 0 && emptyArchive.Manifest.EntryCount == 0
                    && emptyArchive.Library.Entries.Count == 0;

                bool exportOk = exportRes.EntryCount == 2 && exportRes.SizeBytes < 100_000
                    && File.Exists(backupPath) && onlyJson && manifestOk && libOk && emptyOk;
                report.Metrics["backup_size_bytes"] = exportRes.SizeBytes;
                report.Metrics["backup_manifest"] = $"{archive.Manifest.Format} v{archive.Manifest.SchemaVersion} app={archive.Manifest.AppVersion} exportedAt={archive.Manifest.ExportedAt}";
                report.AddCheck("导出 .mblib 归档结构与空库导出（manifest.json + library.json，不含视频）", exportOk,
                    $"归档条目={string.Join(",", zip.Entries.Select(e => e.FullName))}，大小 {MediaProbe.FormatSize(exportRes.SizeBytes)}；清单条目={archive.Manifest.EntryCount}，人员={archive.Manifest.PeopleCount}，类别={archive.Manifest.CategoryCount}；空库导出条目={emptyArchive.Manifest.EntryCount}");
            }

            // ---------- 重建导入空库 + 往返一致 ----------
            var rebuilt = new LibraryStore(Path.Combine(tempDir, "rebuilt.db"), assets);
            rebuilt.Initialize();
            var sumRebuild = await Task.Run(() => BackupService.Import(rebuilt, backupPath, assets, ImportMode.Replace));
            var srcEntries = source.GetAll().OrderBy(e => e.Code).ToList();
            var dstEntries = rebuilt.GetAll().OrderBy(e => e.Code).ToList();
            string Signature(LibraryEntry e) =>
                string.Join("|",
                    e.Code, e.Title, e.DurationSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                    e.Width.ToString(CultureInfo.InvariantCulture), e.Height.ToString(CultureInfo.InvariantCulture), e.Fps.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                    e.VideoCodec, e.VideoProfile, e.PixelFormat, e.AudioCodec, e.AudioSampleRate.ToString(CultureInfo.InvariantCulture), e.AudioChannels.ToString(CultureInfo.InvariantCulture),
                    e.BitRate.ToString(CultureInfo.InvariantCulture), e.FileSize.ToString(CultureInfo.InvariantCulture), e.Container, e.FilePath, e.Fingerprint,
                    string.Join(",", e.Actors), string.Join(",", e.Directors), string.Join(",", e.Categories),
                    e.CreatedAt, e.UpdatedAt);
            bool sameEntries = srcEntries.Count == dstEntries.Count && srcEntries.Count == 2
                && srcEntries.Zip(dstEntries).All(p => Signature(p.First) == Signature(p.Second));
            var ftsRebuilt = rebuilt.Search(new EntryQuery { Keyword = "演员甲" });
            var ftsCat = rebuilt.Search(new EntryQuery { Category = "备份" });
            bool rebuildOk = sumRebuild.Created == 2 && sumRebuild.Merged == 0 && sumRebuild.ReplacedCleared == 0
                && rebuilt.CountEntries() == 2 && sumRebuild.MissingCount == 0
                && sameEntries && dstEntries.All(e => e.IsOnline)
                && ftsRebuilt.TotalCount == 1 && ftsRebuilt.Entries[0].Code == "A-4K-001"
                && ftsCat.TotalCount == 2;
            report.AddCheck("重建导入到空库并往返数据一致（元数据/技术参数/文件引用/FTS）", rebuildOk,
                $"新增 {sumRebuild.Created}，合并 {sumRebuild.Merged}，缺失 {sumRebuild.MissingCount}；字段逐项一致={sameEntries}；FTS 演员甲={ftsRebuilt.TotalCount}，类别备份={ftsCat.TotalCount}");

            // ---------- 重建导入覆盖非空库，清理旧关联 ----------
            var replaceStore = new LibraryStore(Path.Combine(tempDir, "replace-nonempty.db"), assets);
            replaceStore.Initialize();
            string xFile = Path.Combine(tempDir, "x-old.mp4");
            await File.WriteAllBytesAsync(xFile, SelfTestSupport.MakeBytes(12000, 5));
            var xInfo = SelfTestSupport.FakeMediaInfo(5, 640, 360, "h264", "High", "yuv420p", "aac", 48000, 2, 800_000);
            xInfo.Size = 12000;
            var xIngest = replaceStore.Ingest(xFile, xInfo, Fingerprint.ComputeQuick(xFile));
            replaceStore.UpdateMetadata(xIngest.EntryId, "X-OLD-001", "旧条目",
                LibraryStore.ParseNameList("旧演员"), LibraryStore.ParseNameList("旧导演"), LibraryStore.ParseNameList("旧类别"));
            var sumReplace = await Task.Run(() => BackupService.Import(replaceStore, backupPath, assets, ImportMode.Replace));
            bool replaceOk = sumReplace.ReplacedCleared == 1 && sumReplace.Created == 2 && sumReplace.Merged == 0
                && replaceStore.CountEntries() == 2
                && replaceStore.Search(new EntryQuery { Keyword = "旧条目" }).TotalCount == 0
                && SelfTestSupport.Scalar(replaceStore.DbPath, "SELECT COUNT(*) FROM people WHERE name LIKE '旧%'") == 0
                && SelfTestSupport.Scalar(replaceStore.DbPath, "SELECT COUNT(*) FROM categories WHERE name LIKE '旧%'") == 0
                && SelfTestSupport.Scalar(replaceStore.DbPath, "SELECT COUNT(*) FROM entries_fts WHERE entries_fts MATCH '备份'") == 2;
            report.AddCheck("重建导入覆盖非空库：清空旧条目并清理旧人员/类别/FTS", replaceOk,
                $"已清空旧条目 {sumReplace.ReplacedCleared} 条，新增 {sumReplace.Created} 条；导入后条目={replaceStore.CountEntries()}；旧人员={SelfTestSupport.Scalar(replaceStore.DbPath, "SELECT COUNT(*) FROM people WHERE name LIKE '旧%'")}，旧类别={SelfTestSupport.Scalar(replaceStore.DbPath, "SELECT COUNT(*) FROM categories WHERE name LIKE '旧%'")}");

            // ---------- 合并导入：编号匹配 + 指纹匹配 + 元数据并集 ----------
            var mergeStore = new LibraryStore(Path.Combine(tempDir, "merge.db"), assets);
            mergeStore.Initialize();
            string keepFile = Path.Combine(tempDir, "keep.mp4");
            await File.WriteAllBytesAsync(keepFile, SelfTestSupport.MakeBytes(13000, 6));
            var keepInfo = SelfTestSupport.FakeMediaInfo(8, 640, 360, "h264", "High", "yuv420p", "aac", 48000, 2, 900_000);
            keepInfo.Size = 13000;
            var keepIngest = mergeStore.Ingest(keepFile, keepInfo, Fingerprint.ComputeQuick(keepFile));
            mergeStore.UpdateMetadata(keepIngest.EntryId, "X-KEEP-001", "保留条目",
                LibraryStore.ParseNameList("保留演员"), LibraryStore.ParseNameList("保留导演"), LibraryStore.ParseNameList("保留类别"));

            // 与备份中 A 同编号（不同标题/演员/类别）
            var localAIngest = mergeStore.Ingest(videoPath, probeA, fpA);
            mergeStore.UpdateMetadata(localAIngest.EntryId, "A-4K-001", "本地标题 A",
                LibraryStore.ParseNameList("演员甲、本地演员"), Array.Empty<string>(), LibraryStore.ParseNameList("本地类别"));
            // 与备份中 B 同指纹但编号/标题为空
            var localBIngest = mergeStore.Ingest(bFile, bInfo, fpB);
            mergeStore.UpdateMetadata(localBIngest.EntryId, "", "",
                LibraryStore.ParseNameList("本地演员B"), Array.Empty<string>(), LibraryStore.ParseNameList("本地分类B"));

            var sumMerge = await Task.Run(() => BackupService.Import(mergeStore, backupPath, assets, ImportMode.Merge));
            var mergedA = mergeStore.GetById(localAIngest.EntryId)!;
            var mergedB = mergeStore.GetById(localBIngest.EntryId)!;
            bool mergeOk = sumMerge.Created == 0 && sumMerge.Merged == 2 && mergeStore.CountEntries() == 3
                && mergedA.Title == "本地标题 A" && mergedA.Code == "A-4K-001"
                && mergedA.Actors.SequenceEqual(MergedActorsA)
                && mergedA.Directors.SequenceEqual(MergedDirectorsA)
                && mergedA.Categories.SequenceEqual(MergedCategoriesA)
                && mergedB.Code == "B-1080-002" && mergedB.Title == "备份条目 B"
                && mergedB.Actors.SequenceEqual(MergedActorsB)
                && mergedB.Categories.SequenceEqual(MergedCategoriesB)
                && mergeStore.GetById(keepIngest.EntryId)!.Title == "保留条目"
                && mergeStore.Search(new EntryQuery { Keyword = "本地演员" }).TotalCount == 2
                && mergeStore.Search(new EntryQuery { Category = "本地类别" }).TotalCount == 1
                && mergeStore.Search(new EntryQuery { Keyword = "B-1080-002" }).TotalCount == 1;
            report.AddCheck("合并导入：编号/指纹去重、元数据并集、保留现有标题、填充空编号", mergeOk,
                $"新增 {sumMerge.Created}，合并 {sumMerge.Merged}，条目总数={mergeStore.CountEntries()}；A 标题=「{mergedA.Title}」演员=[{string.Join(",", mergedA.Actors)}] 类别=[{string.Join(",", mergedA.Categories)}]；B 编号={mergedB.Code} 标题=「{mergedB.Title}」演员=[{string.Join(",", mergedB.Actors)}]");

            // ---------- 导入包校验 ----------
            string validManifest = "{\"format\":\"ClipVault.mblib\",\"schemaVersion\":1,\"appVersion\":\"0.1.0\",\"exportedAt\":\"2026-12-15T00:00:00Z\",\"entryCount\":0,\"peopleCount\":0,\"categoryCount\":0}";
            string validLibrary = "{\"schemaVersion\":1,\"entries\":[],\"people\":[],\"categories\":[]}";
            void WriteZip(string path, string? manifest, string? library)
            {
                if (File.Exists(path)) File.Delete(path);
                using var fs = File.Create(path);
                using var z = new ZipArchive(fs, ZipArchiveMode.Create);
                if (manifest != null)
                {
                    using var sw = new StreamWriter(z.CreateEntry("manifest.json").Open(), new UTF8Encoding(false));
                    sw.Write(manifest);
                }
                if (library != null)
                {
                    using var sw = new StreamWriter(z.CreateEntry("library.json").Open(), new UTF8Encoding(false));
                    sw.Write(library);
                }
            }
            string MissingErr(string path)
            {
                try
                {
                    BackupService.Import(new LibraryStore(Path.Combine(tempDir, "validate.db"), assets), path, assets);
                    return "";
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            }
            string v1 = Path.Combine(backupDir, "missing-library.mblib");
            WriteZip(v1, validManifest, null);
            string v2 = Path.Combine(backupDir, "high-version.mblib");
            WriteZip(v2, validManifest.Replace("\"schemaVersion\":1", "\"schemaVersion\":99"), validLibrary);
            string v3 = Path.Combine(backupDir, "bad-json.mblib");
            WriteZip(v3, validManifest, "{ not json");
            string v4 = Path.Combine(backupDir, "count-mismatch.mblib");
            WriteZip(v4, validManifest.Replace("\"entryCount\":0", "\"entryCount\":5"), validLibrary);
            string e1 = MissingErr(v1), e2 = MissingErr(v2), e3 = MissingErr(v3), e4 = MissingErr(v4);
            bool validateOk = e1.Contains("缺少 library.json") && e2.Contains("高于当前支持版本")
                && e3.Contains("无法解析") && e4.Contains("清单不一致");
            report.AddCheck("备份包校验：缺少 library.json / 版本过高 / JSON 损坏 / 清单不一致", validateOk,
                $"缺文件=「{e1}」；高版本=「{e2}」；坏JSON=「{e3}」；清单不一致=「{e4}」");

            // ---------- 模拟换机器：移动 B 原片到目标目录 ----------
            Directory.CreateDirectory(Path.Combine(targetDir, "moved"));
            string bMoved = Path.Combine(targetDir, "moved", "b-renamed.mp4");
            File.Move(bFile, bMoved);

            var missingStore = new LibraryStore(Path.Combine(tempDir, "import-missing.db"), assets);
            missingStore.Initialize();
            var sumMissing = await Task.Run(() => BackupService.Import(missingStore, backupPath, assets, ImportMode.Merge));
            var missB = missingStore.Search(new EntryQuery { Code = "B-1080-002" }).Entries.FirstOrDefault();
            var missA = missingStore.Search(new EntryQuery { Code = "A-4K-001" }).Entries.FirstOrDefault();
            bool missingOk = sumMissing.Created == 2 && sumMissing.MissingCreatedIds.Count == 1
                && sumMissing.MissingCount == 1 && missA is { IsOnline: true }
                && missB is { IsOnline: false }
                && string.Equals(missB.FilePath, Path.GetFullPath(bFile), StringComparison.OrdinalIgnoreCase);
            report.AddCheck("导入时原片不可用标记丢失（保留原路径与指纹，不猜测绑定）", missingOk,
                $"新增 {sumMissing.Created}，缺失 {sumMissing.MissingCount}；A={missA?.StatusText}，B={missB?.StatusText}，B 路径={missB?.FilePath}");

            var relocImportStore = new LibraryStore(Path.Combine(tempDir, "import-reloc.db"), assets);
            relocImportStore.Initialize();
            var relocOutcome = await new BackupModule(relocImportStore, assets).ImportRebuildAsync(
                backupPath, ImportMode.Merge, relocateDirectory: targetDir);
            var sumReloc = relocOutcome.Summary!;
            var relocB = relocImportStore.Search(new EntryQuery { Code = "B-1080-002" }).Entries.FirstOrDefault();
            bool importRelocOk = relocOutcome.Completed
                && sumReloc.Created == 2
                && relocOutcome.Relocation != null && relocOutcome.Relocation.Relocated.Count == 1
                && relocOutcome.Relocation.MissingRemaining == 0 && relocB is { IsOnline: true }
                && string.Equals(relocB.FilePath, Path.GetFullPath(bMoved), StringComparison.OrdinalIgnoreCase);
            report.AddCheck("导入时扫描目标目录自动重绑定（按大小预筛 + 指纹找回改名原片）", importRelocOk,
                $"新增 {sumReloc.Created}，自动重绑定 {relocOutcome.Relocation?.Relocated.Count ?? 0} 条，仍丢失 {relocOutcome.Relocation?.MissingRemaining}；B 新路径={relocB?.FilePath}，状态={relocB?.StatusText}");

            // ---------- 界面导出备份 ----------
            var m3Ui = new FakeLibraryWorkspaceUi();
            var ws = new LibraryWorkspace(m3Ui, _tools.FfprobePath, assets);
            ws.PageSize = 200;
            ws.AttachStore(source);
            await ws.ReloadAsync();
            var vm = ws.ViewModel;
            string uiExportPath = Path.Combine(backupDir, "ui-export.mblib");
            bool exportPickerCalled = false;
            m3Ui.OnPickExportPath = () =>
            {
                exportPickerCalled = true;
                return Task.FromResult<string?>(uiExportPath);
            };
            BackupExportResult? uiExport = await ws.ExportBackupAsync();
            var uiArchive = BackupService.ReadArchive(uiExportPath);
            bool uiExportOk = exportPickerCalled && uiExport != null && uiExport.EntryCount == 2
                && File.Exists(uiExportPath) && uiArchive.Library.Entries.Count == 2
                && vm.StatusText.Contains("备份导出成功");
            string exportStatusText = vm.StatusText;
            report.AddCheck("界面导出备份（保存路径入口 + 归档可读 + 状态栏提示）", uiExportOk,
                $"选择器调用={exportPickerCalled}，条目={uiExport?.EntryCount}，状态栏={exportStatusText}");

            // ---------- 界面合并导入 + 自动扫描重绑定 ----------
            var uiStore = new LibraryStore(Path.Combine(tempDir, "ui-store.db"), assets);
            uiStore.Initialize();
            ws.AttachStore(uiStore);
            await ws.ReloadAsync();
            vm = ws.ViewModel;
            bool importPathCalled = false, folderPickerCalls = false;
            int folderCalls = 0;
            m3Ui.OnPickImportPath = () =>
            {
                importPathCalled = true;
                return Task.FromResult<string?>(backupPath);
            };
            m3Ui.OnPickFolder = _ =>
            {
                folderPickerCalls = true;
                folderCalls++;
                return Task.FromResult<string?>(targetDir);
            };
            ImportOutcome outcomeMerge = await ws.ImportBackupAsync(ImportMode.Merge);
            var uiEntB = uiStore.Search(new EntryQuery { Code = "B-1080-002" }).Entries.FirstOrDefault();
            bool uiMergeOk = importPathCalled && folderPickerCalls && folderCalls == 1
                && outcomeMerge.Completed && outcomeMerge.Summary != null
                && outcomeMerge.Summary.Created == 2 && outcomeMerge.Summary.Merged == 0
                && outcomeMerge.Relocation != null && outcomeMerge.Relocation.Relocated.Count == 1
                && uiStore.CountEntries() == 2 && vm.Entries.Count == 2
                && uiEntB is { IsOnline: true }
                && string.Equals(uiEntB.FilePath, Path.GetFullPath(bMoved), StringComparison.OrdinalIgnoreCase)
                && vm.StatusText.Contains("备份导入完成（合并）") && vm.StatusText.Contains("重绑定 1 条");
            int mergeEntriesCount = vm.Entries.Count;
            string mergeStatusText = vm.StatusText;
            report.AddCheck("界面合并导入：文件选择入口 + 缺失提示 + 目标目录扫描自动重绑定 + 列表刷新", uiMergeOk,
                $"文件选择器={importPathCalled}，目录选择器调用={folderCalls}，新增={outcomeMerge.Summary?.Created}，重定位={outcomeMerge.Relocation?.Relocated.Count}，列表={mergeEntriesCount}，状态栏={mergeStatusText}");

            // ---------- 界面重建导入：对话框取消 ----------
            bool cancelImportPathCalled = false;
            m3Ui.OnPickImportPath = () =>
            {
                cancelImportPathCalled = true;
                return Task.FromResult<string?>(backupPath);
            };
            m3Ui.OnPickFolder = null;
            string cancelDialogText = "";
            m3Ui.OnConfirm = (message, label) =>
            {
                cancelDialogText = message;
                return Task.FromResult(false);
            };
            ImportOutcome outcomeCancel = await ws.ImportBackupAsync(ImportMode.Replace);
            bool replaceCancelOk = !outcomeCancel.Completed && !cancelImportPathCalled
                && uiStore.CountEntries() == 2 && cancelDialogText.Contains("清空重建媒体库")
                && outcomeCancel.Message.Contains("已取消");
            report.AddCheck("界面清空重建导入：确认对话框取消保留现有库", replaceCancelOk,
                $"对话框=「{cancelDialogText}」，文件选择器调用={cancelImportPathCalled}，库条目={uiStore.CountEntries()}，结果={outcomeCancel.Message}");

            // ---------- 界面重建导入：对话框确认 + 清空 + 自动扫描重绑定 ----------
            bool confirmImportPathCalled = false;
            int confirmFolderCalls = 0;
            string confirmDialogText = "";
            m3Ui.OnPickImportPath = () =>
            {
                confirmImportPathCalled = true;
                return Task.FromResult<string?>(backupPath);
            };
            m3Ui.OnPickFolder = _ =>
            {
                confirmFolderCalls++;
                return Task.FromResult<string?>(targetDir);
            };
            m3Ui.OnConfirm = (message, label) =>
            {
                confirmDialogText = message;
                return Task.FromResult(true);
            };
            ImportOutcome outcomeReplace = await ws.ImportBackupAsync(ImportMode.Replace);
            var finalB = uiStore.Search(new EntryQuery { Code = "B-1080-002" }).Entries.FirstOrDefault();
            var finalA = uiStore.Search(new EntryQuery { Code = "A-4K-001" }).Entries.FirstOrDefault();
            bool uiReplaceOk = confirmImportPathCalled && confirmFolderCalls == 1
                && outcomeReplace.Completed && outcomeReplace.Summary != null
                && outcomeReplace.Summary.ReplacedCleared == 2 && outcomeReplace.Summary.Created == 2
                && outcomeReplace.Summary.Merged == 0
                && outcomeReplace.Relocation != null && outcomeReplace.Relocation.Relocated.Count == 1
                && uiStore.CountEntries() == 2 && vm.Entries.Count == 2
                && finalA is { IsOnline: true } && finalB is { IsOnline: true }
                && string.Equals(finalB.FilePath, Path.GetFullPath(bMoved), StringComparison.OrdinalIgnoreCase)
                && confirmDialogText.Contains("清空重建媒体库")
                && vm.StatusText.Contains("备份导入完成（重建）") && vm.StatusText.Contains("已清空 2 条旧条目")
                && vm.StatusText.Contains("重绑定 1 条");
            string replaceStatusText = vm.StatusText;
            report.AddCheck("界面清空重建导入：确认对话框确认、清空旧库并自动重绑定", uiReplaceOk,
                $"对话框=「{confirmDialogText}」，清空={outcomeReplace.Summary?.ReplacedCleared}，新增={outcomeReplace.Summary?.Created}，目录扫描次数={confirmFolderCalls}，重定位={outcomeReplace.Relocation?.Relocated.Count}；A={finalA?.StatusText}，B={finalB?.StatusText}；状态栏={replaceStatusText}");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("backup-restore selftest exception: " + ex);
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
            catch (Exception ex)
            {
                DiagLog.Write("backup-restore selftest cleanup failed: " + ex.Message);
            }

            total.Stop();
            report.TotalMs = total.ElapsedMilliseconds;
            SelfTestSupport.FinalizeAndWrite(report, reportPath);
        }

        return report;
    }
}
