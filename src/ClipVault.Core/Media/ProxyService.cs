namespace ClipVault.Media;

public sealed class ProxyProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public double Speed { get; init; }
}

/// <summary>
/// 720p/1080p/480p 代理生成：H.264 + AAC、MP4 faststart、-vf scale=-2:h。
/// 输出 proxies/&lt;指纹&gt;_&lt;高度&gt;p.mp4；先写 .part 临时文件再原子改名，避免半成品被当缓存命中。
/// </summary>
public sealed class ProxyService
{
    private const long MinUsableBytes = 1024;
    private const long MillisecondsPerDay = 86_400_000L;

    /// <summary>代理缓存上限 200 个 / 保留 7 天（按最近使用滚动），任一超限即淘汰。</summary>
    public const int MaxCachedProxies = 200;
    public const int ProxyTtlDays = 7;

    /// <summary>只清理缓存文件（proxies/），按最近使用 LRU 与 7 天保留期淘汰；不触碰媒体库数据。</summary>
    public static void PruneCache(string? directory = null, Func<DateTimeOffset>? clock = null)
    {
        try
        {
            string dir = directory ?? AppPaths.ProxiesDir;
            if (!Directory.Exists(dir)) return;
            long cutoff = ((clock ?? (() => DateTimeOffset.UtcNow))().ToUnixTimeMilliseconds()
                           - ProxyTtlDays * MillisecondsPerDay);
            var files = Directory.GetFiles(dir, "*_*p.mp4");
            var expired = files.Where(f => new DateTimeOffset(File.GetLastAccessTimeUtc(f)).ToUnixTimeMilliseconds() < cutoff);
            foreach (string stale in expired)
            {
                try { File.Delete(stale); }
                catch { /* 单个缓存删除失败不影响其他条目 */ }
            }
            var remaining = Directory.GetFiles(dir, "*_*p.mp4");
            if (remaining.Length <= MaxCachedProxies) return;
            foreach (string stale in remaining
                         .OrderByDescending(File.GetLastAccessTimeUtc)
                         .Skip(MaxCachedProxies))
            {
                try { File.Delete(stale); }
                catch { /* 单个缓存删除失败不影响其他条目 */ }
            }
        }
        catch
        {
            // 缓存清理失败不影响代理使用
        }
    }

    private readonly string _ffmpegPath;
    private readonly IMediaProcess _process;

    public ProxyService(string ffmpegPath, IMediaProcess? process = null)
    {
        _ffmpegPath = ffmpegPath;
        _process = process ?? SystemMediaProcess.Instance;
    }

    public static string ProxyPath(string fingerprint, int height)
        => Path.Combine(AppPaths.ProxiesDir, $"{fingerprint}_{height}p.mp4");

    public static bool IsUsableFile(string path) => MediaFiles.IsUsable(path, MinUsableBytes);

    public async Task<string> EnsureProxyAsync(
        string sourcePath,
        string fingerprint,
        int height,
        double durationSeconds,
        IProgress<ProxyProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_ffmpegPath) || !File.Exists(_ffmpegPath))
            throw new InvalidOperationException("未找到 ffmpeg.exe");

        var outPath = ProxyPath(fingerprint, height);
        if (IsUsableFile(outPath))
        {
            File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
            PruneCache();
            return outPath;
        }

        using var temp = MediaTempFile.Beside(outPath);
        var args = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-i", sourcePath,
            "-map", "0:v:0", "-map", "0:a:0?",
            "-vf", $"scale=-2:{height}",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "160k",
            "-movflags", "+faststart",
            "-progress", "pipe:1", "-nostats",
            temp.TempPath,
        };
        Action<MediaProgress>? onProgress = progress == null
            ? null
            : p => progress.Report(new ProxyProgress
            {
                Fraction = p.Fraction,
                OutSeconds = p.OutSeconds,
                Speed = p.Speed,
            });

        // 真实 FFmpeg 走 BelowNormal：后台生成不与播放/界面抢 CPU；假 adapter 仍走统一 seam
        var res = _process is SystemMediaProcess
            ? await SystemMediaProcess.RunPrioritizedAsync(
                _ffmpegPath, args, MediaProcessPriority.BelowNormal, durationSeconds, onProgress, ct).ConfigureAwait(false)
            : await _process.RunAsync(_ffmpegPath, args, durationSeconds, onProgress, ct).ConfigureAwait(false);
        res.EnsureSuccess();
        if (!IsUsableFile(temp.TempPath))
            throw new InvalidOperationException($"代理生成未产生有效文件（ffmpeg 退出码 {res.ExitCode}）");

        temp.Commit();
        File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
        PruneCache();
        progress?.Report(new ProxyProgress { Fraction = 1, OutSeconds = res.OutSeconds, Speed = res.Speed });
        return outPath;
    }
}
