using System.Diagnostics;
using System.Globalization;
using System.Text;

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

    public static string StripPath(string fingerprint)
        => Path.Combine(AppPaths.ThumbsDir, $"{fingerprint}{Suffix}");

    public static bool IsUsableFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists && fi.Length > 500;
        }
        catch
        {
            return false;
        }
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

        Directory.CreateDirectory(AppPaths.ThumbsDir);
        var tmpPath = Path.Combine(AppPaths.ThumbsDir, $"{fingerprint}{Suffix}.part-{Guid.NewGuid():N}.jpg");
        TryDelete(tmpPath);

        double dur = durationSeconds > 0 ? durationSeconds : 10;
        double interval = Math.Max(0.04, dur / StripFrames);
        string intervalStr = interval.ToString("0.####", CultureInfo.InvariantCulture);
        string filter = FormattableString.Invariant(
            $"fps=1/{intervalStr},scale={FrameWidth}:{FrameHeight}:force_original_aspect_ratio=decrease,pad={FrameWidth}:{FrameHeight}:(ow-iw)/2:(oh-ih)/2,tile={StripFrames}x1");

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[]
                 {
                     "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                     "-i", actualSource,
                     "-vf", filter,
                     "-frames:v", "1", "-q:v", "4",
                     tmpPath,
                 })
            psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start()) throw new InvalidOperationException("无法启动 ffmpeg 进程");
            var stderrTask = proc.StandardError.ReadToEndAsync();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            using var reg = ct.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            });
            try
            {
                await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                TryDelete(tmpPath);
                throw;
            }
            string stderr = await stderrTask.ConfigureAwait(false);
            _ = await stdoutTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (proc.ExitCode != 0 || !IsUsableFile(tmpPath))
            {
                var tail = stderr.Trim();
                if (tail.Length > 300) tail = tail[^300..];
                throw new InvalidOperationException($"缩略图条生成失败（ffmpeg 退出码 {proc.ExitCode}）：{tail}");
            }
            File.Move(tmpPath, outPath, overwrite: true);
            return outPath;
        }
        catch
        {
            TryDelete(tmpPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 忽略清理失败
        }
    }
}
