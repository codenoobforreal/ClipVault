using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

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

/// <summary>ffprobe JSON 探测：只读取文件本身的技术参数。</summary>
public static class MediaProbe
{
    public static async Task<MediaInfo> ProbeAsync(string ffprobePath, string file, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath))
            throw new InvalidOperationException("未找到 ffprobe.exe");

        var psi = new ProcessStartInfo
        {
            FileName = ffprobePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file })
            psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"ffprobe 失败（退出码 {proc.ExitCode}）：{Truncate(stderr.Trim(), 200)}");

        return Parse(file, stdout);
    }

    public static MediaInfo Parse(string file, string json)
    {
        var info = new MediaInfo { Path = file };
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.Object)
        {
            info.FormatName = GetStr(fmt, "format_name");
            info.Duration = GetDouble(fmt, "duration");
            info.Size = GetLong(fmt, "size");
            info.BitRate = GetLong(fmt, "bit_rate");
        }

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = GetStr(s, "codec_type");
                if (type == "video")
                {
                    bool attachedPic = false;
                    if (s.TryGetProperty("disposition", out var disp) && disp.ValueKind == JsonValueKind.Object &&
                        disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number)
                        attachedPic = ap.GetInt32() != 0;
                    if (attachedPic) continue;

                    info.VideoStreamCount++;
                    if (info.Video == null)
                    {
                        var v = new VideoStreamInfo
                        {
                            Codec = GetStr(s, "codec_name"),
                            Profile = GetStr(s, "profile"),
                            Width = (int)GetLong(s, "width"),
                            Height = (int)GetLong(s, "height"),
                            PixelFormat = GetStr(s, "pix_fmt"),
                            BitRate = GetLong(s, "bit_rate"),
                        };
                        v.Fps = ParseRational(GetStr(s, "avg_frame_rate"));
                        if (v.Fps <= 0) v.Fps = ParseRational(GetStr(s, "r_frame_rate"));
                        info.Video = v;
                        if (info.Duration <= 0) info.Duration = GetDouble(s, "duration");
                    }
                }
                else if (type == "audio")
                {
                    info.AudioStreamCount++;
                    if (info.Audio == null)
                    {
                        info.Audio = new AudioStreamInfo
                        {
                            Codec = GetStr(s, "codec_name"),
                            SampleRate = (int)GetLong(s, "sample_rate"),
                            Channels = (int)GetLong(s, "channels"),
                            BitRate = GetLong(s, "bit_rate"),
                        };
                        if (info.Duration <= 0) info.Duration = GetDouble(s, "duration");
                    }
                }
            }
        }

        return info;
    }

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

    private static double ParseRational(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den != 0)
            return num / den;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static string GetStr(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return "";
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.Number => el.GetRawText(),
            _ => "",
        };
    }

    private static double GetDouble(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d)) return d;
        if (el.ValueKind == JsonValueKind.String && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)) return ds;
        return 0;
    }

    private static long GetLong(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var l)) return l;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) return ls;
        return 0;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
