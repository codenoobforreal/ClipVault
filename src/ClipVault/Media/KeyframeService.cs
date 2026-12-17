using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ClipVault.Media;

/// <summary>用 ffprobe 提取视频流关键帧时间戳（秒），供时间轴显示与拖拽快速 seek 参考。</summary>
public static class KeyframeService
{
    public static async Task<IReadOnlyList<double>> GetKeyframesAsync(string ffprobePath, string file, CancellationToken ct = default)
    {
        var result = new List<double>();
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath) || !File.Exists(file))
            return result;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffprobePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var a in new[]
                     {
                         "-v", "error", "-select_streams", "v:0", "-skip_frame", "nokey",
                         "-show_entries", "frame=pts_time", "-of", "csv=p=0", file,
                     })
                psi.ArgumentList.Add(a);

            using var proc = new Process { StartInfo = psi };
            proc.Start();
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0) return result;

            foreach (var raw in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim().TrimEnd(',');
                if (line.Length == 0 || line.Contains('N')) continue;
                if (double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && t >= 0 && !double.IsNaN(t))
                {
                    if (result.Count == 0 || t > result[^1] + 1e-4) result.Add(t);
                }
            }
        }
        catch
        {
            // 关键帧提取失败不影响播放
        }

        return result;
    }
}
