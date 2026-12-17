using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ClipVault.Media;

public sealed class ProxyProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public double Speed { get; init; }
}

/// <summary>
/// 720p/1080p/480p 代理生成：H.264 + AAC、MP4 faststart、-vf scale=-2:h。
/// 输出 proxies/&lt;指纹&gt;_&lt;高度&gt;p.mp4；先写 .part.mp4 再原子改名，避免半成品被当缓存命中。
/// </summary>
public sealed class ProxyService
{
    private readonly string _ffmpegPath;

    public ProxyService(string ffmpegPath)
    {
        _ffmpegPath = ffmpegPath;
    }

    public static string ProxyPath(string fingerprint, int height)
        => Path.Combine(AppPaths.ProxiesDir, $"{fingerprint}_{height}p.mp4");

    public static bool IsUsableFile(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists && fi.Length > 1024;
        }
        catch
        {
            return false;
        }
    }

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

        Directory.CreateDirectory(AppPaths.ProxiesDir);
        var tmpPath = Path.Combine(AppPaths.ProxiesDir, $"{fingerprint}_{height}p.part.mp4");
        TryDelete(tmpPath);

        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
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
                     "-i", sourcePath,
                     "-map", "0:v:0", "-map", "0:a:0?",
                     "-vf", $"scale=-2:{height}",
                     "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
                     "-c:a", "aac", "-b:a", "160k",
                     "-movflags", "+faststart",
                     "-progress", "pipe:1", "-nostats",
                     tmpPath,
                 })
            psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                throw new InvalidOperationException("无法启动 ffmpeg 进程");

            var stderrTask = proc.StandardError.ReadToEndAsync();

            double lastSeconds = 0;
            double speed = 0;
            double lastReportedFraction = -1;

            using (ct.Register(() =>
                   {
                       try
                       {
                           if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                       }
                       catch
                       {
                           // 进程可能已退出
                       }
                   }))
            {
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal) || line.StartsWith("out_time_ms=", StringComparison.Ordinal))
                    {
                        var val = line[(line.IndexOf('=') + 1)..].Trim();
                        if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                        {
                            double sec = us / 1_000_000.0;
                            if (sec > lastSeconds)
                            {
                                lastSeconds = sec;
                                double fraction = durationSeconds > 0 ? Math.Clamp(sec / durationSeconds, 0, 1) : 0;
                                if (fraction - lastReportedFraction >= 0.005 || fraction >= 1)
                                {
                                    lastReportedFraction = fraction;
                                    progress?.Report(new ProxyProgress { Fraction = fraction, OutSeconds = sec, Speed = speed });
                                }
                            }
                        }
                    }
                    else if (line.StartsWith("speed=", StringComparison.Ordinal))
                    {
                        var val = line[6..].Trim().TrimEnd('x');
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var sp)) speed = sp;
                    }
                }

                await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();

                if (proc.ExitCode != 0 || !IsUsableFile(tmpPath))
                {
                    var tail = stderr.Trim();
                    if (tail.Length > 300) tail = tail[^300..];
                    throw new InvalidOperationException($"ffmpeg 退出码 {proc.ExitCode}：{tail}");
                }
            }

            File.Move(tmpPath, outPath, overwrite: true);
            progress?.Report(new ProxyProgress { Fraction = 1, OutSeconds = lastSeconds, Speed = speed });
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
