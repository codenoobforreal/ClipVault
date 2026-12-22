using System.Diagnostics;
using System.Globalization;
using System.Text;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using Microsoft.Data.Sqlite;

namespace ClipVault.Verification;

/// <summary>
/// M5 流程验证（无窗口）：大批量导入性能压测。
/// 合成条目批量入库（单事务 + 去重）、大库元数据写入与 FTS、关键词/组合筛选与分页、
/// 文件状态刷新、.mblib 导出/重建导入，以及 20 个真实小视频经工作台入口并行探测 + 批量入库。
/// 使用独立临时数据库与目录。
/// </summary>
internal sealed class ImportBenchmarkVerification
{
    // 断言期望值：同一份只读数组在本次 selftest 内复用（CA1861）。
    private static readonly string[] MetaActors = ["压力演员A"];
    private static readonly string[] MetaCategories = ["压测", "4k"];

    private readonly MediaTools _tools;
    private readonly int _syntheticCount;
    public ImportBenchmarkVerification(MediaTools tools, int syntheticCount)
    {
        _tools = tools;
        _syntheticCount = syntheticCount is >= 100 and <= 20000 ? syntheticCount : 1000;
    }

    public async Task<SelfTestReport> RunAsync(string videoPath, string reportPath)
    {
        videoPath = Path.GetFullPath(videoPath);
        int syntheticCount = _syntheticCount;
        const int realCount = 20;
        var report = new SelfTestReport { VideoPath = videoPath, LibmpvPath = _tools.LibmpvPath };
        report.Metrics["selftest_mode"] = "import-benchmark";
        report.Metrics["synthetic_count"] = syntheticCount;
        report.Metrics["real_clip_count"] = realCount;
        var total = Stopwatch.StartNew();

        string tempDir = Path.Combine(AppServices.Layout.DataDir, $"selftest-import-benchmark-{Guid.NewGuid():N}");
        string syntheticDir = Path.Combine(tempDir, "synthetic");
        string realDir = Path.Combine(tempDir, "real-clips");
        string backupDir = Path.Combine(tempDir, "backup");

        try
        {
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(syntheticDir);
            Directory.CreateDirectory(realDir);
            Directory.CreateDirectory(backupDir);
            var assets = new AssetStore(Path.Combine(tempDir, "assets"));
            if (_tools.FfprobePath.Length == 0 || _tools.FfmpegPath.Length == 0)
                throw new InvalidOperationException("未找到 ffmpeg.exe / ffprobe.exe，无法运行 M5 压测自测");

            report.Metrics["ffmpeg_path"] = _tools.FfmpegPath;
            report.Metrics["ffprobe_path"] = _tools.FfprobePath;

            // ---------- 0. 夹具：合成条目文件 + 真实小视频 ----------
            var setup = Stopwatch.StartNew();
            var items = new List<IngestBatchItem>(syntheticCount);
            for (int i = 0; i < syntheticCount; i++)
            {
                string file = Path.Combine(syntheticDir, $"syn_{i:00000}.mp4");
                byte[] bytes = SelfTestSupport.MakeBytes(1200 + (i % 97) * 13, i + 1);
                File.WriteAllBytes(file, bytes);
                MediaInfo info = (i % 4) switch
                {
                    0 => SelfTestSupport.FakeMediaInfo(120, 3840, 2160, "h264", "High", "yuv420p", "aac", 48000, 2, 20_000_000),
                    1 => SelfTestSupport.FakeMediaInfo(240, 1920, 1080, "hevc", "Main 10", "yuv420p10le", "", 0, 0, 8_000_000),
                    2 => SelfTestSupport.FakeMediaInfo(60, 1280, 720, "h264", "High", "yuv420p", "aac", 48000, 2, 4_000_000),
                    _ => SelfTestSupport.FakeMediaInfo(30, 854, 480, "av1", "Main", "yuv420p", "opus", 48000, 2, 1_500_000),
                };
                info.Size = bytes.Length;
                items.Add(new IngestBatchItem
                {
                    Path = file,
                    Info = info,
                    Fingerprint = Fingerprint.ComputeQuick(file),
                });
            }

            var realPaths = Enumerable.Range(0, realCount)
                .Select(i => Path.Combine(realDir, $"real_{i:00}.mp4"))
                .ToList();
            using (var gate = new SemaphoreSlim(Math.Min(realCount, Math.Max(4, Environment.ProcessorCount))))
            {
                await Task.WhenAll(realPaths.Select((path, i) => Task.Run(async () =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        string dur = ((8 + i * 2) / 24.0).ToString("0.000", CultureInfo.InvariantCulture);
                        await SelfTestSupport.RunFfmpegFixtureAsync(_tools.FfmpegPath, new[]
                        {
                            "-hide_banner", "-loglevel", "error", "-y",
                            "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24",
                            "-t", dur, "-c:v", "libx264", "-preset", "ultrafast",
                            "-pix_fmt", "yuv420p", "-g", "24", "-an", path,
                        });
                    }
                    finally
                    {
                        gate.Release();
                    }
                })));
            }
            setup.Stop();
            report.Metrics["fixture_setup_ms"] = setup.ElapsedMilliseconds;
            bool fixturesOk = items.Count == syntheticCount
                && items.All(it => File.Exists(it.Path))
                && realPaths.Count == realCount
                && realPaths.All(p => File.Exists(p) && new FileInfo(p).Length > 0)
                && realPaths.Select(p => Fingerprint.ComputeQuick(p)).Distinct().Count() == realCount;
            report.AddCheck("M5 压测夹具准备（合成条目 + 真实小视频）", fixturesOk,
                $"合成 {syntheticCount} 个文件；真实视频 {realCount} 个（320×180 H.264，{8 / 24.0:0.00}–{(8 + (realCount - 1) * 2) / 24.0:0.00}s，指纹互不相同），耗时 {setup.ElapsedMilliseconds} ms；ffmpeg={_tools.FfmpegPath}");

