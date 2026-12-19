namespace ClipVault.Library;

/// <summary>导出自动入库编排：合并输出文件经入库 module 探测入库，并继承来源条目的描述性元数据。</summary>
public sealed class ExportIngestService
{
    private readonly LibraryStore _store;
    private readonly LibraryIntake _intake;

    public ExportIngestService(LibraryStore store, LibraryIntake intake)
    {
        _store = store;
        _intake = intake;
    }

    public async Task<ExportIngestOutcome> IngestMergedOutputAsync(
        string outputPath, long? sourceEntryId, string? sourcePath = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath) || !File.Exists(outputPath))
            return new ExportIngestOutcome { Message = "导出文件不存在，无法自动入库：" + outputPath };
        long? source = sourceEntryId ?? _store.FindEntryIdByPath(sourcePath);
        try
        {
            var outcome = await _intake.IngestAsync([outputPath], ct).ConfigureAwait(false);
            if (outcome.Items.Count == 0 || !outcome.Items[0].Ingested)
            {
                string error = outcome.Errors.Count > 0 ? outcome.Errors[0] : "入库未完成";
                return new ExportIngestOutcome { Message = "自动入库失败：" + error };
            }
            var item = outcome.Items[0];
            if (item.Created && source is long sid)
                _store.InheritExportMetadata(sid, item.EntryId, "（合并）");
            string message = item.Created
                ? $"导出文件已自动入库为新条目（id={item.EntryId}），继承来源标题/演员/导演/类别/系列/出版商/备注"
                : $"导出文件已在媒体库中（id={item.EntryId}），未重复创建条目";
            DiagLog.Write($"export auto-ingest: entry={item.EntryId} created={item.Created} source={source} path={outputPath}");
            return new ExportIngestOutcome
            {
                AutoIngested = true,
                EntryId = item.EntryId,
                Created = item.Created,
                Message = message,
            };
        }
        catch (Exception ex)
        {
            DiagLog.Write("export auto-ingest failed: " + ex);
            return new ExportIngestOutcome { Message = "自动入库失败：" + ex.Message };
        }
    }
}
