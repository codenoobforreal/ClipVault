using System.Diagnostics;

namespace ClipVault.Library;

public sealed class RelocationProgress
{
    public string CurrentDirectory { get; init; } = "";
    public int ScannedFiles { get; init; }
    public int SizeCandidates { get; init; }
    public int Relocated { get; init; }
}

public sealed class RelocationItem
{
    public long EntryId { get; init; }
    public string OldPath { get; init; } = "";
    public string NewPath { get; init; } = "";
    public string Title { get; init; } = "";
}

public sealed class RelocationResult
{
    public List<RelocationItem> Relocated { get; } = new();
    public List<string> ScannedDirectories { get; } = new();
    public List<string> Errors { get; } = new();
    public int ScannedFiles { get; set; }
    public int SizeCandidates { get; set; }
    public int MissingRemaining { get; set; }
    public long ElapsedMs { get; set; }
}

public sealed partial class LibraryStore
{
    private static readonly EnumerationOptions ScanOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public RelocationResult RelocateMissing(
        IEnumerable<string>? directories = null,
        IReadOnlyCollection<long>? onlyEntryIds = null,
        IProgress<RelocationProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var result = new RelocationResult();
        RelocationResult Finish(bool refresh)
        {
            if (refresh) RefreshFileStatuses();
            result.MissingRemaining = CountMissing();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }
        RefreshFileStatuses();
        var missing = GetMissingEntries(onlyEntryIds);
        if (missing.Count == 0) return Finish(false);

        // 按文件大小分桶：只有大小相同的候选才计算内容指纹
        var bySize = missing
            .Where(e => e.FileSize > 0 && !string.IsNullOrWhiteSpace(e.Fingerprint))
            .GroupBy(e => e.FileSize)
            .ToDictionary(g => g.Key, g => g.ToList());
        var dirs = (directories ?? GetHistoricalDirectories())
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d =>
            {
                try
                {
                    return Path.GetFullPath(d);
                }
                catch
                {
                    return "";
                }
            })
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remainingEntries = bySize.Values.Sum(l => l.Count);
        void Report(string dir)
            => progress?.Report(new RelocationProgress
            {
                CurrentDirectory = dir,
                ScannedFiles = result.ScannedFiles,
                SizeCandidates = result.SizeCandidates,
                Relocated = result.Relocated.Count,
            });

        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(dir))
            {
                result.Errors.Add($"目录不存在：{dir}");
                continue;
            }
            result.ScannedDirectories.Add(dir);
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*", ScanOptions);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"无法扫描目录 {dir}：{ex.Message}");
                continue;
            }
            using var enumerator = files.GetEnumerator();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                bool moved = false;
                try
                {
                    moved = enumerator.MoveNext();
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"扫描中断（{dir}）：{ex.Message}");
                }
                if (!moved) break;

                var file = enumerator.Current;
                if (!seenFiles.Add(file)) continue;
                result.ScannedFiles++;
                long len;
                try
                {
                    len = new FileInfo(file).Length;
                }
                catch
                {
                    continue;
                }
                if (!bySize.TryGetValue(len, out var candidates) || candidates.Count == 0)
                {
                    if ((result.ScannedFiles & 0xFF) == 0) Report(dir);
                    continue;
                }
                result.SizeCandidates++;
                string? fp = null;
                try
                {
                    fp = Media.Fingerprint.ComputeQuick(file, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"读取失败 {file}：{ex.Message}");
                }
                if (fp == null) continue;
                var hit = candidates.FirstOrDefault(c => string.Equals(c.Fingerprint, fp, StringComparison.OrdinalIgnoreCase));
                if (hit == null) continue;
                try
                {
                    RelocateEntry(hit.Id, file);
                    result.Relocated.Add(new RelocationItem
                    {
                        EntryId = hit.Id,
                        OldPath = hit.FilePath,
                        NewPath = file,
                        Title = hit.TitleDisplay,
                    });
                    candidates.Remove(hit);
                    remainingEntries--;
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"更新条目 {hit.Id} 失败：{ex.Message}");
                }
                Report(dir);
                if (remainingEntries <= 0) break;
            }
            if (remainingEntries <= 0) break;
        }

        return Finish(true);
    }
}
