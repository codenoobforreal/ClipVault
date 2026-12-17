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

    public string CodecDisplay
    {
        get
        {
            var baseName = Codec.ToLowerInvariant() switch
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
            };
            if (baseName.Length == 0) return "";
            return string.IsNullOrWhiteSpace(Profile) ? baseName : $"{baseName} {Profile}";
        }
    }
}

public sealed class AudioStreamInfo
{
    public string Codec { get; set; } = "";
    public int SampleRate { get; set; }
    public int Channels { get; set; }
    public long BitRate { get; set; }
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

    public string ContainerText
    {
        get
        {
            var f = (FormatName ?? "").ToLowerInvariant();
            if (f.Contains("mp4")) return "MP4";
            if (f.Contains("mov")) return "MOV";
            if (f.Contains("matroska")) return "MKV";
            if (f.Contains("mpegts")) return "TS";
            if (f.Contains("webm")) return "WebM";
            if (f.Contains("avi")) return "AVI";
            if (f.Contains("flv")) return "FLV";
            var first = f.Split(',')[0];
            return first.ToUpperInvariant();
        }
    }
}

/// <summary>ffprobe JSON 探测：只读取文件本身的技术参数（解析由 ProbeSnapshot 统一承担）。</summary>
public static class MediaProbe
{
    public static async Task<MediaInfo> ProbeAsync(
        string ffprobePath, string file, IMediaProcess? process = null, CancellationToken ct = default)
    {
        var snapshot = await FfprobeProbe.ProbeAsync(ffprobePath, file, process, ct).ConfigureAwait(false);
        return snapshot.ToMediaInfo();
    }

    public static MediaInfo Parse(string file, string json) => ProbeSnapshot.Parse(file, json).ToMediaInfo();

    public static string BuildSummary(MediaInfo? info)
    {
        if (info == null) return "";
        var parts = new List<string>();
        if (info.ContainerText.Length > 0) parts.Add(info.ContainerText);
        if (info.Video != null)
        {
            var v = info.Video;
            if (v.CodecDisplay.Length > 0) parts.Add(v.CodecDisplay);
            if (v.Width > 0 && v.Height > 0) parts.Add($"{v.Width}×{v.Height}");
            if (v.Fps > 0) parts.Add($"{v.Fps:0.##} fps");
            if (v.PixelFormat.Length > 0) parts.Add(v.PixelFormat);
        }
        if (info.BitRate > 0) parts.Add($"{info.BitRate / 1_000_000.0:0.0} Mbps");
        if (info.Size > 0) parts.Add(FormatSize(info.Size));
        if (info.Audio != null)
        {
            var a = info.Audio;
            var audio = new List<string> { "音频" };
            if (a.Codec.Length > 0) audio.Add(a.Codec.ToLowerInvariant() switch { "aac" => "AAC", "ac3" => "AC3", "eac3" => "E-AC3", "flac" => "FLAC", "opus" => "Opus", _ => a.Codec.ToUpperInvariant() });
            if (a.SampleRate > 0) audio.Add($"{a.SampleRate / 1000.0:0.#} kHz");
            if (a.Channels > 0) audio.Add($"{a.Channels} ch");
            parts.Add(string.Join(' ', audio));
        }
        return string.Join(" · ", parts);
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.0} MB";
        return $"{mb / 1024.0:0.00} GB";
    }
}
