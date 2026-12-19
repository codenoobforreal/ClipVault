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
    /// <summary>放大视口区间条最多缓存 50 个视图，超出按最近使用 LRU 淘汰。</summary>
    public const int MaxRangeStrips = 50;
    private const long MinUsableBytes = 500;

    public static string StripPath(string fingerprint)
        => Path.Combine(AppPaths.ThumbsDir, $"{fingerprint}{Suffix}");

    /// <summary>放大后的视口缩略图条：仅覆盖 [rangeStart, rangeEnd] 区间，按 0.01 秒量化做缓存键。</summary>
    public static string RangeStripPath(string fingerprint, double rangeStart, double rangeEnd)
        => Path.Combine(AppPaths.ThumbsDir,
            $"{fingerprint}_view_{FormatRangeSeconds(rangeStart)}_{FormatRangeSeconds(rangeEnd)}{Suffix}");

    private static string FormatRangeSeconds(double seconds)
        => Math.Max(0, seconds).ToString("000000.00", CultureInfo.InvariantCulture);

    /// <summary>按最近使用淘汰超出 <see cref="MaxRangeStrips"/> 的视口区间条；只删缓存文件，不影响媒体库数据。</summary>
    public static void PruneRangeStrips(string? directory = null)
    {
        try
        {
            string dir = directory ?? AppPaths.ThumbsDir;
            if (!Directory.Exists(dir)) return;
            var files = Directory.GetFiles(dir, "*_view_*_strip.jpg");
            if (files.Length <= MaxRangeStrips) return;
            foreach (string stale in files.OrderByDescending(File.GetLastAccessTimeUtc).Skip(MaxRangeStrips))
            {
                try { File.Delete(stale); }
                catch { /* 单个缓存删除失败不影响其他条目 */ }
            }
        }
        catch
        {
            // 缓存清理失败不影响缩略图使用
        }
    }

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
        if (IsUsableFile(outPath))
        {
            File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
            PruneRangeStrips();
            return outPath;
        }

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
        File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
        PruneRangeStrips();
        return outPath;
    }

    public static bool IsUsableFile(string path) => MediaFiles.IsUsable(path, MinUsableBytes);

    /// <summary>
    /// 渐进式生成整片缩略图条（仅在进入剪辑台后调用）：按时间槽逐帧抽取并回调 <paramref name="onFrameReady"/>，
    /// 每帧就绪即可在时间轴显示；全部完成后把 10 帧拼成缓存条并原子提交，后续复用缓存。
    /// 单帧使用输入侧 -ss 快速定位（只解码目标附近），后台进程降为 BelowNormal 优先级，可取消。
    /// </summary>
    public static async Task<string> EnsureStripProgressiveAsync(
        string ffmpegPath,
        string sourcePath,
        string fingerprint,
        double durationSeconds,
        Func<int, string, Task>? onFrameReady = null,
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
        string? outDir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        string frameDir = Path.Combine(Path.GetTempPath(), "clipvault-thumbs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(frameDir);
        try
        {
            string filter = FormattableString.Invariant(
                $"scale={FrameWidth}:{FrameHeight}:force_original_aspect_ratio=decrease,pad={FrameWidth}:{FrameHeight}:(ow-iw)/2:(oh-ih)/2");
            var framePaths = new string[StripFrames];
            for (int k = 0; k < StripFrames; k++)
            {
                ct.ThrowIfCancellationRequested();
                double sampleTime = Math.Clamp((k + 0.5) * dur / StripFrames, 0, Math.Max(0, dur - 0.001));
                string timeStr = sampleTime.ToString("0.###", CultureInfo.InvariantCulture);
                string framePath = Path.Combine(frameDir, $"frame_{k:00}.jpg");
                var args = new[]
                {
                    "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                    "-ss", timeStr,
                    "-i", actualSource,
                    "-frames:v", "1",
                    "-vf", filter,
                    "-q:v", "4",
                    framePath,
                };
                var res = await RunThumbnailProcessAsync(process, ffmpegPath, args, ct).ConfigureAwait(false);
                try
                {
                    res.EnsureSuccess();
                }
                catch (InvalidOperationException ex)
                {
                    throw new InvalidOperationException($"缩略图条第 {k + 1} 帧生成失败：{ex.Message}", ex);
                }
                if (!File.Exists(framePath) || new FileInfo(framePath).Length == 0)
                    throw new InvalidOperationException($"缩略图条第 {k + 1} 帧生成失败：输出为空");
                framePaths[k] = framePath;
                if (onFrameReady != null) await onFrameReady(k, framePath).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            using var temp = MediaTempFile.Beside(outPath);
            var composeArgs = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            foreach (string framePath in framePaths)
            {
                composeArgs.Add("-i");
                composeArgs.Add(framePath);
            }
            composeArgs.AddRange(new[]
            {
                "-filter_complex", $"hstack=inputs={StripFrames}",
                "-frames:v", "1", "-q:v", "4",
                temp.TempPath,
            });
            var composeRes = await RunThumbnailProcessAsync(process, ffmpegPath, composeArgs, ct).ConfigureAwait(false);
            try
            {
                composeRes.EnsureSuccess();
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidOperationException("缩略图条拼接失败：" + ex.Message, ex);
            }
            if (!IsUsableFile(temp.TempPath))
                throw new InvalidOperationException($"缩略图条生成失败：输出无效（ffmpeg 退出码 {composeRes.ExitCode}）");
            temp.Commit();
            return outPath;
        }
        finally
        {
            try
            {
                if (Directory.Exists(frameDir)) Directory.Delete(frameDir, true);
            }
            catch
            {
                // 临时帧目录清理失败不影响已提交结果
            }
        }
    }

    /// <summary>缩略图抽帧/拼接统一走媒体进程 module：真实进程降为 BelowNormal，假 adapter 保持同 seam。</summary>
    private static async Task<MediaProcessResult> RunThumbnailProcessAsync(
        IMediaProcess? process,
        string ffmpegPath,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        if (process is null or SystemMediaProcess)
        {
            return await SystemMediaProcess.RunPrioritizedAsync(ffmpegPath, args, MediaProcessPriority.BelowNormal, ct: ct).ConfigureAwait(false);
        }
        return await process.RunAsync(ffmpegPath, args, ct: ct).ConfigureAwait(false);
    }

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

        var res = await RunThumbnailProcessAsync(process, ffmpegPath, args, ct).ConfigureAwait(false);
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
