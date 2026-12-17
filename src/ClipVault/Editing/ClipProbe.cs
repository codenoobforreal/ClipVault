using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ClipVault.Editing;

/// <summary>片段/原片的剪辑相关技术参数：编码、分辨率、像素格式、帧率、时间基、音频参数。</summary>
public sealed class ClipTechInfo
{
    public string Path { get; set; } = "";
    public double DurationSeconds { get; set; }
    public long SizeBytes { get; set; }
    public string FormatName { get; set; } = "";

    public string VideoCodec { get; set; } = "";
    public string VideoProfile { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string PixelFormat { get; set; } = "";
    public string RFrameRate { get; set; } = "";
    public string AvgFrameRate { get; set; } = "";
    public string TimeBase { get; set; } = "";
    public string SampleAspectRatio { get; set; } = "";

    public bool HasAudio { get; set; }
    public string AudioCodec { get; set; } = "";
    public string AudioProfile { get; set; } = "";
    public int AudioSampleRate { get; set; }
    public int AudioChannels { get; set; }
    public string AudioChannelLayout { get; set; } = "";

    /// <summary>参与“参数一致”比对的规范化签名。</summary>
    public string Signature => string.Join("|",
        VideoCodec.ToLowerInvariant(), VideoProfile.ToLowerInvariant(), Width.ToString(CultureInfo.InvariantCulture),
        Height.ToString(CultureInfo.InvariantCulture), PixelFormat.ToLowerInvariant(),
        RFrameRate, TimeBase, SampleAspectRatio,
        HasAudio ? "a" : "noa", AudioCodec.ToLowerInvariant(), AudioProfile.ToLowerInvariant(),
        AudioSampleRate.ToString(CultureInfo.InvariantCulture), AudioChannels.ToString(CultureInfo.InvariantCulture),
        AudioChannelLayout.ToLowerInvariant());

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (VideoCodec.Length > 0) parts.Add(VideoCodec.ToUpperInvariant());
            if (Width > 0 && Height > 0) parts.Add($"{Width}×{Height}");
            if (PixelFormat.Length > 0) parts.Add(PixelFormat);
            if (AvgFrameRate.Length > 0) parts.Add($"{AvgFrameRate} fps");
            if (TimeBase.Length > 0) parts.Add($"tb {TimeBase}");
            if (HasAudio)
                parts.Add($"{AudioCodec} {AudioSampleRate}Hz {AudioChannels}ch");
            else
                parts.Add("无音频");
            return string.Join(" · ", parts);
        }
    }

    public double FpsValue => ParseRational(AvgFrameRate) is > 0 and var a ? a : ParseRational(RFrameRate);

    public static double ParseRational(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den != 0)
            return num / den;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}

