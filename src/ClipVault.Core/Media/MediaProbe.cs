namespace ClipVault.Media;

public sealed class VideoStreamInfo
{
    public string Codec { get; set; } = "";
    public string Profile { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public string PixelFormat { get; set; } = "";
    public long BitRate { get; set; }

    public string CodecDisplay =>
        (Codec.ToLowerInvariant() switch
        {
            "h264" => "H.264",
            "hevc" => "HEVC",
            "av1" => "AV1",
            "vp9" => "VP9",
            "vp8" => "VP8",
            "mpeg4" => "MPEG-4",
            "mpeg2video" => "MPEG-2",
            "" => "",
            var other => other.ToUpperInvariant(),
        }) is { Length: > 0 } name ? (string.IsNullOrWhiteSpace(Profile) ? name : $"{name} {Profile}") : "";
}

public sealed class AudioStreamInfo
{
    public string Codec { get; set; } = "";
    public int SampleRate { get; set; }
    public int Channels { get; set; }
    public long BitRate { get; set; }
    /// <summary>音轨语言标签（FFprobe tags.language，如 ja / zh / en；空或 und 视为未标注）。</summary>
    public string Language { get; set; } = "";
}

public sealed class MediaInfo
{
    public string Path { get; set; } = "";
    public string FormatName { get; set; } = "";
    public double Duration { get; set; }
    public long Size { get; set; }
    public long BitRate { get; set; }
    public VideoStreamInfo? Video { get; set; }
    public AudioStreamInfo? Audio { get; set; }
    public int VideoStreamCount { get; set; }
    public int AudioStreamCount { get; set; }
    /// <summary>内封字幕流数量（FFprobe 探测）。</summary>
    public int SubtitleStreamCount { get; set; }
    /// <summary>同目录是否存在同名外挂字幕文件（如 .srt/.ass/.vtt）。</summary>
    public bool HasSidecarSubtitle { get; set; }
    /// <summary>字幕语言标签（内封字幕流 tags.language，去重、逗号分隔存储到条目）。</summary>
    public List<string> SubtitleLanguages { get; set; } = new();
    public bool HasAnySubtitles => SubtitleStreamCount > 0 || HasSidecarSubtitle;

    public string ContainerText =>
        (FormatName ?? "").ToLowerInvariant() is var f
        && (new[]
        {
            ("mp4", "MP4"), ("mov", "MOV"), ("matroska", "MKV"), ("mpegts", "TS"),
            ("webm", "WebM"), ("avi", "AVI"), ("flv", "FLV"),
        }.FirstOrDefault(x => f.Contains(x.Item1)) is { Item2: not null } hit)
            ? hit.Item2
            : f.Split(',')[0].ToUpperInvariant();
}

public static class MediaProbe
{
    public static async Task<MediaInfo> ProbeAsync(string ffprobePath, string file, IMediaProcess? process = null, CancellationToken ct = default) =>
        (await FfprobeProbe.ProbeAsync(ffprobePath, file, process, ct).ConfigureAwait(false)).ToMediaInfo();

    public static MediaInfo Parse(string file, string json) => ProbeSnapshot.Parse(file, json).ToMediaInfo();

    public static string BuildSummary(MediaInfo? info)
    {
        if (info == null) return "";
        var parts = new List<string>();
        if (info.ContainerText.Length > 0) parts.Add(info.ContainerText);
        if (info.Video is { } v)
        {
            if (v.CodecDisplay.Length > 0) parts.Add(v.CodecDisplay);
            if (v.Width > 0 && v.Height > 0) parts.Add($"{v.Width}×{v.Height}");
            if (v.Fps > 0) parts.Add($"{v.Fps:0.##} fps");
            if (v.PixelFormat.Length > 0) parts.Add(v.PixelFormat);
        }
        if (info.BitRate > 0) parts.Add($"{info.BitRate / 1_000_000.0:0.0} Mbps");
        if (info.Size > 0) parts.Add(FormatSize(info.Size));
        if (info.Audio is { } a)
        {
            var codec = a.Codec.Length > 0
                ? a.Codec.ToLowerInvariant() switch
                {
                    "aac" => "AAC",
                    "ac3" => "AC3",
                    "eac3" => "E-AC3",
                    "flac" => "FLAC",
                    "opus" => "Opus",
                    _ => a.Codec.ToUpperInvariant(),
                }
                : "";
            var audio = new[]
            {
                "音频",
                codec,
                a.SampleRate > 0 ? $"{a.SampleRate / 1000.0:0.#} kHz" : "",
                a.Channels > 0 ? $"{a.Channels} ch" : "",
            };
            parts.Add(string.Join(' ', audio.Where(s => s.Length > 0)));
        }
        return string.Join(" · ", parts);
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024.0;
        return mb < 1024 ? $"{mb:0.0} MB" : $"{mb / 1024.0:0.00} GB";
    }
}
