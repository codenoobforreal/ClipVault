using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ClipVault.Media;

/// <summary>外部媒体工具报告的进度（已由 module 换算为 0..0.999 的比例）。</summary>
public sealed class MediaProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public double Speed { get; init; }
}

/// <summary>一次媒体进程运行的结果；非零退出由调用方决定是否调用 <see cref="EnsureSuccess"/>。</summary>
public sealed class MediaProcessResult
{
    public string ToolName { get; init; } = "媒体工具";
    public int ExitCode { get; init; }
    public string Stdout { get; init; } = "";
    public string Stderr { get; init; } = "";
    public double OutSeconds { get; init; }
    public double Speed { get; init; }

    /// <summary>退出码非零时抛出统一错误：工具名、退出码与截断后的 stderr 尾部。</summary>
    public void EnsureSuccess(int maxTail = 400)
    {
        if (ExitCode == 0) return;
        var tail = (Stderr ?? "").Trim();
        if (tail.Length > maxTail) tail = tail[^maxTail..];
        throw new InvalidOperationException($"{ToolName} 失败（退出码 {ExitCode}）：{tail}");
    }
}

/// <summary>
/// 媒体进程 module 的 seam。生产 adapter 启动真实 ffmpeg / ffprobe；
/// 测试 adapter 可脚本化 stdout、进度事件、退出码与输出文件，无需真实工具。
/// 外部接口只有 <see cref="RunAsync"/> 一个方法：参数、期望时长、进度回调、取消都由 module 统一处理。
/// </summary>
public interface IMediaProcess
{
    Task<MediaProcessResult> RunAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default);
}

/// <summary>媒体进程调度优先级：后台关键帧补齐用低优先级，避免与播放、界面抢 CPU。</summary>
public enum MediaProcessPriority
{
    Normal,
    BelowNormal,
}

/// <summary>
/// 流式媒体进程 seam：stdout 按行回调，供需要渐进产出结果的后台扫描（关键帧补齐）使用。
/// 进程启动、优先级与取消清理仍集中在本 module 的真实 adapter 内。
/// </summary>
public interface IMediaStreamProcess
{
    Task<MediaProcessResult> RunStreamAsync(
        string exePath,
        IReadOnlyList<string> args,
        Action<string> onStdoutLine,
        MediaProcessPriority priority = MediaProcessPriority.Normal,
        CancellationToken ct = default);
}

/// <summary>
/// 真实进程 adapter：负责启动、stdout/stderr 读取、-progress pipe:1 解析、取消时杀进程树与退出码返回。
/// </summary>
public sealed class SystemMediaProcess : IMediaProcess, IMediaStreamProcess
{
    public static readonly SystemMediaProcess Instance = new();

