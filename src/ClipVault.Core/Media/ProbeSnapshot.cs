using System.Globalization;
using System.Text.Json;

namespace ClipVault.Media;

internal static class ProbeValues
{
    public static double ParseRational(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den != 0) return num / den;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public static string GetStr(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el)
            ? el.ValueKind switch
            {
                JsonValueKind.String => el.GetString() ?? "",
                JsonValueKind.Number => el.GetRawText(),
                _ => "",
            }
            : "";

    public static double GetDouble(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el)
        && (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d) ? true
            : el.ValueKind == JsonValueKind.String
                && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) ? d : 0;

    public static long GetLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el)
        && (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var l) ? true
            : el.ValueKind == JsonValueKind.String
                && long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) ? l : 0;
}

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
    public double FpsValue => ProbeValues.ParseRational(AvgFrameRate) is > 0 and var a ? a : ProbeValues.ParseRational(RFrameRate);
}

internal sealed class ProbeAudioStream
{
    public string Codec { get; init; } = "";
    public string Profile { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public long BitRate { get; init; }
    public string ChannelLayout { get; init; } = "";
    public string Language { get; init; } = "";
    public double Duration { get; init; }
}

// 一次 ffprobe JSON 解析的原始快照：媒体库/播放投影为 MediaInfo，剪辑投影为 ClipTechInfo，共享流筛选与时长回退规则。
internal sealed class ProbeSnapshot
{
    public string Path { get; init; } = "";
    public string FormatName { get; init; } = "";
    public double Duration { get; init; }
    public long Size { get; init; }
    public long BitRate { get; init; }
    public bool HasSidecarSubtitle { get; set; }
    public int SubtitleStreamCount { get; init; }
    public List<string> SubtitleLanguages { get; } = new();
    public List<ProbeVideoStream> Videos { get; } = new();
    public List<ProbeAudioStream> Audios { get; } = new();
    public ProbeVideoStream? FirstVideo => Videos.Count > 0 ? Videos[0] : null;
    public ProbeAudioStream? FirstAudio => Audios.Count > 0 ? Audios[0] : null;

    public static ProbeSnapshot Parse(string file, string json)
    {
        string formatName = "";
        double formatDuration = 0;
        long size = 0, bitRate = 0;
        int subtitleCount = 0;
        var subtitleLanguages = new List<string>();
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
            foreach (var s in streams.EnumerateArray())
                switch (ProbeValues.GetStr(s, "codec_type"))
                {
                    case "video" when !IsAttachedPic(s):
                        videos.Add(ParseVideo(s));
                        break;
                    case "audio":
                        audios.Add(ParseAudio(s));
                        break;
                    case "subtitle":
                        subtitleCount++;
                        if (GetLanguageTag(s) is { Length: > 0 } subLanguage && !subtitleLanguages.Contains(subLanguage, StringComparer.OrdinalIgnoreCase))
                            subtitleLanguages.Add(subLanguage);
                        break;
                }
        double duration = formatDuration > 0 ? formatDuration
            : videos.Count > 0 && videos[0].Duration > 0 ? videos[0].Duration
            : audios.Count > 0 && audios[0].Duration > 0 ? audios[0].Duration : 0;
        var snapshot = new ProbeSnapshot
        {
            Path = file,
            FormatName = formatName,
            Duration = duration,
            Size = size,
            BitRate = bitRate,
            SubtitleStreamCount = subtitleCount,
            HasSidecarSubtitle = HasSidecarSubtitleFile(file),
        };
        snapshot.Videos.AddRange(videos);
        snapshot.Audios.AddRange(audios);
        snapshot.SubtitleLanguages.AddRange(subtitleLanguages);
        return snapshot;
    }

    private static string GetLanguageTag(JsonElement stream)
    {
        if (!stream.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object) return "";
        string lang = ProbeValues.GetStr(tags, "language").Trim().ToLowerInvariant();
        return lang is "" or "und" or "unknown" ? "" : lang;
    }

    private static ProbeVideoStream ParseVideo(JsonElement s) => new()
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
    };

    private static ProbeAudioStream ParseAudio(JsonElement s) => new()
    {
        Codec = ProbeValues.GetStr(s, "codec_name"),
        Profile = ProbeValues.GetStr(s, "profile"),
        SampleRate = (int)ProbeValues.GetLong(s, "sample_rate"),
        Channels = (int)ProbeValues.GetLong(s, "channels"),
        BitRate = ProbeValues.GetLong(s, "bit_rate"),
        ChannelLayout = ProbeValues.GetStr(s, "channel_layout"),
        Language = GetLanguageTag(s),
        Duration = ProbeValues.GetDouble(s, "duration"),
    };

    private static readonly string[] SubtitleSidecarExtensions = [".srt", ".ass", ".ssa", ".vtt", ".sub"];

    private static bool HasSidecarSubtitleFile(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        try
        {
            string dir = System.IO.Path.GetDirectoryName(file) ?? "";
            string stem = System.IO.Path.GetFileNameWithoutExtension(file);
            if (dir.Length == 0 || stem.Length == 0) return false;
            foreach (string ext in SubtitleSidecarExtensions)
            {
                if (File.Exists(System.IO.Path.Combine(dir, stem + ext))) return true;
                if (File.Exists(System.IO.Path.Combine(dir, stem + ".zh" + ext))) return true;
            }
        }
        catch
        {
            /* 无权限或非法路径时按无字幕处理 */
        }
        return false;
    }

    private static bool IsAttachedPic(JsonElement stream) =>
        stream.TryGetProperty("disposition", out var disp) && disp.ValueKind == JsonValueKind.Object
        && disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number && ap.GetInt32() != 0;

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
            SubtitleStreamCount = SubtitleStreamCount,
            HasSidecarSubtitle = HasSidecarSubtitle,
            SubtitleLanguages = new List<string>(SubtitleLanguages),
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
                Language = a.Language,
            };
        }
        return info;
    }
}

internal static class FfprobeProbe
{
    public static async Task<ProbeSnapshot> ProbeAsync(string ffprobePath, string file, IMediaProcess? process = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath)) throw new InvalidOperationException("未找到 ffprobe.exe");
        var args = new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file };
        var res = await (process ?? SystemMediaProcess.Instance).RunAsync(ffprobePath, args, ct: ct).ConfigureAwait(false);
        res.EnsureSuccess();
        if (string.IsNullOrWhiteSpace(res.Stdout)) throw new InvalidOperationException($"ffprobe 未返回输出（退出码 {res.ExitCode}）：{file}");
        return ProbeSnapshot.Parse(file, res.Stdout);
    }
}
