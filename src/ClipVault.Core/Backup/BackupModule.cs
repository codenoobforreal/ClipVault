using ClipVault.Library;

namespace ClipVault.Backup;

/// <summary>导入重建结果：摘要、可选重定位结果与汇总文案。</summary>
public sealed class ImportOutcome
{
    public bool Completed { get; init; }
    public BackupImportSummary? Summary { get; init; }
    public RelocationResult? Relocation { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// 备份 module：独占「导出备份包」与「导入重建」两个完整操作。
/// 导入后缺失的新原片统一走同一策略：优先使用显式扫描目录，否则经 chooseRelocateDirectory 询问；
/// 选定目录后按内容指纹重定位缺失的新条目，未选定则保留缺失状态供后续重定位按钮使用。
/// 视图只负责文件/目录选择、清空确认与展示结果。
/// </summary>
public sealed class BackupModule
{
    private readonly LibraryStore _store;

    public BackupModule(LibraryStore store)
    {
        _store = store;
    }

    /// <summary>导出备份包（.mblib，不含原片视频文件）。</summary>
    public Task<BackupExportResult> ExportBackupAsync(string outputPath, CancellationToken ct = default)
        => Task.Run(() => BackupService.Export(_store, outputPath), ct);

    /// <summary>导入重建汇总文案（供导入流程与视图提示共用）。</summary>
    public static string DescribeImport(ImportMode mode, BackupImportSummary summary)
    {
        string modeLabel = mode == ImportMode.Replace ? "重建" : "合并";
        var msg = $"备份导入完成（{modeLabel}）：备份 {summary.TotalInBackup} 条，新增 {summary.Created} 条，合并 {summary.Merged} 条";
        if (mode == ImportMode.Replace) msg += $"，已清空 {summary.ReplacedCleared} 条旧条目";
        msg += $"，当前缺失 {summary.MissingCount} 条";
        return msg;
    }

    /// <summary>
    /// 导入重建完整操作：合并或清空重建；可选重绑定缺失的新原片。
    /// relocateDirectory 显式指定扫描目录；为空且有缺失新条目时经 chooseRelocateDirectory 询问（可为 null）。
    /// </summary>
    public async Task<ImportOutcome> ImportRebuildAsync(
        string archivePath,
        ImportMode mode,
        string? relocateDirectory = null,
        Func<BackupImportSummary, Task<string?>>? chooseRelocateDirectory = null,
        CancellationToken ct = default)
    {
        try
        {
            var summary = await Task.Run(
                () => BackupService.Import(_store, archivePath, mode), ct).ConfigureAwait(false);
            var msg = DescribeImport(mode, summary);
            RelocationResult? relocation = null;

            if (summary.MissingCreatedIds.Count > 0)
            {
                string? scanDir = relocateDirectory;
                if (string.IsNullOrWhiteSpace(scanDir) && chooseRelocateDirectory != null)
                    scanDir = await chooseRelocateDirectory(summary).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(scanDir))
                {
                    var dir = scanDir!;
                    var onlyIds = summary.CreatedIds;
                    relocation = await Task.Run(() => _store.RelocateMissing(new[] { dir }, onlyIds), ct).ConfigureAwait(false);
                    msg += $"；扫描目录重绑定 {relocation.Relocated.Count} 条，仍丢失 {relocation.MissingRemaining} 条";
                }
                else
                {
                    msg += "；未选择扫描目录，缺失条目可稍后使用重定位按钮";
                }
            }

            DiagLog.Write($"backup import mode={mode} archive={archivePath} created={summary.Created} merged={summary.Merged} cleared={summary.ReplacedCleared} relocated={relocation?.Relocated.Count ?? 0}");
            return new ImportOutcome
            {
                Completed = true,
                Summary = summary,
                Relocation = relocation,
                Message = msg,
            };
        }
        catch (Exception ex)
        {
            DiagLog.Write("backup import failed: " + ex);
            return new ImportOutcome { Message = ex.Message };
        }
    }
}
