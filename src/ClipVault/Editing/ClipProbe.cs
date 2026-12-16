using System.Globalization;
using ClipVault.Media;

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

    public static double ParseRational(string s) => ProbeValues.ParseRational(s);
}

/// <summary>ffprobe 探测剪辑参数（ffprobe -show_streams -show_format -print_format json）。</summary>
public static class ClipProbe
{
    public static async Task<ClipTechInfo> ProbeAsync(
        string ffprobePath, string file, CancellationToken ct = default, IMediaProcess? process = null)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath))
            throw new InvalidOperationException("未找到 ffprobe.exe");
        if (!File.Exists(file))
            throw new FileNotFoundException("视频文件不存在", file);

        var snapshot = await FfprobeProbe.ProbeAsync(ffprobePath, file, ct, process).ConfigureAwait(false);
        return ToClipTechInfo(file, snapshot);
    }

    public static ClipTechInfo Parse(string file, string json) => ToClipTechInfo(file, ProbeSnapshot.Parse(file, json));

    private static ClipTechInfo ToClipTechInfo(string file, ProbeSnapshot snapshot)
    {
        var v = snapshot.FirstVideo ?? throw new InvalidDataException("未探测到视频流：" + file);
        var fi = new FileInfo(file);
        var info = new ClipTechInfo
        {
            Path = file,
            SizeBytes = fi.Exists ? fi.Length : 0,
            FormatName = snapshot.FormatName,
            DurationSeconds = snapshot.Duration,
            VideoCodec = v.Codec,
            VideoProfile = v.Profile,
            Width = v.Width,
            Height = v.Height,
            PixelFormat = v.PixelFormat,
            RFrameRate = v.RFrameRate,
            AvgFrameRate = v.AvgFrameRate,
            TimeBase = v.TimeBase,
            SampleAspectRatio = v.SampleAspectRatio,
        };
        if (snapshot.FirstAudio is { } a)
        {
            info.HasAudio = true;
            info.AudioCodec = a.Codec;
            info.AudioProfile = a.Profile;
            info.AudioSampleRate = a.SampleRate;
            info.AudioChannels = a.Channels;
            info.AudioChannelLayout = a.ChannelLayout;
        }
        return info;
    }

    /// <summary>列出两组参数的差异字段（中文），用于参数不一致拒绝合并时说明原因。</summary>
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
}