            var store = new LibraryStore(Path.Combine(tempDir, "bench.db"), assets);
            store.Initialize();

            // ---------- 1. 合成大批量入库（单事务批量写入） ----------
            var swBatch = Stopwatch.StartNew();
            var batchRes = store.IngestBatch(items);
            swBatch.Stop();
            double batchRate = swBatch.Elapsed.TotalSeconds > 0
                ? syntheticCount / swBatch.Elapsed.TotalSeconds : 0;
            bool batchOk = batchRes.Count == syntheticCount
                && batchRes.All(r => r.Created)
                && batchRes.Select(r => r.EntryId).Distinct().Count() == syntheticCount
                && store.CountEntries() == syntheticCount
                && batchRes[0].Entry.Width == 3840 && batchRes[0].Entry.Height == 2160
                && batchRes[0].Entry.VideoCodec == "h264"
                && batchRes[1].Entry.VideoCodec == "hevc" && batchRes[1].Entry.AudioCodec == ""
                && batchRes[3].Entry.VideoCodec == "av1" && batchRes[3].Entry.Width == 854
                && swBatch.ElapsedMilliseconds <= 20_000
                && batchRate >= 50;
            report.Metrics["batch_ingest_ms"] = swBatch.ElapsedMilliseconds;
            report.Metrics["batch_ingest_rate_per_s"] = Math.Round(batchRate, 1);
            report.Metrics["batch_ingest_entries"] = batchRes.Count;
            report.AddCheck("合成大批量入库（单事务批量写入）", batchOk,
                $"{syntheticCount} 条写入耗时 {swBatch.ElapsedMilliseconds} ms（{batchRate:0} 条/秒），新建 {batchRes.Count(r => r.Created)} 条；首条={batchRes[0].Entry.CodeDisplay} {batchRes[0].Entry.ResolutionText} {batchRes[0].Entry.VideoCodec}，库内总数={store.CountEntries()}");

            // ---------- 2. 重复批量入库（按路径/指纹去重） ----------
            var swRepeat = Stopwatch.StartNew();
            var repeatRes = store.IngestBatch(items);
            swRepeat.Stop();
            bool repeatOk = repeatRes.Count == syntheticCount
                && repeatRes.All(r => !r.Created)
                && repeatRes.Select(r => r.EntryId).SequenceEqual(batchRes.Select(r => r.EntryId))
                && store.CountEntries() == syntheticCount
                && swRepeat.ElapsedMilliseconds <= 20_000;
            report.Metrics["batch_repeat_ingest_ms"] = swRepeat.ElapsedMilliseconds;
            report.AddCheck("重复批量入库去重（不新增条目）", repeatOk,
                $"{syntheticCount} 条重复入库耗时 {swRepeat.ElapsedMilliseconds} ms，全部复用已有条目={repeatRes.All(r => !r.Created)}，库内总数保持 {store.CountEntries()}");

