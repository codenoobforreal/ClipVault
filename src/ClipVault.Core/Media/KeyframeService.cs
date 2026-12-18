using System.Globalization;
using ClipVault.Config;

namespace ClipVault.Media;

/// <summary>
/// 用 ffprobe 提取视频流关键帧时间戳（秒）：只读 packet 的 keyframe 标志而不解码帧，
/// 供时间轴显示、拖拽预览参考与剪辑台关键帧校验使用。
/// </summary>
public static class KeyframeService
{
    /// <summary>关键帧扫描共用的字段：packet 的呈现时间与标志位（flags 含 K 即关键帧）。</summary>
    public const string PacketFields = "packet=pts_time,flags";

    /// <summary>全片顺序扫描参数：只读 packet（不解码），线程数来自设置。</summary>
    public static IReadOnlyList<string> BuildFullScanArgs(string file, int threads = 1) =>
    [
        "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
        "-show_entries", PacketFields, "-of", "csv=p=0", file,
    ];

    /// <summary>
    /// 窗口扫描参数：从 <paramref name="startSeconds"/> 起读取 <paramref name="durationSeconds"/> 秒。
    /// ffprobe 会 seek 到起点之前的关键帧并从实际落点计时长，调用方需要为窗口多留余量。
    /// </summary>
    public static IReadOnlyList<string> BuildWindowArgs(string file, double startSeconds, double durationSeconds, int threads = 1)
    {
        return
        [
            "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
            "-read_intervals", ReadIntervals(startSeconds, durationSeconds),
            "-show_entries", PacketFields, "-of", "csv=p=0", file,
        ];
    }

    /// <summary>全片解码兜底扫描参数（packet 路径无结果或首个关键帧明显偏晚时使用）：只解码关键帧。</summary>
    public static IReadOnlyList<string> BuildDecodeScanArgs(string file, int threads = 1) =>
    [
        "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
        "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", file,
    ];

    /// <summary>窗口解码兜底扫描参数：packet 窗口遇到 N/A 或负时间戳时使用。</summary>
    public static IReadOnlyList<string> BuildDecodeWindowArgs(string file, double startSeconds, double durationSeconds, int threads = 1) =>
    [
        "-v", "error", "-select_streams", "v:0", "-threads", ThreadsText(threads),
        "-read_intervals", ReadIntervals(startSeconds, durationSeconds),
        "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", file,
    ];

    private static string ThreadsText(int threads) =>
        Math.Clamp(threads, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads).ToString(CultureInfo.InvariantCulture);

    private static string ReadIntervals(double startSeconds, double durationSeconds)
    {
        string start = Math.Max(0, startSeconds).ToString("0.###", CultureInfo.InvariantCulture);
        string duration = Math.Max(0.001, durationSeconds).ToString("0.###", CultureInfo.InvariantCulture);
        return $"{start}%+{duration}";
    }

    /// <summary>一次性取得全片关键帧列表（正常优先级）；渐进加载见 <see cref="KeyframeSession"/>。</summary>
    public static async Task<IReadOnlyList<double>> GetKeyframesAsync(
        string ffprobePath, string file, IMediaProcess? process = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath) || !File.Exists(file))
            return new List<double>();

        try
        {
            var res = await (process ?? SystemMediaProcess.Instance)
                .RunAsync(ffprobePath, BuildFullScanArgs(file), ct: ct).ConfigureAwait(false);
            if (res.ExitCode != 0) return new List<double>();
            return Parse(res.Stdout);
        }
        catch
        {
            // 关键帧提取失败不影响播放
            return new List<double>();
        }
    }

    /// <summary>
    /// 解析 ffprobe 输出的关键帧时间戳：支持 packet csv（pts_time,flags，仅含 K 标志算关键帧）与单列时间戳；
    /// 跳过无效行，去重并按时间升序返回。
    /// </summary>
    public static IReadOnlyList<double> Parse(string stdout)
    {
        var result = new List<double>();
        if (string.IsNullOrEmpty(stdout)) return result;
        foreach (var raw in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryParsePacketLine(raw) is double t)
            {
                result.Add(t);
            }
        }
        if (result.Count <= 1) return result;
        result.Sort();
        var deduped = new List<double>(result.Count) { result[0] };
        for (int i = 1; i < result.Count; i++)
        {
            if (result[i] > deduped[^1] + 1e-4) deduped.Add(result[i]);
        }
        return deduped;
    }

    /// <summary>解析一行 packet 输出：返回关键帧时间戳；非关键帧、无效行或负时间返回 null。</summary>
    public static double? TryParsePacketLine(string line)
    {
        var s = line.Trim();
        if (s.Length == 0) return null;
        string timePart;
        int comma = s.IndexOf(',');
        if (comma >= 0)
        {
            if (!s[(comma + 1)..].Contains('K')) return null;
            timePart = s[..comma];
        }
        else
        {
            timePart = s;
        }
        if (timePart.Length == 0 || timePart.Contains('N')) return null;
        return double.TryParse(timePart, NumberStyles.Float, CultureInfo.InvariantCulture, out double t)
               && t >= 0 && !double.IsNaN(t) && !double.IsInfinity(t)
            ? t
            : null;
    }

    /// <summary>
    /// 该行是否为“带 K 标志但时间戳不可用”的关键帧行（pts_time 为 N/A、负值或不可解析）。
    /// 窗口 packet 探测据此判断需要改用解码路径兜底。
    /// </summary>
    public static bool IsKeyframeLineWithInvalidTime(string line)
    {
        var s = line.Trim();
        int comma = s.IndexOf(',');
        if (comma < 0) return false;
        if (!s[(comma + 1)..].Contains('K')) return false;
        return TryParsePacketLine(s) is null;
    }
}
