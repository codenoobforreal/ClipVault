using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipVault.Config;

/// <summary>根目录 config.json：工具路径、预览画质、快进步长与关键帧解析/缓存参数；数值字段读写时经 Normalize 收敛，缺失取默认值。</summary>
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

    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public string? LibmpvPath { get; set; }
    public string DefaultQuality { get; set; } = "source";
    public int KeyframeWindowSeconds { get; set; } = DefaultKeyframeWindowSeconds;
    public int KeyframeThreads { get; set; } = DefaultKeyframeThreads;
    public int KeyframeCacheCapacity { get; set; } = DefaultKeyframeCacheCapacity;
    public int KeyframeCacheTtlDays { get; set; } = DefaultKeyframeCacheTtlDays;
    public int SeekStepSeconds { get; set; } = DefaultSeekStepSeconds;
    /// <summary>应用内监听音量（0–100）；仅影响播放与剪辑预览，不改变导出音轨。</summary>
    public int VolumePercent { get; set; } = DefaultVolumePercent;
    public bool Muted { get; set; }
    /// <summary>关闭后不启动抽帧/解码且不占轨道空间；已有缓存保留。</summary>
    public bool ShowThumbnails { get; set; } = true;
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

    public AppConfig Clone() => (AppConfig)MemberwiseClone();

    private static string? NullIfBlank(string? value) => value?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    public static AppConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var created = new AppConfig();
            created.TrySave(path); // 只读介质等场景忽略
            return created;
        }
        try
        {
            var cfg = JsonSerializer.Deserialize(File.ReadAllText(path), JsonContext.AppConfig) ?? new AppConfig();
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