            // ---------- 3. 大库元数据写入（100 条）与 FTS ----------
            int metaCount = Math.Min(100, syntheticCount);
            var metaIds = batchRes.Take(metaCount).Select(r => r.EntryId).ToList();
            var swMeta = Stopwatch.StartNew();
            for (int i = 0; i < metaCount; i++)
            {
                string title = i % 2 == 0 ? "批量 Alpha 4K 条目" : "批量 Bravo 1080 条目";
                string actor = i % 2 == 0 ? "压力演员A" : "压力演员B";
                string cats = (i % 4) switch
                {
                    0 => "压测、4k",
                    1 => "压测、1080p",
                    2 => "压测、720p",
                    _ => "压测、sd",
                };
                store.UpdateMetadata(metaIds[i], $"M5-{i:0000}", title,
                    LibraryStore.ParseNameList(actor),
                    LibraryStore.ParseNameList("压力导演"),
                    LibraryStore.ParseNameList(cats));
            }
            swMeta.Stop();
            var metaEntry = store.GetById(metaIds[0]);
            bool metaOk = metaEntry != null && metaEntry.Code == "M5-0000"
                && metaEntry.Actors.SequenceEqual(MetaActors)
                && metaEntry.Categories.SequenceEqual(MetaCategories)
                && store.Search(new EntryQuery { Keyword = "Alpha" }).TotalCount == metaCount / 2
                && store.Search(new EntryQuery { Keyword = "压测" }).TotalCount == metaCount
                && swMeta.ElapsedMilliseconds <= 10_000;
            report.Metrics["metadata_write_ms"] = swMeta.ElapsedMilliseconds;
            report.Metrics["metadata_write_count"] = metaCount;
            report.AddCheck("大库元数据写入与 FTS 同步（100 条）", metaOk,
                $"写入 {metaCount} 条元数据耗时 {swMeta.ElapsedMilliseconds} ms；首条编号={metaEntry?.Code}，演员=[{string.Join(",", metaEntry?.Actors ?? new List<string>())}]，类别=[{string.Join(",", metaEntry?.Categories ?? new List<string>())}]；关键词 Alpha 命中={store.Search(new EntryQuery { Keyword = "Alpha" }).TotalCount}，压测命中={store.Search(new EntryQuery { Keyword = "压测" }).TotalCount}");

            // ---------- 4. 大库搜索性能：关键词 / 中文 / 8 条件组合 ----------
            var swSearch = Stopwatch.StartNew();
            var sAlpha = store.Search(new EntryQuery { Keyword = "Alpha" });
            long msAlpha = swSearch.ElapsedMilliseconds;
            swSearch.Restart();
            var sCn = store.Search(new EntryQuery { Keyword = "压测" });
            long msCn = swSearch.ElapsedMilliseconds;
            swSearch.Restart();
            var sCombo = store.Search(new EntryQuery
            {
                Keyword = "Alpha",
                Actor = "压力演员A",
                Category = "压测",
                Resolution = "4k",
                VideoCodec = "h264",
                MinDuration = 30,
                MaxDuration = 160,
                FileStatus = "online",
            });
            long msCombo = swSearch.ElapsedMilliseconds;
            bool searchOk = sAlpha.TotalCount == metaCount / 2
                && sCn.TotalCount == metaCount
                && sCombo.TotalCount == metaCount / 4
                && sCombo.Entries.All(e => e.IsOnline && e.Width >= 3840 && e.Height >= 2160)
                && msAlpha <= 3000 && msCn <= 3000 && msCombo <= 3000;
            report.Metrics["search_keyword_ms"] = msAlpha;
            report.Metrics["search_cn_ms"] = msCn;
            report.Metrics["search_combo_ms"] = msCombo;
            report.AddCheck("大库搜索性能（关键词 / 中文 / 8 条件组合）", searchOk,
                $"库内 {syntheticCount} 条：Alpha 命中 {sAlpha.TotalCount}（{msAlpha} ms），压测命中 {sCn.TotalCount}（{msCn} ms），8 条件组合命中 {sCombo.TotalCount}（{msCombo} ms，期望 {metaCount / 4}）");

