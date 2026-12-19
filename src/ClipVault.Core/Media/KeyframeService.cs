using System.Globalization;
using ClipVault.Config;

namespace ClipVault.Media;

// 用 ffprobe 提取视频流关键帧时间戳（秒）：只读 packet 的 keyframe 标志而不解码帧，供时间轴、拖拽预览与剪辑台校验使用。
public static class KeyframeService
{
    public const string PacketFields = "packet=pts_time,flags";

    public static IReadOnlyList<string> BuildFullScanArgs(string file, int threads = 1) =>
        [
            "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
            "-show_entries", PacketFields, "-of", "csv=p=0", file,
        ];

    // ffprobe 会 seek 到起点之前的关键帧并从实际落点计时长，调用方需为窗口留余量。
    public static IReadOnlyList<string> BuildWindowArgs(string file, double startSeconds, double durationSeconds, int threads = 1) =>
        [
            "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
            "-read_intervals", ReadIntervals(startSeconds, durationSeconds),
            "-show_entries", PacketFields, "-of", "csv=p=0", file,
        ];

    public static IReadOnlyList<string> BuildDecodeScanArgs(string file, int threads = 1) =>
        [
            "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
            "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", file,
        ];

    public static IReadOnlyList<string> BuildDecodeWindowArgs(string file, double startSeconds, double durationSeconds, int threads = 1) =>
        [
            "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
            "-read_intervals", ReadIntervals(startSeconds, durationSeconds),
            "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", file,
        ];

    private static string ThreadsText(int threads) =>
        Math.Clamp(threads, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads)
            .ToString(CultureInfo.InvariantCulture);

    private static string ReadIntervals(double startSeconds, double durationSeconds) =>
        $"{Math.Max(0, startSeconds).ToString("0.###", CultureInfo.InvariantCulture)}%+"
        + $"{Math.Max(0.001, durationSeconds).ToString("0.###", CultureInfo.InvariantCulture)}";

    public static async Task<IReadOnlyList<double>> GetKeyframesAsync(
        string ffprobePath,
        string file,
        IMediaProcess? process = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath) || !File.Exists(file)) return new List<double>();
        try
        {
            var res = await (process ?? SystemMediaProcess.Instance).RunAsync(ffprobePath, BuildFullScanArgs(file), ct: ct).ConfigureAwait(false);
            return res.ExitCode != 0 ? new List<double>() : Parse(res.Stdout);
        }
        catch
        {
            return new List<double>(); /* 关键帧提取失败不影响播放 */
        }
    }

    public static IReadOnlyList<double> Parse(string stdout)
    {
        var result = new List<double>();
        if (string.IsNullOrEmpty(stdout)) return result;
        foreach (var raw in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (TryParsePacketLine(raw) is double t) result.Add(t);
        if (result.Count <= 1) return result;
        result.Sort();
        var deduped = new List<double>(result.Count) { result[0] };
        for (int i = 1; i < result.Count; i++)
            if (result[i] > deduped[^1] + 1e-4) deduped.Add(result[i]);
        return deduped;
    }

    public static double? TryParsePacketLine(string line)
    {
        var s = line.Trim();
        if (s.Length == 0) return null;
        int comma = s.IndexOf(',');
        if (comma >= 0 && !s[(comma + 1)..].Contains('K')) return null;
        string timePart = comma >= 0 ? s[..comma] : s;
        return timePart.Length > 0
            && !timePart.Contains('N')
            && double.TryParse(timePart, NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
            && t >= 0
            && !double.IsNaN(t)
            && !double.IsInfinity(t) ? t : null;
    }

    public static bool IsKeyframeLineWithInvalidTime(string line)
    {
        var s = line.Trim();
        int comma = s.IndexOf(',');
        return comma >= 0 && s[(comma + 1)..].Contains('K') && TryParsePacketLine(s) is null;
    }
}
