namespace ClipVault.Media;

public sealed class ProxyProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public double Speed { get; init; }
}

// 720p/1080p/480p 代理生成：H.264 + AAC、MP4 faststart、-vf scale=-2:h；输出 proxies/<指纹>_<高度>p.mp4，先写 .part 再原子改名，避免半成品被当缓存命中。
public sealed class ProxyService
{
    private const long MinUsableBytes = 1024;
    private const long MillisecondsPerDay = 86_400_000L;
    public const int MaxCachedProxies = 200;
    public const int ProxyTtlDays = 7;

    // 只清理缓存文件（proxies/），按最近使用 LRU 与 7 天保留期淘汰；不触碰媒体库数据。
    public static void PruneCache(string? directory = null, Func<DateTimeOffset>? clock = null)
    {
        try
        {
            string dir = directory ?? MediaCache.ProxiesDirectory;
            if (!Directory.Exists(dir)) return;
            long cutoff = (clock ?? (() => DateTimeOffset.UtcNow))().ToUnixTimeMilliseconds() - ProxyTtlDays * MillisecondsPerDay;
            foreach (string stale in Directory.GetFiles(dir, "*_*p.mp4")
                .Where(f => new DateTimeOffset(File.GetLastAccessTimeUtc(f)).ToUnixTimeMilliseconds() < cutoff))
                TryDeleteFile(stale);
            var remaining = Directory.GetFiles(dir, "*_*p.mp4");
            if (remaining.Length > MaxCachedProxies)
                foreach (string stale in remaining
                    .OrderByDescending(File.GetLastAccessTimeUtc)
                    .Skip(MaxCachedProxies))
                    TryDeleteFile(stale);
        }
        catch
        {
            /* 缓存清理失败不影响代理使用 */
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            /* 单个缓存删除失败不影响其他条目 */
        }
    }

    private readonly string _ffmpegPath;
    private readonly IMediaProcess _process;
    private readonly string _proxiesDirectory;

    public ProxyService(string ffmpegPath, IMediaProcess? process = null, string? proxiesDirectory = null)
    {
        _ffmpegPath = ffmpegPath;
        _process = process ?? SystemMediaProcess.Instance;
        _proxiesDirectory = proxiesDirectory ?? MediaCache.ProxiesDirectory;
    }

    public static string ProxyPath(string fingerprint, int height, string? directory = null) => Path.Combine(directory ?? MediaCache.ProxiesDirectory, $"{fingerprint}_{height}p.mp4");
    public static bool IsUsableFile(string path) => MediaFiles.IsUsable(path, MinUsableBytes);

    public async Task<string> EnsureProxyAsync(
        string sourcePath,
        string fingerprint,
        int height,
        double durationSeconds,
        IProgress<ProxyProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_ffmpegPath) || !File.Exists(_ffmpegPath)) throw new InvalidOperationException("未找到 ffmpeg.exe");
        var outPath = ProxyPath(fingerprint, height, _proxiesDirectory);
        if (IsUsableFile(outPath))
        {
            File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
            PruneCache();
            return outPath;
        }
        using var temp = MediaTempFile.Beside(outPath);
        IReadOnlyList<string> args =
        [
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", sourcePath, "-map", "0:v:0", "-map", "0:a:0?", "-vf", $"scale=-2:{height}",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k",
            "-movflags", "+faststart", "-progress", "pipe:1", "-nostats", temp.TempPath,
        ];
        Action<MediaProgress>? onProgress = progress == null
            ? null
            : p => progress.Report(new ProxyProgress
            {
                Fraction = p.Fraction,
                OutSeconds = p.OutSeconds,
                Speed = p.Speed,
            });
        // 真实 FFmpeg 走 BelowNormal：后台生成不与播放/界面抢 CPU；假 adapter 仍走统一 seam
        var res = await SystemMediaProcess.RunWithProcessAsync(_process, _ffmpegPath, args, durationSeconds, onProgress, ct).ConfigureAwait(false);
        res.EnsureSuccess();
        if (!IsUsableFile(temp.TempPath)) throw new InvalidOperationException($"代理生成未产生有效文件（ffmpeg 退出码 {res.ExitCode}）");
        temp.Commit();
        File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
        PruneCache();
        progress?.Report(new ProxyProgress
        {
            Fraction = 1,
            OutSeconds = res.OutSeconds,
            Speed = res.Speed,
        });
        return outPath;
    }
}
