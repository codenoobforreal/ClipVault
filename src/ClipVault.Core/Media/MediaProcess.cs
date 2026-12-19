using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ClipVault.Media;

public sealed class MediaProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public double Speed { get; init; }
}

public sealed class MediaProcessResult
{
    public string ToolName { get; init; } = "媒体工具";
    public int ExitCode { get; init; }
    public string Stdout { get; init; } = "";
    public string Stderr { get; init; } = "";
    public double OutSeconds { get; init; }
    public double Speed { get; init; }

    public void EnsureSuccess(int maxTail = 400)
    {
        if (ExitCode == 0) return;
        var tail = (Stderr ?? "").Trim();
        if (tail.Length > maxTail) tail = tail[^maxTail..];
        throw new InvalidOperationException($"{ToolName} 失败（退出码 {ExitCode}）：{tail}");
    }
}

// 媒体进程 module 的 seam：生产 adapter 启动真实 ffmpeg / ffprobe，测试 adapter 可脚本化输出、进度、退出码与文件。
public interface IMediaProcess
{
    Task<MediaProcessResult> RunAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default);
}

// 后台关键帧补齐等用低优先级，避免与播放、界面抢 CPU。
public enum MediaProcessPriority
{
    Normal,
    BelowNormal,
}

public interface IMediaStreamProcess
{
    Task<MediaProcessResult> RunStreamAsync(
        string exePath,
        IReadOnlyList<string> args,
        Action<string> onStdoutLine,
        MediaProcessPriority priority = MediaProcessPriority.Normal,
        CancellationToken ct = default);
}

public sealed class SystemMediaProcess : IMediaProcess, IMediaStreamProcess
{
    public static readonly SystemMediaProcess Instance = new();

    public Task<MediaProcessResult> RunAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default) =>
        RunCoreAsync(exePath, args, expectedDurationSeconds, onProgress, MediaProcessPriority.Normal, ct);

    public static Task<MediaProcessResult> RunPrioritizedAsync(
        string exePath,
        IReadOnlyList<string> args,
        MediaProcessPriority priority,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default) =>
        RunCoreAsync(exePath, args, expectedDurationSeconds, onProgress, priority, ct);

    internal static Task<MediaProcessResult> RunWithProcessAsync(
        IMediaProcess? process,
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds = 0,
        Action<MediaProgress>? onProgress = null,
        CancellationToken ct = default) =>
        (process ?? Instance) is SystemMediaProcess
            ? RunCoreAsync(exePath, args, expectedDurationSeconds, onProgress, MediaProcessPriority.BelowNormal, ct)
            : process!.RunAsync(exePath, args, expectedDurationSeconds, onProgress, ct);

    private static async Task<MediaProcessResult> RunCoreAsync(
        string exePath,
        IReadOnlyList<string> args,
        double expectedDurationSeconds,
        Action<MediaProgress>? onProgress,
        MediaProcessPriority priority,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var proc = StartProcess(exePath, args, priority, out var tool);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        using var reg = ct.Register(() => KillQuietly(proc));
        string stdout;
        double outSeconds = 0;
        double speed = 0;
        try
        {
            if (onProgress != null)
            {
                double lastReported = -1;
                var buffer = new StringBuilder();
                while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    buffer.AppendLine(line);
                    if (TryParseOutTimeUs(line, out var us) && us >= 0 && (us / 1_000_000.0 > outSeconds || us == 0))
                    {
                        outSeconds = us / 1_000_000.0;
                        double fraction = expectedDurationSeconds > 0 ? Math.Clamp(outSeconds / expectedDurationSeconds, 0, 0.999) : 0.999;
                        if (fraction - lastReported < 0.005) continue;
                        lastReported = fraction;
                        try
                        {
                            onProgress(new MediaProgress
                            {
                                Fraction = fraction,
                                OutSeconds = outSeconds,
                                Speed = speed,
                            });
                        }
                        catch
                        {
                            /* 进度回调失败不影响进程执行 */
                        }
                    }
                    else if (TryParseSpeed(line, out var sp)) speed = sp;
                }
                stdout = buffer.ToString();
            }
            else stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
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
        catch (Exception ex) when (ct.IsCancellationRequested && (ex is IOException or OperationCanceledException))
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
        using var proc = StartProcess(exePath, args, priority, out var tool);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        using var reg = ct.Register(() => KillQuietly(proc));
        try
        {
            while (await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line) onStdoutLine(line);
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
        catch (Exception ex) when (ct.IsCancellationRequested && (ex is IOException or OperationCanceledException))
        {
            throw new OperationCanceledException(ct);
        }
        catch
        {
            KillQuietly(proc);
            throw;
        }
    }

    private static Process StartProcess(string exePath, IReadOnlyList<string> args, MediaProcessPriority priority, out string tool)
    {
        tool = ToolName(exePath);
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
        var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start()) throw new InvalidOperationException($"无法启动 {tool} 进程");
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            proc.Dispose();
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
                /* 进程可能已退出或不支持设置优先级：仍继续执行 */
            }
        }
        return proc;
    }

    private static void KillQuietly(Process proc)
    {
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
        catch
        {
            /* 进程可能已退出 */
        }
    }

    internal static bool TryParseOutTimeUs(string line, out long microseconds)
    {
        microseconds = 0;
        return (line.StartsWith("out_time_us=", StringComparison.Ordinal) || line.StartsWith("out_time_ms=", StringComparison.Ordinal))
            && long.TryParse(line[(line.IndexOf('=') + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out microseconds);
    }

    internal static bool TryParseSpeed(string line, out double speed)
    {
        speed = 0;
        return line.StartsWith("speed=", StringComparison.Ordinal)
            && double.TryParse(line[6..].Trim().TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out speed);
    }

    private static string ToolName(string? exePath) =>
        string.IsNullOrWhiteSpace(exePath)
            ? "媒体工具"
            : Path.GetFileNameWithoutExtension(exePath) is { Length: > 0 } name
                ? name.ToLowerInvariant()
                : "媒体工具";
}

// 与目标文件同目录的临时输出文件：命名、原子改名与未提交时的清理；异常/取消时 using 释放即删除。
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

    public static MediaTempFile Beside(string targetPath)
    {
        targetPath = Path.GetFullPath(targetPath);
        string dir = Path.GetDirectoryName(targetPath) ?? Path.GetTempPath();
        Directory.CreateDirectory(dir);
        return new MediaTempFile(
            targetPath,
            Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(targetPath)}.part-{Guid.NewGuid():N}{Path.GetExtension(targetPath)}"));
    }

    public void Commit()
    {
        if (_committed) return;
        File.Move(TempPath, TargetPath, overwrite: true);
        _committed = true;
    }

    public void Dispose()
    {
        if (!_committed) MediaFiles.TryDelete(TempPath);
    }
}

public static class MediaFiles
{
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
            /* 忽略清理失败 */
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
            /* 忽略清理失败 */
        }
    }
}
