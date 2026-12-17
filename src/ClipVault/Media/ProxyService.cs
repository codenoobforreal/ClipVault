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
        if (IsUsableFile(outPath)) return outPath;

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

        var res = await _process.RunAsync(_ffmpegPath, args, durationSeconds, onProgress, ct).ConfigureAwait(false);
        res.EnsureSuccess();
        if (!IsUsableFile(temp.TempPath))
            throw new InvalidOperationException($"代理生成未产生有效文件（ffmpeg 退出码 {res.ExitCode}）");

        temp.Commit();
        progress?.Report(new ProxyProgress { Fraction = 1, OutSeconds = res.OutSeconds, Speed = res.Speed });
        return outPath;
    }
}
