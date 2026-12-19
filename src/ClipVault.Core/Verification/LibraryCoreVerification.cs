using System.Diagnostics;
using System.Globalization;
using System.Text;
using ClipVault.Library;
using ClipVault.Media;
using Microsoft.Data.Sqlite;

namespace ClipVault.Verification;

/// <summary>
/// M1 媒体库核心验证（无窗口）：SQLite 建表/WAL/FTS5、入库与 FFprobe 自动回填、元数据增删改查、
/// 编号唯一、持久化、文件状态、入库模块（探测失败/指纹失败/重复入库）与系统播放器 Shell 边界。
/// 使用独立临时目录，可脱离界面直接运行。
/// </summary>
internal sealed class LibraryCoreVerification
{
    // 录入输入与规范化后的期望值：同一份只读数组在本次 selftest 内复用（CA1861）。
    private static readonly string[] InputActorsWithDuplicate = ["演员甲", "演员乙", "演员甲", " "];
    private static readonly string[] InputDirectors = ["导演甲"];
    private static readonly string[] InputCategoriesWithDuplicate = ["评测", "自测", "评测"];
    private static readonly string[] ExpectedNormalizedActors = ["演员甲", "演员乙"];
    private static readonly string[] ExpectedNormalizedDirectors = ["导演甲"];
    private static readonly string[] ExpectedNormalizedCategories = ["评测", "自测"];

    private readonly MediaTools _tools;
    public LibraryCoreVerification(MediaTools tools) => _tools = tools;

    public async Task RunAsync(string videoPath, string reportRoot, SelfTestReport report)
    {
        videoPath = Path.GetFullPath(videoPath);
        string tempDir = Path.Combine(reportRoot, "library-core");
        string tempDb = Path.Combine(tempDir, "library.db");
        LibraryStore? testStore = null;

        try
        {
            Directory.CreateDirectory(tempDir);
            var assets = new AssetStore(Path.Combine(tempDir, "assets"));
            if (_tools.FfprobePath.Length == 0)
                throw new InvalidOperationException("未找到 ffprobe.exe，无法运行媒体库自测");

            testStore = new LibraryStore(tempDb, assets);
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
                    userVersion = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA journal_mode";
                    journalMode = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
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
                InputActorsWithDuplicate,
                InputDirectors,
                InputCategoriesWithDuplicate);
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
                    ftsText = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? "";
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM entries_fts WHERE entries_fts MATCH 'ClipVault'";
                    ftsMatchCount = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(DISTINCT person_id) FROM entry_people WHERE role='actor'";
                    actorRows = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(DISTINCT person_id) FROM entry_people WHERE role='director'";
                    directorRows = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM categories";
                    categoryRows = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
            }
            bool metadataOk = updated.Code == "M1-UT-001"
                && updated.Title == "ClipVault M1 元数据测试"
                && updated.Actors.SequenceEqual(ExpectedNormalizedActors)
                && updated.Directors.SequenceEqual(ExpectedNormalizedDirectors)
                && updated.Categories.SequenceEqual(ExpectedNormalizedCategories)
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
            var reopened = new LibraryStore(tempDb, assets);
            reopened.Initialize();
            var persisted = reopened.GetById(ingest.EntryId);
            bool persistOk = persisted != null && persisted.Code == updated.Code && persisted.Title == updated.Title
                && persisted.Actors.SequenceEqual(updated.Actors) && persisted.Categories.SequenceEqual(updated.Categories)
                && persisted.FilePath == updated.FilePath;
            report.AddCheck("重新打开数据库后元数据持久化", persistOk,
                persisted == null ? "未读到条目" : $"id={persisted.Id}，编号={persisted.Code}，标题={persisted.Title}，演员={persisted.Actors.Count}，类别={persisted.Categories.Count}");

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

            // ---------- 10c. 入库模块：探测失败 / 指纹失败 / 重复入库 ----------
            var intakeStore = new LibraryStore(Path.Combine(tempDir, "intake.db"), assets);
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
                && probeFailItem.Entry is { Width: 0, VideoCodec: "" }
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
            string nonVideoPath = Path.Combine(tempDir, "not-a-video.bat");
            File.WriteAllText(nonVideoPath, "@echo off\r\n");
            bool nonVideoLaunched = false;
            string? nonVideoErr = SystemPlayer.Open(nonVideoPath, _ => nonVideoLaunched = true);
            bool sysOk = openErr == null
                && string.Equals(launchedPath, Path.GetFullPath(videoPath), StringComparison.OrdinalIgnoreCase)
                && missingErr != null && !notLaunched
                && nonVideoErr != null && !nonVideoLaunched;
            report.AddCheck("系统默认播放器打开（Shell 边界）", sysOk,
                openErr == null
                    ? $"已调用 Shell 打开 {launchedPath}；缺失文件提示=「{missingErr}」且未触发启动={!notLaunched}；非视频拒绝=「{nonVideoErr}」且未触发启动={!nonVideoLaunched}"
                    : "打开失败：" + openErr);
        }
        catch (Exception ex)
        {
            report.Errors.Add(ex.ToString());
            report.AddCheck("媒体库核心自测流程未中断", false, ex.Message);
            DiagLog.Write("library core selftest exception: " + ex);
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
                DiagLog.Write("library core selftest cleanup failed: " + ex.Message);
            }
        }
    }
}
