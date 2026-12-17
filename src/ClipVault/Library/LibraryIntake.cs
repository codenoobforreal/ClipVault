using ClipVault.Media;

namespace ClipVault.Library;

/// <summary>单个原片的入库结果（含探测结果与内容指纹，供调用方复用而不再重复探测）。</summary>
public sealed class IngestFileOutcome
{
    public string Path { get; init; } = "";
    public bool Ingested { get; init; }
    public long EntryId { get; init; }
    public bool Created { get; init; }
    public LibraryEntry? Entry { get; init; }
    public MediaInfo? MediaInfo { get; init; }
    public string Fingerprint { get; init; } = "";
    /// <summary>该文件的错误或警告文本（空串表示无）。</summary>
    public string Error { get; init; } = "";
}

/// <summary>一次入库的结果集合：Items 与输入路径顺序一致。</summary>
public sealed class IngestOutcome
{
    public List<IngestFileOutcome> Items { get; } = new();
    public int CreatedCount => Items.Count(i => i.Ingested && i.Created);
    public int ExistingCount => Items.Count(i => i.Ingested && !i.Created);
    public List<string> Errors => Items.Where(i => i.Error.Length > 0).Select(i => i.Error).ToList();

    /// <summary>按导入顺序返回已入库条目的结果（供视图层与既有调用方使用）。</summary>
    public List<IngestResult> ToIngestResults()
        => Items.Where(i => i.Ingested)
                .Select(i => new IngestResult
                {
                    EntryId = i.EntryId,
                    Created = i.Created,
                    Entry = i.Entry ?? new LibraryEntry { Id = i.EntryId },
                })
                .ToList();
}

/// <summary>
/// 入库 module：校验原片 → 探测技术参数 → 计算内容指纹 → 按路径 / 内容指纹复用或新建条目 → 回填并同步 FTS。
/// 单条与批量共用 IngestAsync；重新探测原片并回填技术参数也归本 module。
/// 探测通过 IMediaProcess seam 注入（生产为 SystemMediaProcess，自测可注入 fake）。
/// </summary>
public sealed class LibraryIntake
{
    private const int MaxProbeConcurrency = 4;

    private readonly LibraryStore _store;
    private readonly string _ffprobePath;
    private readonly IMediaProcess _process;

    public LibraryIntake(LibraryStore store, string ffprobePath, IMediaProcess? process = null)
    {
        _store = store;
        _ffprobePath = ffprobePath ?? "";
        _process = process ?? SystemMediaProcess.Instance;
    }

