using System.Globalization;

namespace ClipVault.Media;

/// <summary>
/// 时间轴缩略图条：FFmpeg 预抽 10 帧并横向拼成一张 JPG，缓存到 thumbs/&lt;内容指纹&gt;_strip.jpg。
/// 缓存命中直接复用；有可用代理时优先从代理抽帧（更快），否则读原片。
/// </summary>
public static class ThumbnailService
{
    public const int StripFrames = 10;
    public const int FrameWidth = 160;
    public const int FrameHeight = 90;
    public const string Suffix = "_strip.jpg";
    private const long MinUsableBytes = 500;

    public static string StripPath(string fingerprint)
        => Path.Combine(AppPaths.ThumbsDir, $"{fingerprint}{Suffix}");

    public static bool IsUsableFile(string path) => MediaFiles.IsUsable(path, MinUsableBytes);

    /// <summary>已有可用代理时作为抽帧来源（480p/720p/1080p 任一），否则原片。</summary>
    public static string PickSource(string originalPath, string fingerprint)
    {
        foreach (var h in new[] { 480, 720, 1080 })
        {
            var proxy = ProxyService.ProxyPath(fingerprint, h);
            if (ProxyService.IsUsableFile(proxy)) return proxy;
        }
        return originalPath;
    }

    public static async Task<string> EnsureStripAsync(
        string ffmpegPath,
        string sourcePath,
        string fingerprint,
        double durationSeconds,
        IMediaProcess? process = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(fingerprint))
            throw new InvalidOperationException("缺少内容指纹，无法生成缩略图条");
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new InvalidOperationException("未找到 ffmpeg.exe，无法生成缩略图条");

        var outPath = StripPath(fingerprint);
        if (IsUsableFile(outPath)) return outPath;

        var actualSource = PickSource(sourcePath, fingerprint);
        if (!File.Exists(actualSource))
            throw new FileNotFoundException("缩略图来源文件不存在", actualSource);

        double dur = durationSeconds > 0 ? durationSeconds : 10;
        double interval = Math.Max(0.04, dur / StripFrames);
        string intervalStr = interval.ToString("0.####", CultureInfo.InvariantCulture);
        string filter = FormattableString.Invariant(
            $"fps=1/{intervalStr},scale={FrameWidth}:{FrameHeight}:force_original_aspect_ratio=decrease,pad={FrameWidth}:{FrameHeight}:(ow-iw)/2:(oh-ih)/2,tile={StripFrames}x1");

        using var temp = MediaTempFile.Beside(outPath);
        var args = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-i", actualSource,
            "-vf", filter,
            "-frames:v", "1", "-q:v", "4",
            temp.TempPath,
        };

        var res = await (process ?? SystemMediaProcess.Instance)
            .RunAsync(ffmpegPath, args, ct: ct).ConfigureAwait(false);
        try
        {
            res.EnsureSuccess();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException("缩略图条生成失败：" + ex.Message, ex);
        }
        if (!IsUsableFile(temp.TempPath))
            throw new InvalidOperationException($"缩略图条生成失败：输出无效（ffmpeg 退出码 {res.ExitCode}）");

        temp.Commit();
        return outPath;
    }
}