/// <summary>ffprobe 探测剪辑参数（ffprobe -show_streams -show_format -print_format json）。</summary>
public static class ClipProbe
{
    public static async Task<ClipTechInfo> ProbeAsync(string ffprobePath, string file, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath))
            throw new InvalidOperationException("未找到 ffprobe.exe");
        if (!File.Exists(file))
            throw new FileNotFoundException("视频文件不存在", file);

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
            throw new InvalidOperationException($"ffprobe 失败（退出码 {proc.ExitCode}）：{stderr.Trim()}");
        return Parse(file, stdout);
    }

    public static ClipTechInfo Parse(string file, string json)
    {
        var info = new ClipTechInfo { Path = file };
        var fi = new FileInfo(file);
        if (fi.Exists) info.SizeBytes = fi.Length;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("format", out var fmt) && fmt.ValueKind == JsonValueKind.Object)
        {
            info.FormatName = GetStr(fmt, "format_name");
            info.DurationSeconds = GetDouble(fmt, "duration");
        }

        bool videoFound = false;
        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = GetStr(s, "codec_type");
                if (type == "video" && !videoFound)
                {
                    if (s.TryGetProperty("disposition", out var disp) && disp.ValueKind == JsonValueKind.Object &&
                        disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number &&
                        ap.GetInt32() != 0)
                        continue;
                    videoFound = true;
                    info.VideoCodec = GetStr(s, "codec_name");
                    info.VideoProfile = GetStr(s, "profile");
                    info.Width = (int)GetLong(s, "width");
                    info.Height = (int)GetLong(s, "height");
                    info.PixelFormat = GetStr(s, "pix_fmt");
                    info.RFrameRate = GetStr(s, "r_frame_rate");
                    info.AvgFrameRate = GetStr(s, "avg_frame_rate");
                    info.TimeBase = GetStr(s, "time_base");
                    info.SampleAspectRatio = GetStr(s, "sample_aspect_ratio");
                    if (info.DurationSeconds <= 0) info.DurationSeconds = GetDouble(s, "duration");
                }
                else if (type == "audio" && !info.HasAudio)
                {
                    info.HasAudio = true;
                    info.AudioCodec = GetStr(s, "codec_name");
                    info.AudioProfile = GetStr(s, "profile");
                    info.AudioSampleRate = (int)GetLong(s, "sample_rate");
                    info.AudioChannels = (int)GetLong(s, "channels");
                    info.AudioChannelLayout = GetStr(s, "channel_layout");
                }
            }
        }

        if (!videoFound)
            throw new InvalidDataException("未探测到视频流：" + file);
        return info;
    }

    /// <summary>列出两组参数的差异字段（中文），用于重编码合并时说明原因。</summary>
    public static string DescribeMismatch(ClipTechInfo a, ClipTechInfo b)
    {
        var diffs = new List<string>();
        if (!string.Equals(a.VideoCodec, b.VideoCodec, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"视频编码 {a.VideoCodec}≠{b.VideoCodec}");
        if (!string.Equals(a.VideoProfile, b.VideoProfile, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"Profile {a.VideoProfile}≠{b.VideoProfile}");
        if (a.Width != b.Width || a.Height != b.Height)
            diffs.Add($"分辨率 {a.Width}×{a.Height}≠{b.Width}×{b.Height}");
        if (!string.Equals(a.PixelFormat, b.PixelFormat, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"像素格式 {a.PixelFormat}≠{b.PixelFormat}");
        if (!string.Equals(a.RFrameRate, b.RFrameRate, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(a.AvgFrameRate, b.AvgFrameRate, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"帧率 {a.AvgFrameRate}≠{b.AvgFrameRate}");
        if (!string.Equals(a.TimeBase, b.TimeBase, StringComparison.OrdinalIgnoreCase))
            diffs.Add($"时间基 {a.TimeBase}≠{b.TimeBase}");
        if (a.HasAudio != b.HasAudio)
            diffs.Add(a.HasAudio ? "音频流有无不一致" : "音频流有无不一致");
        else if (a.HasAudio)
        {
            if (!string.Equals(a.AudioCodec, b.AudioCodec, StringComparison.OrdinalIgnoreCase))
                diffs.Add($"音频编码 {a.AudioCodec}≠{b.AudioCodec}");
            if (a.AudioSampleRate != b.AudioSampleRate)
                diffs.Add($"采样率 {a.AudioSampleRate}≠{b.AudioSampleRate}");
            if (a.AudioChannels != b.AudioChannels)
                diffs.Add($"声道 {a.AudioChannels}≠{b.AudioChannels}");
            if (!string.Equals(a.AudioChannelLayout, b.AudioChannelLayout, StringComparison.OrdinalIgnoreCase))
                diffs.Add($"声道布局 {a.AudioChannelLayout}≠{b.AudioChannelLayout}");
        }
        return diffs.Count == 0 ? "参数一致" : string.Join("；", diffs);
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
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds)) return ds;
        return 0;
    }

    private static long GetLong(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var l)) return l;
        if (el.ValueKind == JsonValueKind.String &&
            long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) return ls;
        return 0;
    }
}