            // ---------- 5. 大库分页与在线/丢失统计 ----------
            // 偏移按实际合成条数推导（默认 1000 时即 0 / 800 / 1000），让 --selftest-import-benchmark-count 10000 也能验证分页。
            const int pageSize = 200;
            int lastOffset = (syntheticCount - 1) / pageSize * pageSize;
            int lastPageCount = syntheticCount - lastOffset;
            int overOffset = lastOffset + pageSize;
            var swPage = Stopwatch.StartNew();
            var page1 = store.Search(new EntryQuery(), pageSize, 0);
            var pageLast = store.Search(new EntryQuery(), pageSize, lastOffset);
            var pageOver = store.Search(new EntryQuery(), pageSize, overOffset);
            swPage.Stop();
            bool pageOk = page1.TotalCount == syntheticCount
                && page1.OnlineCount == syntheticCount && page1.MissingCount == 0
                && page1.Entries.Count == Math.Min(pageSize, syntheticCount) && page1.HasMore == (syntheticCount > pageSize)
                && pageLast.Entries.Count == lastPageCount && !pageLast.HasMore
                && pageOver.Entries.Count == 0 && !pageOver.HasMore
                && swPage.ElapsedMilliseconds <= 3000;
            report.Metrics["pagination_query_ms"] = swPage.ElapsedMilliseconds;
            report.AddCheck("大库分页与在线/丢失统计", pageOk,
                $"总 {page1.TotalCount}（在线 {page1.OnlineCount}，丢失 {page1.MissingCount}）；首页 {page1.Entries.Count} 条 HasMore={page1.HasMore}，偏移 {lastOffset} 返回 {pageLast.Entries.Count} 条 HasMore={pageLast.HasMore}，偏移 {overOffset} 返回 {pageOver.Entries.Count} 条；3 次查询耗时 {swPage.ElapsedMilliseconds} ms");

            // ---------- 6. 大库文件状态刷新与丢失标记 ----------
            string victimPath = items[^1].Path;
            File.Delete(victimPath);
            var swRefresh = Stopwatch.StartNew();
            int changed = store.RefreshFileStatuses();
            swRefresh.Stop();
            var missing = store.Search(new EntryQuery { FileStatus = "missing" });
            var online = store.Search(new EntryQuery { FileStatus = "online" });
            bool statusOk = changed == 1
                && missing.TotalCount == 1 && missing.Entries[0].Id == batchRes[^1].EntryId
                && online.TotalCount == syntheticCount - 1
                && swRefresh.ElapsedMilliseconds <= 5000;
            report.Metrics["refresh_status_ms"] = swRefresh.ElapsedMilliseconds;
            report.AddCheck("大库文件状态刷新与丢失标记", statusOk,
                $"刷新 {syntheticCount} 条状态耗时 {swRefresh.ElapsedMilliseconds} ms，状态变化 {changed} 条；丢失 {missing.TotalCount} 条（期望 1），在线 {online.TotalCount} 条");

            // ---------- 7. 大库备份导出与重建导入 ----------
            string backupPath = Path.Combine(backupDir, "bench.mblib");
            var swExport = Stopwatch.StartNew();
            var exportRes = BackupService.Export(store, backupPath, assets);
            swExport.Stop();
            var rebuilt = new LibraryStore(Path.Combine(tempDir, "rebuilt.db"), assets);
            rebuilt.Initialize();
            var swImport = Stopwatch.StartNew();
            var importRes = BackupService.Import(rebuilt, backupPath, assets, ImportMode.Replace);
            swImport.Stop();
            var rebuiltMeta = rebuilt.Search(new EntryQuery { Code = "M5-0000" }).Entries.FirstOrDefault();
            bool backupOk = exportRes.EntryCount == syntheticCount
                && File.Exists(backupPath) && exportRes.SizeBytes > 0
                && importRes.Created == syntheticCount && importRes.Merged == 0
                && rebuilt.CountEntries() == syntheticCount
                && rebuilt.CountMissing() == 1
                && rebuiltMeta != null && rebuiltMeta.Code == "M5-0000"
                && rebuiltMeta.Categories.SequenceEqual(MetaCategories)
                && rebuilt.Search(new EntryQuery { Keyword = "Alpha" }).TotalCount == metaCount / 2
                && swExport.ElapsedMilliseconds <= 10_000
                && swImport.ElapsedMilliseconds <= 30_000;
            report.Metrics["backup_export_ms"] = swExport.ElapsedMilliseconds;
            report.Metrics["backup_export_bytes"] = exportRes.SizeBytes;
            report.Metrics["backup_import_ms"] = swImport.ElapsedMilliseconds;
            report.Metrics["backup_import_entries"] = importRes.Created;
            report.Metrics["backup_rebuilt_missing"] = rebuilt.CountMissing();
            report.AddCheck("大库备份导出与重建导入（.mblib）", backupOk,
                $"导出 {syntheticCount} 条耗时 {swExport.ElapsedMilliseconds} ms，归档 {MediaProbe.FormatSize(exportRes.SizeBytes)}；重建导入耗时 {swImport.ElapsedMilliseconds} ms，新增 {importRes.Created} 条，重建库缺失 {rebuilt.CountMissing()} 条，重建后 Alpha 命中 {rebuilt.Search(new EntryQuery { Keyword = "Alpha" }).TotalCount}");

