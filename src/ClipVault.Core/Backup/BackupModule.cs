using ClipVault.Library;

namespace ClipVault.Backup;

public sealed class ImportOutcome
{
    public bool Completed { get; init; }
    public BackupImportSummary? Summary { get; init; }
    public RelocationResult? Relocation { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>备份 module：独占导出备份包与导入重建；导入后缺失的新原片优先使用显式扫描目录，否则经 chooseRelocateDirectory 询问，选定后按内容指纹重定位缺失的新条目，否则保留缺失供后续重定位按钮使用；视图只负责选择、确认与展示。</summary>
public sealed class BackupModule
{
    private readonly LibraryStore _store;
    private readonly AssetStore _assets;

    public BackupModule(LibraryStore store, AssetStore assets)
    {
        _store = store;
        _assets = assets;
    }

    public Task<BackupExportResult> ExportBackupAsync(string outputPath, CancellationToken ct = default)
        => Task.Run(() => BackupService.Export(_store, outputPath, _assets), ct);

    public static string DescribeImport(ImportMode mode, BackupImportSummary summary)
    {
        var msg = $"备份导入完成（{(mode == ImportMode.Replace ? "重建" : "合并")}）：" +
            $"备份 {summary.TotalInBackup} 条，新增 {summary.Created} 条，合并 {summary.Merged} 条";
        msg += (mode == ImportMode.Replace ? $"，已清空 {summary.ReplacedCleared} 条旧条目" : "") +
            $"，当前缺失 {summary.MissingCount} 条";
        if (summary.Warnings.Count > 0) msg += DescribeWarnings(summary.Warnings);
        return msg;
    }

    /// <summary>导入丢弃了哪些字段：逐条列出条目、字段与原因，让用户知道丢了什么。</summary>
    public static string DescribeWarnings(IReadOnlyList<MetadataImportWarning> warnings)
    {
        if (warnings.Count == 0) return "";
        var msg = $"，{warnings.Count} 处字段被丢弃：";
        for (int i = 0; i < warnings.Count; i++)
        {
            MetadataImportWarning warning = warnings[i];
            string target = string.IsNullOrWhiteSpace(warning.EntryCode) ? "无编号条目" : $"条目 {warning.EntryCode}";
            string value = string.IsNullOrWhiteSpace(warning.RawValue) ? "" : $"（原值「{warning.RawValue}」）";
            msg += $"{(i == 0 ? "" : "；")}{target} 的{warning.FieldLabel}{value}：{warning.Reason}";
        }
        return msg;
    }

    public async Task<ImportOutcome> ImportRebuildAsync(
        string archivePath,
        ImportMode mode,
        string? relocateDirectory = null,
        Func<BackupImportSummary, Task<string?>>? chooseRelocateDirectory = null,
        CancellationToken ct = default)
    {
        try
        {
            var summary = await Task.Run(() => BackupService.Import(_store, archivePath, _assets, mode), ct).ConfigureAwait(false);
            var msg = DescribeImport(mode, summary);
            RelocationResult? relocation = null;
            if (summary.MissingCreatedIds.Count > 0)
            {
                string? scanDir = relocateDirectory;
                if (string.IsNullOrWhiteSpace(scanDir) && chooseRelocateDirectory != null)
                    scanDir = await chooseRelocateDirectory(summary).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(scanDir))
                    msg += "；未选择扫描目录，缺失条目可稍后使用重定位按钮";
                else
                {
                    relocation = await Task.Run(() => _store.RelocateMissing([scanDir!], summary.CreatedIds), ct)
                        .ConfigureAwait(false);
                    msg += $"；扫描目录重绑定 {relocation.Relocated.Count} 条，仍丢失 {relocation.MissingRemaining} 条";
                }
            }
            DiagLog.Write(
                $"backup import mode={mode} archive={archivePath} created={summary.Created} merged={summary.Merged} " +
                $"cleared={summary.ReplacedCleared} relocated={relocation?.Relocated.Count ?? 0}");
            return new ImportOutcome { Completed = true, Summary = summary, Relocation = relocation, Message = msg };
        }
        catch (Exception ex)
        {
            DiagLog.Write("backup import failed: " + ex);
            return new ImportOutcome { Message = ex.Message };
        }
    }
}
