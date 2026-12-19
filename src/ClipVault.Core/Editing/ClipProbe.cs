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

    public string Signature => string.Join("|",
        VideoCodec.ToLowerInvariant(), VideoProfile.ToLowerInvariant(), Width.ToString(CultureInfo.InvariantCulture),
        Height.ToString(CultureInfo.InvariantCulture), PixelFormat.ToLowerInvariant(), RFrameRate, TimeBase, SampleAspectRatio,
        HasAudio ? "a" : "noa", AudioCodec.ToLowerInvariant(), AudioProfile.ToLowerInvariant(),
        AudioSampleRate.ToString(CultureInfo.InvariantCulture), AudioChannels.ToString(CultureInfo.InvariantCulture),
        AudioChannelLayout.ToLowerInvariant());

    public string Summary => string.Join(" · ", new string?[] {
        VideoCodec.Length > 0 ? VideoCodec.ToUpperInvariant() : null, Width > 0 && Height > 0 ? $"{Width}×{Height}" : null,
        PixelFormat.Length > 0 ? PixelFormat : null, AvgFrameRate.Length > 0 ? $"{AvgFrameRate} fps" : null,
        TimeBase.Length > 0 ? $"tb {TimeBase}" : null, HasAudio ? $"{AudioCodec} {AudioSampleRate}Hz {AudioChannels}ch" : "无音频",
    }.OfType<string>());
    public double FpsValue => ParseRational(AvgFrameRate) is > 0 and var a ? a : ParseRational(RFrameRate);
    public static double ParseRational(string s) => ProbeValues.ParseRational(s);
}

public static class ClipProbe
{
    public static async Task<ClipTechInfo> ProbeAsync(string ffprobePath, string file, IMediaProcess? process = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(ffprobePath) || !File.Exists(ffprobePath)) throw new InvalidOperationException("未找到 ffprobe.exe");
        if (!File.Exists(file)) throw new FileNotFoundException("视频文件不存在", file);
        return ToClipTechInfo(file, await FfprobeProbe.ProbeAsync(ffprobePath, file, process, ct).ConfigureAwait(false));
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
            (info.HasAudio, info.AudioCodec, info.AudioProfile, info.AudioSampleRate, info.AudioChannels, info.AudioChannelLayout) =
                (true, a.Codec, a.Profile, a.SampleRate, a.Channels, a.ChannelLayout);
        return info;
    }

    public static string DescribeMismatch(ClipTechInfo a, ClipTechInfo b)
    {
        var diffs = new List<string>();
        if (Differs(a.VideoCodec, b.VideoCodec)) diffs.Add($"视频编码 {a.VideoCodec}≠{b.VideoCodec}");
        if (Differs(a.VideoProfile, b.VideoProfile)) diffs.Add($"Profile {a.VideoProfile}≠{b.VideoProfile}");
        if (a.Width != b.Width || a.Height != b.Height) diffs.Add($"分辨率 {a.Width}×{a.Height}≠{b.Width}×{b.Height}");
        if (Differs(a.PixelFormat, b.PixelFormat)) diffs.Add($"像素格式 {a.PixelFormat}≠{b.PixelFormat}");
        if (Differs(a.RFrameRate, b.RFrameRate) || Differs(a.AvgFrameRate, b.AvgFrameRate)) diffs.Add($"帧率 {a.AvgFrameRate}≠{b.AvgFrameRate}");
        if (Differs(a.TimeBase, b.TimeBase)) diffs.Add($"时间基 {a.TimeBase}≠{b.TimeBase}");
        if (a.HasAudio != b.HasAudio) diffs.Add("音频流有无不一致");
        else if (a.HasAudio)
        {
            if (Differs(a.AudioCodec, b.AudioCodec)) diffs.Add($"音频编码 {a.AudioCodec}≠{b.AudioCodec}");
            if (a.AudioSampleRate != b.AudioSampleRate) diffs.Add($"采样率 {a.AudioSampleRate}≠{b.AudioSampleRate}");
            if (a.AudioChannels != b.AudioChannels) diffs.Add($"声道 {a.AudioChannels}≠{b.AudioChannels}");
            if (Differs(a.AudioChannelLayout, b.AudioChannelLayout)) diffs.Add($"声道布局 {a.AudioChannelLayout}≠{b.AudioChannelLayout}");
        }
        return diffs.Count == 0 ? "参数一致" : string.Join("；", diffs);
    }
    private static bool Differs(string a, string b) => !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