    public async Task<IngestOutcome> IngestAsync(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var outcome = new IngestOutcome();
        var inputs = paths?.ToList() ?? new List<string>();
        if (inputs.Count == 0) return outcome;

        // 1. 校验并规范化原片路径
        var slots = new List<Slot>(inputs.Count);
        var valid = new List<Slot>();
        foreach (var raw in inputs)
        {
            var slot = new Slot { RawPath = raw ?? "" };
            slots.Add(slot);
            try
            {
                if (string.IsNullOrWhiteSpace(slot.RawPath)) throw new ArgumentException("路径为空");
                slot.Path = Path.GetFullPath(slot.RawPath);
                if (!File.Exists(slot.Path))
                {
                    slot.Error = $"{Path.GetFileName(slot.Path)}：文件不存在";
                    continue;
                }
                valid.Add(slot);
            }
            catch (Exception ex)
            {
                slot.Error = $"{Path.GetFileName(slot.RawPath)}：{ex.Message}";
            }
        }

        // 2. 并行探测技术参数 + 计算内容指纹（最多 4 路）
        using (var gate = new SemaphoreSlim(MaxProbeConcurrency))
        {
            var tasks = valid.Select(async slot =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    slot.Info = await ProbeAsync(slot, ct).ConfigureAwait(false);
                    try
                    {
                        string path = slot.Path;
                        slot.Fingerprint = await Task.Run(() => Fingerprint.ComputeQuick(path), ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        DiagLog.Write($"intake fingerprint failed: {slot.Path}: {ex.Message}");
                        string fpError = $"{Path.GetFileName(slot.Path)}：{ex.Message}";
                        slot.Error = slot.Error.Length > 0 ? slot.Error + "；" + fpError : fpError;
                        slot.FingerprintFailed = true;
                    }
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        // 3. 写入媒体库（单事务；探测失败仍入库，内容指纹失败不入库）
        var candidates = valid.Where(s => !s.FingerprintFailed && s.Fingerprint.Length > 0).ToList();
        if (candidates.Count > 0)
        {
            var items = candidates.Select(s => new IngestBatchItem
            {
                Path = s.Path,
                Info = s.Info,
                Fingerprint = s.Fingerprint,
            }).ToList();
            List<IngestResult>? results = null;
            try
            {
                results = await Task.Run(() => _store.IngestPrepared(items)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DiagLog.Write("intake store failed: " + ex);
                foreach (var slot in candidates)
                {
                    string storeError = $"{Path.GetFileName(slot.Path)}：{ex.Message}";
                    slot.Error = slot.Error.Length > 0 ? slot.Error + "；" + storeError : storeError;
                }
            }
            if (results != null)
            {
                for (int i = 0; i < candidates.Count && i < results.Count; i++)
                    candidates[i].Result = results[i];
            }
        }

        // 4. 按输入顺序组装结果
        foreach (var slot in slots)
        {
            outcome.Items.Add(new IngestFileOutcome
            {
                Path = slot.Path.Length > 0 ? slot.Path : slot.RawPath,
                Ingested = slot.Result != null,
                EntryId = slot.Result?.EntryId ?? 0,
                Created = slot.Result?.Created ?? false,
                Entry = slot.Result?.Entry,
                MediaInfo = slot.Info,
                Fingerprint = slot.Fingerprint,
                Error = slot.Error,
            });
        }
        return outcome;
    }

    /// <summary>重新探测原片并回填技术参数；失败时返回带错误文本的结果。</summary>
    public async Task<IngestFileOutcome> ReprobeAsync(long entryId, string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return new IngestFileOutcome { Path = filePath ?? "", Error = "原片不存在，无法重新探测：" + filePath };
        if (_ffprobePath.Length == 0)
            return new IngestFileOutcome { Path = filePath, Error = "未找到 ffprobe.exe，无法重新探测" };
        try
        {
            var info = await MediaProbe.ProbeAsync(_ffprobePath, filePath, _process, ct).ConfigureAwait(false);
            string fp = await Task.Run(() => Fingerprint.ComputeQuick(filePath), ct).ConfigureAwait(false);
            await Task.Run(() => _store.UpdateTechnical(entryId, filePath, info, fp), ct).ConfigureAwait(false);
            return new IngestFileOutcome
            {
                Path = filePath,
                Ingested = true,
                EntryId = entryId,
                MediaInfo = info,
                Fingerprint = fp,
            };
        }
        catch (Exception ex)
        {
            return new IngestFileOutcome { Path = filePath, EntryId = entryId, Error = "重新探测失败：" + ex.Message };
        }
    }

    /// <summary>把本地文件关联到已有条目（含无原片的占位条目）：探测 + 指纹 + 回填一次完成。</summary>
    public async Task<IngestFileOutcome> AttachAsync(long entryId, string path, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new IngestFileOutcome { Path = path ?? "", EntryId = entryId, Error = "原片不存在，无法关联：" + path };
        try
        {
            var info = await MediaProbe.ProbeAsync(_ffprobePath, path, _process, ct).ConfigureAwait(false);
            string fp = await Task.Run(() => Fingerprint.ComputeQuick(path), ct).ConfigureAwait(false);
            await Task.Run(() => _store.LinkFile(entryId, path, info, fp), ct).ConfigureAwait(false);
            return new IngestFileOutcome
            {
                Path = path,
                Ingested = true,
                EntryId = entryId,
                MediaInfo = info,
                Fingerprint = fp,
            };
        }
        catch (Exception ex)
        {
            DiagLog.Write($"library attach failed: id={entryId} path={path}: {ex}");
            return new IngestFileOutcome { Path = path, EntryId = entryId, Error = "关联原片失败：" + ex.Message };
        }
    }

    private async Task<MediaInfo?> ProbeAsync(Slot slot, CancellationToken ct)
    {
        if (_ffprobePath.Length == 0)
        {
            slot.Error = $"{Path.GetFileName(slot.Path)}：未找到 ffprobe.exe，技术参数未回填";
            return null;
        }
        try
        {
            return await MediaProbe.ProbeAsync(_ffprobePath, slot.Path, _process, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DiagLog.Write($"library probe failed: {slot.Path}: {ex.Message}");
            slot.Error = $"{Path.GetFileName(slot.Path)}：探测失败 {ex.Message}";
            return null;
        }
    }

    private sealed class Slot
    {
        public string RawPath { get; init; } = "";
        public string Path { get; set; } = "";
        public MediaInfo? Info { get; set; }
        public string Fingerprint { get; set; } = "";
        public string Error { get; set; } = "";
        public bool FingerprintFailed { get; set; }
        public IngestResult? Result { get; set; }
    }
}