            // ---------- 8. 真实视频经界面入口批量入库（并行探测 + 批量事务） ----------
            var uiStore = new LibraryStore(Path.Combine(tempDir, "ui.db"), assets);
            uiStore.Initialize();
            var uiWorkspace = new LibraryWorkspace(new FakeLibraryWorkspaceUi(), _tools.FfprobePath, assets);
            uiWorkspace.PageSize = 200;
            uiWorkspace.AttachStore(uiStore);
            await uiWorkspace.ReloadAsync();
            var lvm = uiWorkspace.ViewModel;
            var swReal = Stopwatch.StartNew();
            var realRes = await uiWorkspace.IngestFilesAsync(realPaths);
            swReal.Stop();
            double realRate = swReal.Elapsed.TotalSeconds > 0 ? realCount / swReal.Elapsed.TotalSeconds : 0;
            bool realOk = realRes.Count == realCount
                && realRes.All(r => r.Created)
                && realRes.All(r => r.Entry.Width == 320 && r.Entry.Height == 180
                    && r.Entry.VideoCodec == "h264" && r.Entry.FileSize > 0)
                && uiStore.CountEntries() == realCount
                && lvm.Entries.Count == realCount
                && lvm.StatusText.Contains($"新建 {realCount} 条")
                && swReal.ElapsedMilliseconds <= 60_000;
            report.Metrics["real_batch_ingest_ms"] = swReal.ElapsedMilliseconds;
            report.Metrics["real_batch_ingest_rate_per_s"] = Math.Round(realRate, 1);
            int realUiCount = lvm.Entries.Count;
            string realUiStatusText = lvm.StatusText;
            report.AddCheck("真实视频界面批量入库（20 个视频，并行探测 + 批量事务）", realOk,
                $"{realCount} 个真实小视频经界面入口入库耗时 {swReal.ElapsedMilliseconds} ms（{realRate:0.0} 条/秒），新建 {realRes.Count(r => r.Created)} 条；界面列表 {realUiCount} 条；状态栏={realUiStatusText}");

            // ---------- 9. 真实视频重复批量入库（去重） ----------
            var swRealRepeat = Stopwatch.StartNew();
            var realRepeat = await uiWorkspace.IngestFilesAsync(realPaths);
            swRealRepeat.Stop();
            bool realRepeatOk = realRepeat.Count == realCount
                && realRepeat.All(r => !r.Created)
                && uiStore.CountEntries() == realCount
                && lvm.Entries.Count == realCount
                && lvm.StatusText.Contains($"已存在 {realCount} 条")
                && swRealRepeat.ElapsedMilliseconds <= 60_000;
            report.Metrics["real_batch_repeat_ms"] = swRealRepeat.ElapsedMilliseconds;
            int repeatUiCount = lvm.Entries.Count;
            string repeatUiStatusText = lvm.StatusText;
            report.AddCheck("真实视频重复界面入库去重", realRepeatOk,
                $"重复入库耗时 {swRealRepeat.ElapsedMilliseconds} ms，全部复用已有条目={realRepeat.All(r => !r.Created)}，界面列表保持 {repeatUiCount} 条；状态栏={repeatUiStatusText}");

            // ---------- 10. 最终一致性与资源快照 ----------
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long workingSetMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
            bool finalOk = store.CountEntries() == syntheticCount
                && rebuilt.CountEntries() == syntheticCount
                && uiStore.CountEntries() == realCount
                && File.Exists(backupPath);
            report.Metrics["working_set_mb"] = workingSetMb;
            report.AddCheck("压测数据最终一致性（批量库 / 重建库 / 界面库 / 归档）", finalOk,
                $"批量库={store.CountEntries()} 条（缺失 {store.CountMissing()}），重建库={rebuilt.CountEntries()} 条，界面库={uiStore.CountEntries()} 条，归档={(File.Exists(backupPath) ? "存在" : "缺失")}，进程工作集 {workingSetMb} MB");
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("自测流程未中断", false, ex.Message);
            DiagLog.Write("import-benchmark selftest exception: " + ex);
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
                DiagLog.Write("import-benchmark selftest cleanup failed: " + ex.Message);
            }

            total.Stop();
            report.TotalMs = total.ElapsedMilliseconds;
            SelfTestSupport.FinalizeAndWrite(report, reportPath);
        }

        return report;
    }
}
