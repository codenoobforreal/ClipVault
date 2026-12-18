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

    /// <summary>放大后的视口缩略图条：仅覆盖 [rangeStart, rangeEnd] 区间，按 0.01 秒量化做缓存键。</summary>
    public static string RangeStripPath(string fingerprint, double rangeStart, double rangeEnd)
        => Path.Combine(AppPaths.ThumbsDir,
            $"{fingerprint}_view_{FormatRangeSeconds(rangeStart)}_{FormatRangeSeconds(rangeEnd)}{Suffix}");

    private static string FormatRangeSeconds(double seconds)
        => Math.Max(0, seconds).ToString("000000.00", CultureInfo.InvariantCulture);

    /// <summary>按可视区间重抽高分辨率缩略图条（同样 10 帧拼接，覆盖区间内均匀采样），缓存复用。</summary>
    public static async Task<string> EnsureRangeStripAsync(
        string ffmpegPath,
        string sourcePath,
        string fingerprint,
        double durationSeconds,
        double rangeStart,
        double rangeEnd,
        IMediaProcess? process = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(fingerprint))
            throw new InvalidOperationException("缺少内容指纹，无法生成视口缩略图条");
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new InvalidOperationException("未找到 ffmpeg.exe，无法生成视口缩略图条");

        double dur = durationSeconds > 0 ? durationSeconds : 0;
        double start = dur > 0 ? Math.Clamp(rangeStart, 0, dur) : Math.Max(0, rangeStart);
        double end = dur > 0 ? Math.Clamp(rangeEnd, 0, dur) : Math.Max(start, rangeEnd);
        start = Math.Round(start, 2);
        end = Math.Round(end, 2);
        if (end - start < 0.05) throw new ArgumentException("视口区间跨度必须大于 0", nameof(rangeEnd));
        if (dur > 0 && end > dur) end = Math.Round(dur, 2);
        if (end <= start) throw new ArgumentException("视口区间无效", nameof(rangeEnd));

        var outPath = RangeStripPath(fingerprint, start, end);
        if (IsUsableFile(outPath)) return outPath;

        var actualSource = PickSource(sourcePath, fingerprint);
        if (!File.Exists(actualSource))
            throw new FileNotFoundException("缩略图来源文件不存在", actualSource);

        double span = end - start;
        string startStr = start.ToString("0.###", CultureInfo.InvariantCulture);
        string spanStr = span.ToString("0.###", CultureInfo.InvariantCulture);
        double interval = Math.Max(0.04, span / StripFrames);
        string intervalStr = interval.ToString("0.####", CultureInfo.InvariantCulture);
        string filter = FormattableString.Invariant(
            $"fps=1/{intervalStr},scale={FrameWidth}:{FrameHeight}:force_original_aspect_ratio=decrease,pad={FrameWidth}:{FrameHeight}:(ow-iw)/2:(oh-ih)/2,tile={StripFrames}x1");

        using var temp = MediaTempFile.Beside(outPath);
        var args = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-ss", startStr, "-t", spanStr,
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
            throw new InvalidOperationException("视口缩略图条生成失败：" + ex.Message, ex);
        }
        if (!IsUsableFile(temp.TempPath))
            throw new InvalidOperationException($"视口缩略图条生成失败：输出无效（ffmpeg 退出码 {res.ExitCode}）");

        temp.Commit();
        return outPath;
    }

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