    public Task<MediaProcessResult> RunAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default)
        => RunCoreAsync(exePath, args, expectedDurationSeconds, onProgress, MediaProcessPriority.Normal, ct);

    /// <summary>按指定调度优先级运行（后台缩略图抽帧用 BelowNormal，避免与播放抢资源）。</summary>
    public static Task<MediaProcessResult> RunPrioritizedAsync(
        string exePath,
        IReadOnlyList<string> args,
        MediaProcessPriority priority,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default)
        => RunCoreAsync(exePath, args, expectedDurationSeconds, onProgress, priority, ct);

    private static async Task<MediaProcessResult> RunCoreAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds,
        Action<MediaProgress>? onProgress,
        MediaProcessPriority priority,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var tool = ToolName(exePath);
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                throw new InvalidOperationException($"无法启动 {tool} 进程");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"无法启动 {tool} 进程：{ex.Message}", ex);
        }
        if (priority == MediaProcessPriority.BelowNormal)
        {
            try
            {
                proc.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch
            {
                // 进程可能已退出或不支持设置优先级：仍继续执行
            }
        }

        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        using var reg = ct.Register(() =>
        {
            try
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已退出
            }
        });

        string stdout;
        double outSeconds = 0;
        double speed = 0;
        try
        {
            if (onProgress != null)
            {
                double lastReported = -1;
                var buffer = new StringBuilder();
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) != null)
                {
                    buffer.AppendLine(line);
                    if (TryParseOutTimeUs(line, out var us) && us >= 0)
                    {
                        double sec = us / 1_000_000.0;
                        if (sec > outSeconds || sec == 0)
                        {
                            outSeconds = sec;
                            double fraction = expectedDurationSeconds > 0
                                ? Math.Clamp(sec / expectedDurationSeconds, 0, 0.999)
                                : 0.999;
                            if (fraction - lastReported >= 0.005)
                            {
                                lastReported = fraction;
                                ReportProgress(onProgress, new MediaProgress
                                {
                                    Fraction = fraction,
                                    OutSeconds = sec,
                                    Speed = speed,
                                });
                            }
                        }
                    }
                    else if (TryParseSpeed(line, out var sp))
                    {
                        speed = sp;
                    }
                }
                stdout = buffer.ToString();
            }
            else
            {
                stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            }

            await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            return new MediaProcessResult
            {
                ToolName = tool,
                ExitCode = proc.ExitCode,
                Stdout = stdout,
                Stderr = stderr,
                OutSeconds = outSeconds,
                Speed = speed,
            };
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }

    public async Task<MediaProcessResult> RunStreamAsync(
        string exePath,
        IReadOnlyList<string> args,
        Action<string> onStdoutLine,
        MediaProcessPriority priority = MediaProcessPriority.Normal,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var tool = ToolName(exePath);
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                throw new InvalidOperationException($"无法启动 {tool} 进程");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException($"无法启动 {tool} 进程：{ex.Message}", ex);
        }
        if (priority == MediaProcessPriority.BelowNormal)
        {
            try
            {
                proc.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch
            {
                // 进程可能已退出或不支持设置优先级：仍继续执行
            }
        }

        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        using var reg = ct.Register(() =>
        {
            try
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已退出
            }
        });

        try
        {
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) != null)
            {
                onStdoutLine(line);
            }
            await proc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new MediaProcessResult
            {
                ToolName = tool,
                ExitCode = proc.ExitCode,
                Stderr = stderr,
            };
        }
        catch (IOException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch
        {
            try
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已退出
            }
            throw;
        }
    }

    private static void ReportProgress(Action<MediaProgress>? onProgress, MediaProgress progress)
    {
        if (onProgress == null) return;
        try
        {
            onProgress(progress);
        }
        catch
        {
            // 进度回调失败不影响进程执行
        }
    }

    internal static bool TryParseOutTimeUs(string line, out long microseconds)
    {
        microseconds = 0;
        if (!line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
            !line.StartsWith("out_time_ms=", StringComparison.Ordinal))
            return false;
        var val = line[(line.IndexOf('=') + 1)..].Trim();
        return long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out microseconds);
    }

    internal static bool TryParseSpeed(string line, out double speed)
    {
        speed = 0;
        if (!line.StartsWith("speed=", StringComparison.Ordinal)) return false;
        var val = line[6..].Trim().TrimEnd('x');
        return double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out speed);
    }

    private static string ToolName(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return "媒体工具";
        var name = Path.GetFileNameWithoutExtension(exePath);
        return name.Length > 0 ? name.ToLowerInvariant() : "媒体工具";
    }
}

/// <summary>
/// 与目标文件同目录的临时输出文件：命名、原子改名（<see cref="Commit"/>）与未提交时的清理（<see cref="Dispose"/>）都在 module 内。
/// 调用方把 <see cref="TempPath"/> 交给工具写入，成功后 Commit；异常/取消时 using 释放即删除临时文件。
/// </summary>
public sealed class MediaTempFile : IDisposable
{
    public string TargetPath { get; }
    public string TempPath { get; }
    private bool _committed;

    private MediaTempFile(string targetPath, string tempPath)
    {
        TargetPath = targetPath;
        TempPath = tempPath;
    }

    /// <summary>在目标文件所在目录创建唯一临时路径：&lt;名称&gt;.part-&lt;guid&gt;&lt;扩展名&gt;。</summary>
    public static MediaTempFile Beside(string targetPath)
    {
        targetPath = Path.GetFullPath(targetPath);
        string dir = Path.GetDirectoryName(targetPath) ?? AppPaths.Root;
        Directory.CreateDirectory(dir);
        string ext = Path.GetExtension(targetPath);
        string stem = Path.GetFileNameWithoutExtension(targetPath);
        string tempPath = Path.Combine(dir, $"{stem}.part-{Guid.NewGuid():N}{ext}");
        return new MediaTempFile(targetPath, tempPath);
    }

    /// <summary>原子改名到目标路径（覆盖同名文件）。</summary>
    public void Commit()
    {
        if (_committed) return;
        File.Move(TempPath, TargetPath, overwrite: true);
        _committed = true;
    }

    public void Dispose()
    {
        if (_committed) return;
        MediaFiles.TryDelete(TempPath);
    }
}

/// <summary>媒体输出文件的共用检查与清理。</summary>
public static class MediaFiles
{
    /// <summary>文件存在且大于给定字节数（代理 1024、缩略图条 500 等阈值由调用方给出）。</summary>
    public static bool IsUsable(string path, long minBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists && fi.Length > minBytes;
        }
        catch
        {
            return false;
        }
    }

    public static void TryDelete(string path)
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

    public static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // 忽略清理失败
        }
    }
}
