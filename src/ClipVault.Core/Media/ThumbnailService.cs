using System.Globalization;

namespace ClipVault.Media;

// 时间轴缩略图条：FFmpeg 预抽 10 帧横向拼成一张 JPG，缓存到 thumbs/<内容指纹>_strip.jpg；有可用代理时优先从代理抽帧。
public static class ThumbnailService
{
    public const int StripFrames = 10, FrameWidth = 160, FrameHeight = 90, MaxRangeStrips = 50;
    public const string Suffix = "_strip.jpg";
    private const long MinUsableBytes = 500;
    private static readonly int[] ProxyHeights = [480, 720, 1080];

    public static string StripPath(string fingerprint, string? directory = null) => Path.Combine(directory ?? MediaCache.ThumbsDirectory, $"{fingerprint}{Suffix}");

    // 放大后的视口缩略图条：覆盖 [rangeStart, rangeEnd]，按 0.01 秒量化做缓存键。
    public static string RangeStripPath(string fingerprint, double rangeStart, double rangeEnd, string? directory = null) =>
        Path.Combine(directory ?? MediaCache.ThumbsDirectory, $"{fingerprint}_view_{FormatRangeSeconds(rangeStart)}_{FormatRangeSeconds(rangeEnd)}{Suffix}");

    private static string FormatRangeSeconds(double seconds) => Math.Max(0, seconds).ToString("000000.00", CultureInfo.InvariantCulture);

    public static void PruneRangeStrips(string? directory = null)
    {
        try
        {
            string dir = directory ?? MediaCache.ThumbsDirectory;
            if (!Directory.Exists(dir)) return;
            var files = Directory.GetFiles(dir, "*_view_*_strip.jpg");
            if (files.Length > MaxRangeStrips)
                foreach (string stale in files.OrderByDescending(File.GetLastAccessTimeUtc).Skip(MaxRangeStrips)) MediaFiles.TryDelete(stale);
        }
        catch
        {
            /* 缓存清理失败不影响缩略图使用 */
        }
    }

    public static async Task<string> EnsureRangeStripAsync(string ffmpegPath, string sourcePath, string fingerprint, double durationSeconds,
        double rangeStart, double rangeEnd, IMediaProcess? process = null, string? directory = null, CancellationToken ct = default)
    {
        ValidateInputs(ffmpegPath, fingerprint, "视口缩略图条");
        double dur = durationSeconds > 0 ? durationSeconds : 0;
        double rawStart = dur > 0 ? Math.Clamp(rangeStart, 0, dur) : Math.Max(0, rangeStart);
        double rawEnd = dur > 0 ? Math.Clamp(rangeEnd, 0, dur) : Math.Max(rawStart, rangeEnd);
        double start = Math.Round(rawStart, 2);
        double end = Math.Round(rawEnd, 2);
        if (end - start < 0.05) throw new ArgumentException("视口区间跨度必须大于 0", nameof(rangeEnd));
        if (dur > 0 && end > dur) end = Math.Round(dur, 2);
        if (end <= start) throw new ArgumentException("视口区间无效", nameof(rangeEnd));

        var outPath = RangeStripPath(fingerprint, start, end, directory);
        if (IsUsableFile(outPath)) return TouchRangeStrip(outPath);
        var actualSource = ResolveSource(sourcePath, fingerprint);
        double span = end - start;
        string startStr = start.ToString("0.###", CultureInfo.InvariantCulture);
        string spanStr = span.ToString("0.###", CultureInfo.InvariantCulture);
        string intervalStr = Math.Max(0.04, span / StripFrames).ToString("0.####", CultureInfo.InvariantCulture);
        using var temp = MediaTempFile.Beside(outPath);
        IReadOnlyList<string> args =
        [
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-ss", startStr, "-t", spanStr, "-i", actualSource,
            "-vf", TileFilter(intervalStr), "-frames:v", "1", "-q:v", "4", temp.TempPath,
        ];
        await CommitStripAsync(process, ffmpegPath, args, temp, "视口缩略图条生成失败：", ct).ConfigureAwait(false);
        return TouchRangeStrip(outPath);
    }

    private static string TouchRangeStrip(string outPath)
    {
        File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
        PruneRangeStrips();
        return outPath;
    }

    public static bool IsUsableFile(string path) => MediaFiles.IsUsable(path, MinUsableBytes);

