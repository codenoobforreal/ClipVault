using System.Globalization;
using System.Text.Json;

namespace ClipVault.Media;

/// <summary>ffprobe JSON 标量读取与分数解析的唯一实现，供技术参数探测各投影共用。</summary>
internal static class ProbeValues
{
    public static double ParseRational(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den != 0)
            return num / den;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public static string GetStr(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return "";
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.Number => el.GetRawText(),
            _ => "",
        };
    }

    public static double GetDouble(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d)) return d;
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)) return ds;
        return 0;
    }

    public static long GetLong(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var l)) return l;
        if (el.ValueKind == JsonValueKind.String &&
            long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) return ls;
        return 0;
    }
}

/// <summary>ffprobe 探测到的单个视频流（已排除 attached_pic 封面流）。</summary>
internal sealed class ProbeVideoStream
{
    public string Codec { get; init; } = "";
    public string Profile { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public string PixelFormat { get; init; } = "";
    public long BitRate { get; init; }
    public string RFrameRate { get; init; } = "";
    public string AvgFrameRate { get; init; } = "";
    public string TimeBase { get; init; } = "";
    public string SampleAspectRatio { get; init; } = "";
    public double Duration { get; init; }

    public double FpsValue => ProbeValues.ParseRational(AvgFrameRate) is > 0 and var a
        ? a
        : ProbeValues.ParseRational(RFrameRate);
}

/// <summary>ffprobe 探测到的单个音频流。</summary>
internal sealed class ProbeAudioStream
{
    public string Codec { get; init; } = "";
    public string Profile { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public long BitRate { get; init; }
    public string ChannelLayout { get; init; } = "";
    public double Duration { get; init; }
}

/// <summary>
/// 一次 ffprobe JSON 解析得到的原始技术快照：媒体库/播放投影为 <see cref="MediaInfo"/>，
/// 剪辑投影为 <see cref="ClipTechInfo"/>，两者共享同一套流筛选与时长回退规则。
/// </summary>
internal sealed class ProbeSnapshot
{
    public string Path { get; init; } = "";
    public string FormatName { get; init; } = "";
    public double Duration { get; init; }
    public long Size { get; init; }
    public long BitRate { get; init; }
    public List<ProbeVideoStream> Videos { get; } = new();
    public List<ProbeAudioStream> Audios { get; } = new();
    public ProbeVideoStream? FirstVideo => Videos.Count > 0 ? Videos[0] : null;
    public ProbeAudioStream? FirstAudio => Audios.Count > 0 ? Audios[0] : null;

    public static ProbeSnapshot Parse(string file, string json)
    {
        string formatName = "";
        double formatDuration = 0;
        long size = 0, bitRate = 0;
        var videos = new List<ProbeVideoStream>();
        var audios = new List<ProbeAudioStream>();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.Object)
        {
            formatName = ProbeValues.GetStr(fmt, "format_name");
            formatDuration = ProbeValues.GetDouble(fmt, "duration");
            size = ProbeValues.GetLong(fmt, "size");
            bitRate = ProbeValues.GetLong(fmt, "bit_rate");
        }

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = ProbeValues.GetStr(s, "codec_type");
                if (type == "video")
                {
                    if (IsAttachedPic(s)) continue;
                    videos.Add(new ProbeVideoStream
                    {
                        Codec = ProbeValues.GetStr(s, "codec_name"),
                        Profile = ProbeValues.GetStr(s, "profile"),
                        Width = (int)ProbeValues.GetLong(s, "width"),
                        Height = (int)ProbeValues.GetLong(s, "height"),
                        PixelFormat = ProbeValues.GetStr(s, "pix_fmt"),
                        BitRate = ProbeValues.GetLong(s, "bit_rate"),
                        RFrameRate = ProbeValues.GetStr(s, "r_frame_rate"),
                        AvgFrameRate = ProbeValues.GetStr(s, "avg_frame_rate"),
                        TimeBase = ProbeValues.GetStr(s, "time_base"),
                        SampleAspectRatio = ProbeValues.GetStr(s, "sample_aspect_ratio"),
                        Duration = ProbeValues.GetDouble(s, "duration"),
                    });
                }
                else if (type == "audio")
                {
                    audios.Add(new ProbeAudioStream
                    {
                        Codec = ProbeValues.GetStr(s, "codec_name"),
                        Profile = ProbeValues.GetStr(s, "profile"),
                        SampleRate = (int)ProbeValues.GetLong(s, "sample_rate"),
                        Channels = (int)ProbeValues.GetLong(s, "channels"),
                        BitRate = ProbeValues.GetLong(s, "bit_rate"),
                        ChannelLayout = ProbeValues.GetStr(s, "channel_layout"),
                        Duration = ProbeValues.GetDouble(s, "duration"),
                    });
                }
            }
        }

        double duration = formatDuration > 0
            ? formatDuration
            : videos.Count > 0 && videos[0].Duration > 0 ? videos[0].Duration
            : audios.Count > 0 && audios[0].Duration > 0 ? audios[0].Duration : 0;

        var snapshot = new ProbeSnapshot
        {
            Path = file,
            FormatName = formatName,
            Duration = duration,
            Size = size,
            BitRate = bitRate,
        };
        snapshot.Videos.AddRange(videos);
        snapshot.Audios.AddRange(audios);
        return snapshot;
    }

    private static bool IsAttachedPic(JsonElement stream)
    {
        return stream.TryGetProperty("disposition", out var disp) && disp.ValueKind == JsonValueKind.Object &&
               disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number &&
               ap.GetInt32() != 0;
    }

    /// <summary>投影为媒体库/播放使用的媒体信息。</summary>
    public MediaInfo ToMediaInfo()
    {
        var info = new MediaInfo
        {
            Path = Path,
            FormatName = FormatName,
            Duration = Duration,
            Size = Size,
            BitRate = BitRate,
            VideoStreamCount = Videos.Count,
            AudioStreamCount = Audios.Count,
        };
        if (FirstVideo is { } v)
        {
            info.Video = new VideoStreamInfo
            {
                Codec = v.Codec,
                Profile = v.Profile,
                Width = v.Width,
                Height = v.Height,
                Fps = v.FpsValue,
                PixelFormat = v.PixelFormat,
                BitRate = v.BitRate,
            };
        }
        if (FirstAudio is { } a)
        {
            info.Audio = new AudioStreamInfo
            {
                Codec = a.Codec,
                SampleRate = a.SampleRate,
                Channels = a.Channels,
                BitRate = a.BitRate,
            };
        }
        return info;
    }
}

/// <summary>技术参数探测 module 的运行入口：统一校验 ffprobe、调用媒体进程接缝并解析一次 JSON。</summary>
internal static class FfprobeProbe
{
    public static async Task<ProbeSnapshot> ProbeAsync(
        string ffprobePath, string file, CancellationToken ct = default, IMediaProcess? process = null)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath))
            throw new InvalidOperationException("未找到 ffprobe.exe");

        var args = new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file };
        var res = await (process ?? SystemMediaProcess.Instance)
            .RunAsync(ffprobePath, args, ct: ct).ConfigureAwait(false);
        res.EnsureSuccess();
        if (string.IsNullOrWhiteSpace(res.Stdout))
            throw new InvalidOperationException($"ffprobe 未返回输出（退出码 {res.ExitCode}）：{file}");

        return ProbeSnapshot.Parse(file, res.Stdout);
    }
}
