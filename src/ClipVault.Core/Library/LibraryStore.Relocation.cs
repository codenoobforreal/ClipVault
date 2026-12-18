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
    /// <summary>
    /// 扫描重定位（完整操作）：刷新文件状态 → 取丢失条目 → 扫描目录（null 表示媒体库历史目录），
    /// 先按文件大小筛候选，再比对内容指纹，命中后把丢失条目重新关联到移动/改名后的原片，
    /// 结束后再刷新状态并返回结果与剩余缺失数。
    /// </summary>
    public RelocationResult RelocateMissing(
        IEnumerable<string>? directories = null,
        IReadOnlyCollection<long>? onlyEntryIds = null,
        IProgress<RelocationProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var result = new RelocationResult();

        RefreshFileStatuses();
        var missing = GetMissingEntries(onlyEntryIds);
        if (missing.Count == 0)
        {
            result.MissingRemaining = CountMissing();
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        // 按文件大小分桶：只有大小相同的候选才计算内容指纹
        var bySize = new Dictionary<long, List<LibraryEntry>>();
        foreach (var e in missing)
        {
            if (e.FileSize <= 0 || string.IsNullOrWhiteSpace(e.Fingerprint)) continue;
            if (!bySize.TryGetValue(e.FileSize, out var list))
            {
                list = new List<LibraryEntry>();
                bySize[e.FileSize] = list;
            }
            list.Add(e);
        }

        var dirs = (directories ?? GetHistoricalDirectories())
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => { try { return Path.GetFullPath(d); } catch { return ""; } })
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remainingEntries = bySize.Values.Sum(l => l.Count);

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
                var opts = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };
                files = Directory.EnumerateFiles(dir, "*", opts);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"无法扫描目录 {dir}：{ex.Message}");
                continue;
            }

            IEnumerator<string>? enumerator = null;
            try
            {
                enumerator = files.GetEnumerator();
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    bool moved;
                    try
                    {
                        moved = enumerator.MoveNext();
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add($"扫描中断（{dir}）：{ex.Message}");
                        break;
                    }
                    if (!moved) break;

                    var file = enumerator.Current;
                    if (!seenFiles.Add(file)) continue;
                    result.ScannedFiles++;

                    long len;
                    try { len = new FileInfo(file).Length; }
                    catch { continue; }

                    if (!bySize.TryGetValue(len, out var candidates) || candidates.Count == 0)
                    {
                        if ((result.ScannedFiles & 0xFF) == 0)
                            progress?.Report(new RelocationProgress
                            {
                                CurrentDirectory = dir,
                                ScannedFiles = result.ScannedFiles,
                                SizeCandidates = result.SizeCandidates,
                                Relocated = result.Relocated.Count,
                            });
                        continue;
                    }

                    result.SizeCandidates++;
                    string fp;
                    try
                    {
                        fp = Media.Fingerprint.ComputeQuick(file, ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        result.Errors.Add($"读取失败 {file}：{ex.Message}");
                        continue;
                    }

                    var hit = candidates.FirstOrDefault(c =>
                        string.Equals(c.Fingerprint, fp, StringComparison.OrdinalIgnoreCase));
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

                    progress?.Report(new RelocationProgress
                    {
                        CurrentDirectory = dir,
                        ScannedFiles = result.ScannedFiles,
                        SizeCandidates = result.SizeCandidates,
                        Relocated = result.Relocated.Count,
                    });

                    if (remainingEntries <= 0) break;
                }
            }
            finally
            {
                enumerator?.Dispose();
            }

            if (remainingEntries <= 0) break;
        }

        RefreshFileStatuses();
        result.MissingRemaining = CountMissing();
        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }
}