    // 渐进式生成整片缩略图条（仅进入剪辑台后调用）：单帧用输入侧 -ss 快速定位并逐帧回调，全部完成后拼接提交。
    public static async Task<string> EnsureStripProgressiveAsync(string ffmpegPath, string sourcePath, string fingerprint, double durationSeconds,
        Func<int, string, Task>? onFrameReady = null, IMediaProcess? process = null, string? directory = null, CancellationToken ct = default)
    {
        ValidateInputs(ffmpegPath, fingerprint, "缩略图条");
        var outPath = StripPath(fingerprint, directory);
        if (IsUsableFile(outPath)) return outPath;
        var actualSource = ResolveSource(sourcePath, fingerprint);
        double dur = durationSeconds > 0 ? durationSeconds : 10;
        if (Path.GetDirectoryName(outPath) is { Length: > 0 } outDir) Directory.CreateDirectory(outDir);
        string frameDir = Path.Combine(Path.GetTempPath(), "clipvault-thumbs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(frameDir);
        try
        {
            var framePaths = new string[StripFrames];
            for (int k = 0; k < StripFrames; k++)
            {
                ct.ThrowIfCancellationRequested();
                double sampleTime = Math.Clamp((k + 0.5) * dur / StripFrames, 0, Math.Max(0, dur - 0.001));
                string framePath = Path.Combine(frameDir, $"frame_{k:00}.jpg");
                IReadOnlyList<string> args =
                [
                    "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                    "-ss", sampleTime.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", actualSource, "-frames:v", "1", "-vf", ScaleFilter, "-q:v", "4", framePath,
                ];
                var res = await SystemMediaProcess.RunWithProcessAsync(process, ffmpegPath, args, ct: ct).ConfigureAwait(false);
                EnsureOk(res, $"缩略图条第 {k + 1} 帧生成失败：");
                if (!File.Exists(framePath) || new FileInfo(framePath).Length == 0)
                    throw new InvalidOperationException($"缩略图条第 {k + 1} 帧生成失败：输出为空");
                framePaths[k] = framePath;
                if (onFrameReady != null) await onFrameReady(k, framePath).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            using var temp = MediaTempFile.Beside(outPath);
            IReadOnlyList<string> composeArgs =
            [
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                .. framePaths.SelectMany(p => new[] { "-i", p }),
                "-filter_complex", $"hstack=inputs={StripFrames}", "-frames:v", "1", "-q:v", "4", temp.TempPath,
            ];
            await CommitStripAsync(process, ffmpegPath, composeArgs, temp, "缩略图条拼接失败：", ct, "缩略图条生成失败：").ConfigureAwait(false);
            return outPath;
        }
        finally
        {
            MediaFiles.TryDeleteDirectory(frameDir);
        }
    }

    public static string PickSource(string originalPath, string fingerprint, string? proxiesDirectory = null) =>
        ProxyHeights.Select(h => ProxyService.ProxyPath(fingerprint, h, proxiesDirectory)).FirstOrDefault(ProxyService.IsUsableFile) ?? originalPath;

    public static async Task<string> EnsureStripAsync(string ffmpegPath, string sourcePath, string fingerprint, double durationSeconds,
        IMediaProcess? process = null, string? directory = null, CancellationToken ct = default)
    {
        ValidateInputs(ffmpegPath, fingerprint, "缩略图条");
        var outPath = StripPath(fingerprint, directory);
        if (IsUsableFile(outPath)) return outPath;
        var actualSource = ResolveSource(sourcePath, fingerprint);
        double dur = durationSeconds > 0 ? durationSeconds : 10;
        string intervalStr = Math.Max(0.04, dur / StripFrames).ToString("0.####", CultureInfo.InvariantCulture);
        using var temp = MediaTempFile.Beside(outPath);
        IReadOnlyList<string> args = ["-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", actualSource,
            "-vf", TileFilter(intervalStr), "-frames:v", "1", "-q:v", "4", temp.TempPath];
        await CommitStripAsync(process, ffmpegPath, args, temp, "缩略图条生成失败：", ct).ConfigureAwait(false);
        return outPath;
    }

    private static void ValidateInputs(string ffmpegPath, string fingerprint, string what)
    {
        if (string.IsNullOrEmpty(fingerprint)) throw new InvalidOperationException($"缺少内容指纹，无法生成{what}");
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException($"未找到 ffmpeg.exe，无法生成{what}");
    }

    private static string ResolveSource(string sourcePath, string fingerprint)
    {
        var actualSource = PickSource(sourcePath, fingerprint);
        if (!File.Exists(actualSource)) throw new FileNotFoundException("缩略图来源文件不存在", actualSource);
        return actualSource;
    }

    private static async Task CommitStripAsync(
        IMediaProcess? process,
        string ffmpegPath,
        IReadOnlyList<string> args,
        MediaTempFile temp,
        string failurePrefix,
        CancellationToken ct,
        string? invalidPrefix = null)
    {
        var res = await SystemMediaProcess.RunWithProcessAsync(process, ffmpegPath, args, ct: ct).ConfigureAwait(false);
        EnsureOk(res, failurePrefix);
        if (!IsUsableFile(temp.TempPath))
            throw new InvalidOperationException($"{invalidPrefix ?? failurePrefix}输出无效（ffmpeg 退出码 {res.ExitCode}）");
        temp.Commit();
    }

    private static void EnsureOk(MediaProcessResult res, string prefix)
    {
        try
        {
            res.EnsureSuccess();
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(prefix + ex.Message, ex);
        }
    }

    private static string ScaleFilter =>
        FormattableString.Invariant(
            $"scale={FrameWidth}:{FrameHeight}:force_original_aspect_ratio=decrease,pad={FrameWidth}:{FrameHeight}:(ow-iw)/2:(oh-ih)/2");

    private static string TileFilter(string intervalStr) =>
        FormattableString.Invariant($"fps=1/{intervalStr},{ScaleFilter},tile={StripFrames}x1");
}
