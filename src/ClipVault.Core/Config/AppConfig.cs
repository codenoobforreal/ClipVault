using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipVault.Config;

/// <summary>
/// 根目录 config.json：自定义工具路径、默认预览画质、快进步长与关键帧解析/缓存参数。
/// 所有数值字段在读入与保存时收敛到合法范围（<see cref="Normalize"/>），缺失字段取默认值。
/// </summary>
public sealed class AppConfig
{
    public const int MinKeyframeWindowSeconds = 1;
    public const int MaxKeyframeWindowSeconds = 120;
    public const int MinKeyframeThreads = 1;
    public const int MaxKeyframeThreads = 8;
    public const int MinKeyframeCacheCapacity = 1;
    public const int MaxKeyframeCacheCapacity = 2000;
    public const int MinKeyframeCacheTtlDays = 1;
    public const int MaxKeyframeCacheTtlDays = 90;
    public const int MinSeekStepSeconds = 1;
    public const int MaxSeekStepSeconds = 60;
    public const int DefaultKeyframeWindowSeconds = 15;
    public const int DefaultKeyframeThreads = 1;
    public const int DefaultKeyframeCacheCapacity = 200;
    public const int DefaultKeyframeCacheTtlDays = 7;
    public const int DefaultSeekStepSeconds = 5;
    public const int MinVolumePercent = 0;
    public const int MaxVolumePercent = 100;
    public const int DefaultVolumePercent = 100;

    /// <summary>自定义 ffmpeg.exe 路径；为空时使用 runtime/ffmpeg/ 或 PATH。</summary>
    public string? FfmpegPath { get; set; }

    /// <summary>自定义 ffprobe.exe 路径。</summary>
    public string? FfprobePath { get; set; }

    /// <summary>自定义 libmpv-2.dll 路径。</summary>
    public string? LibmpvPath { get; set; }

    /// <summary>默认预览画质：source / 1080p / 720p / 480p。</summary>
    public string DefaultQuality { get; set; } = "source";

    /// <summary>关键帧优先窗口半径（秒）：播放头前后各解析这么多。</summary>
    public int KeyframeWindowSeconds { get; set; } = DefaultKeyframeWindowSeconds;

    /// <summary>关键帧扫描线程数（ffprobe -threads）。</summary>
    public int KeyframeThreads { get; set; } = DefaultKeyframeThreads;

    /// <summary>关键帧缓存条数上限（超出按最近使用淘汰）。</summary>
    public int KeyframeCacheCapacity { get; set; } = DefaultKeyframeCacheCapacity;

    /// <summary>关键帧缓存保留天数（按最近使用时间滚动过期）。</summary>
    public int KeyframeCacheTtlDays { get; set; } = DefaultKeyframeCacheTtlDays;

    /// <summary>←/→ 快捷键快进/快退步长（秒）。</summary>
    public int SeekStepSeconds { get; set; } = DefaultSeekStepSeconds;

    /// <summary>应用内监听音量（0–100）；仅影响播放与剪辑预览，不改变导出音轨。</summary>
    public int VolumePercent { get; set; } = DefaultVolumePercent;

    /// <summary>监听静音开关；重新启动后保留。</summary>
    public bool Muted { get; set; }

    /// <summary>剪辑台时间轴是否显示缩略图条（关闭后不启动抽帧且不占轨道空间；已有缓存保留）。</summary>
    public bool ShowThumbnails { get; set; } = true;

    /// <summary>剪辑台时间轴是否显示声波图（无音轨时显示「无音频」；关闭后不启动解码且不占轨道空间）。</summary>
    public bool ShowWaveform { get; set; } = true;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly AppJsonContext JsonContext = new(JsonOptions);

    /// <summary>把越界或非法的字段收敛到合法范围/默认值（工具路径去空白，空串视为未设置）。</summary>
    public void Normalize()
    {
        FfmpegPath = NullIfBlank(FfmpegPath);
        FfprobePath = NullIfBlank(FfprobePath);
        LibmpvPath = NullIfBlank(LibmpvPath);
        DefaultQuality = DefaultQuality is "source" or "1080p" or "720p" or "480p" ? DefaultQuality : "source";
        KeyframeWindowSeconds = Math.Clamp(KeyframeWindowSeconds, MinKeyframeWindowSeconds, MaxKeyframeWindowSeconds);
        KeyframeThreads = Math.Clamp(KeyframeThreads, MinKeyframeThreads, MaxKeyframeThreads);
        KeyframeCacheCapacity = Math.Clamp(KeyframeCacheCapacity, MinKeyframeCacheCapacity, MaxKeyframeCacheCapacity);
        KeyframeCacheTtlDays = Math.Clamp(KeyframeCacheTtlDays, MinKeyframeCacheTtlDays, MaxKeyframeCacheTtlDays);
        SeekStepSeconds = Math.Clamp(SeekStepSeconds, MinSeekStepSeconds, MaxSeekStepSeconds);
        VolumePercent = Math.Clamp(VolumePercent, MinVolumePercent, MaxVolumePercent);
    }

    public AppConfig Clone() => new()
    {
        FfmpegPath = FfmpegPath,
        FfprobePath = FfprobePath,
        LibmpvPath = LibmpvPath,
        DefaultQuality = DefaultQuality,
        KeyframeWindowSeconds = KeyframeWindowSeconds,
        KeyframeThreads = KeyframeThreads,
        KeyframeCacheCapacity = KeyframeCacheCapacity,
        KeyframeCacheTtlDays = KeyframeCacheTtlDays,
        SeekStepSeconds = SeekStepSeconds,
        VolumePercent = VolumePercent,
        Muted = Muted,
        ShowThumbnails = ShowThumbnails,
        ShowWaveform = ShowWaveform,
    };

    private static string? NullIfBlank(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    public static AppConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var created = new AppConfig();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(path, JsonSerializer.Serialize(created, JsonContext.AppConfig));
            }
            catch
            {
                // 只读介质等场景忽略
            }
            return created;
        }

        try
        {
            var json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize(json, JsonContext.AppConfig) ?? new AppConfig();
            cfg.Normalize();
            return cfg;
        }
        catch
        {
            return new AppConfig();
        }
    }

    /// <summary>收敛字段后写回 config.json；失败（只读介质等）返回 false，不抛异常。</summary>
    public bool TrySave(string path)
    {
        try
        {
            Normalize();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonContext.AppConfig));
            return true;
        }
        catch
        {
            return false;
        }
    }
}
