using System.Globalization;

namespace ClipVault.Media;

/// <summary>用 ffprobe 提取视频流关键帧时间戳（秒），供时间轴显示与拖拽快速 seek 参考。</summary>
public static class KeyframeService
{
    public static async Task<IReadOnlyList<double>> GetKeyframesAsync(
        string ffprobePath, string file, IMediaProcess? process = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath) || !File.Exists(file))
            return new List<double>();

        try
        {
            var args = new[]
            {
                "-v", "error", "-select_streams", "v:0", "-skip_frame", "nokey",
                "-show_entries", "frame=pts_time", "-of", "csv=p=0", file,
            };
            var res = await (process ?? SystemMediaProcess.Instance)
                .RunAsync(ffprobePath, args, ct: ct).ConfigureAwait(false);
            if (res.ExitCode != 0) return new List<double>();
            return Parse(res.Stdout);
        }
        catch
        {
            // 关键帧提取失败不影响播放
            return new List<double>();
        }
    }

    /// <summary>解析 ffprobe csv=p=0 的 pts_time 输出：跳过无效行，只保留递增时间戳。</summary>
    public static IReadOnlyList<double> Parse(string stdout)
    {
        var result = new List<double>();
        if (string.IsNullOrEmpty(stdout)) return result;
        foreach (var raw in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim().TrimEnd(',');
            if (line.Length == 0 || line.Contains('N')) continue;
            if (double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && t >= 0 && !double.IsNaN(t))
            {
                if (result.Count == 0 || t > result[^1] + 1e-4) result.Add(t);
            }
        }
        return result;
    }
}
