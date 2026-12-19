namespace ClipVault.Config;

/// <summary>根目录 config.json 与设置导出文件（同一结构，schemaVersion 单调递增、导入拒绝更高版本）：工具路径、播放/剪辑台/导出/交互/主题参数；数值字段读写时经 Normalize 收敛，缺失取默认值。</summary>
public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 1;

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
    public const int MinWaveformHeight = 24;
    public const int MaxWaveformHeight = 80;
    public const int DefaultWaveformHeight = 40;
    public const int MinWheelSensitivity = 10;
    public const int MaxWheelSensitivity = 100;
    public const int DefaultWheelSensitivity = 50;
    public const string DefaultThemeMode = "dark";
    public const string DefaultVideoScaling = "fit";
    public const string DefaultTimecodeDisplay = "seconds";
    public const string DefaultModifierKey = "ctrl";
    public const string DefaultWheelZoomModifier = "ctrl";
    public const string DefaultWheelFrameModifier = "alt";
    public const string DefaultWheelKeyframeModifier = "shift";
    public const string DefaultExportContainer = "mp4";
    public const string DefaultExportCutMode = "keep";
    public const string DefaultExportOverwrite = "ask";
    public const string DefaultExportFileNameTemplate = "{name}_{mode}_{timestamp}";

    public static readonly string[] ThemeModes = ["dark", "light", "system"];
    public static readonly string[] VideoScalings = ["fit", "fill", "original"];
    public static readonly string[] TimecodeDisplays = ["seconds", "frames"];
    public static readonly string[] ModifierKeys = ["ctrl", "alt", "shift"];
    public static readonly string[] ExportContainers = ["mp4", "mov", "mkv", "ts"];
    public static readonly string[] ExportCutModes = ["keep", "remove"];
    public static readonly string[] ExportOverwrites = ["ask", "overwrite", "rename"];

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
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
    public bool ShowKeyframeDensity { get; set; } = true;
    public int WaveformHeight { get; set; } = DefaultWaveformHeight;
    public string ThemeMode { get; set; } = DefaultThemeMode;
    public string VideoScaling { get; set; } = DefaultVideoScaling;
    public string TimecodeDisplay { get; set; } = DefaultTimecodeDisplay;
    public bool HardwareDecode { get; set; } = true;
    public bool ConfirmOnClose { get; set; } = true;
    public bool AskOnOpenNewFile { get; set; } = true;
    public bool ShowExportDialog { get; set; } = true;
    public string SegmentModifierKey { get; set; } = DefaultModifierKey;
    public string WheelZoomModifierKey { get; set; } = DefaultWheelZoomModifier;
    public string WheelFrameModifierKey { get; set; } = DefaultWheelFrameModifier;
    public string WheelKeyframeModifierKey { get; set; } = DefaultWheelKeyframeModifier;
    public int WheelSensitivity { get; set; } = DefaultWheelSensitivity;
    public bool WheelInvert { get; set; }
    public string ExportContainer { get; set; } = DefaultExportContainer;
    public string ExportCutMode { get; set; } = DefaultExportCutMode;
    public bool ExportKeepAudio { get; set; } = true;
    public bool ExportKeepSubtitles { get; set; }
    public bool ExportFastStart { get; set; } = true;
    public bool ExportKeepMetadata { get; set; }
    public bool ExportKeepChapters { get; set; }
    public string ExportOverwrite { get; set; } = DefaultExportOverwrite;
    public string ExportFileNameTemplate { get; set; } = DefaultExportFileNameTemplate;
    public string? ExportDirectory { get; set; }
    public bool ExportRevealAfter { get; set; }
    /// <summary>合并导出的新视频成功后自动入库（单段裁剪不自动入库）。</summary>
    public bool ExportAutoIngest { get; set; } = true;

    public void Normalize()
    {
        SchemaVersion = CurrentSchemaVersion;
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
        WaveformHeight = Math.Clamp(WaveformHeight, MinWaveformHeight, MaxWaveformHeight);
        ThemeMode = ClampChoice(ThemeMode, ThemeModes, DefaultThemeMode);
        VideoScaling = ClampChoice(VideoScaling, VideoScalings, DefaultVideoScaling);
        TimecodeDisplay = ClampChoice(TimecodeDisplay, TimecodeDisplays, DefaultTimecodeDisplay);
        SegmentModifierKey = ClampChoice(SegmentModifierKey, ModifierKeys, DefaultModifierKey);
        WheelZoomModifierKey = ClampChoice(WheelZoomModifierKey, ModifierKeys, DefaultWheelZoomModifier);
        WheelFrameModifierKey = ClampChoice(WheelFrameModifierKey, ModifierKeys, DefaultWheelFrameModifier);
        WheelKeyframeModifierKey = ClampChoice(WheelKeyframeModifierKey, ModifierKeys, DefaultWheelKeyframeModifier);
        WheelSensitivity = Math.Clamp(WheelSensitivity, MinWheelSensitivity, MaxWheelSensitivity);
        ExportContainer = ClampChoice(ExportContainer, ExportContainers, DefaultExportContainer);
        ExportCutMode = ClampChoice(ExportCutMode, ExportCutModes, DefaultExportCutMode);
        ExportOverwrite = ClampChoice(ExportOverwrite, ExportOverwrites, DefaultExportOverwrite);
        ExportDirectory = NullIfBlank(ExportDirectory);
        ExportFileNameTemplate = string.IsNullOrWhiteSpace(ExportFileNameTemplate) ? DefaultExportFileNameTemplate : ExportFileNameTemplate.Trim();
    }

    public AppConfig Clone() => (AppConfig)MemberwiseClone();

    /// <summary>把另一份配置（含全部新增字段）复制到当前实例；调用方负责 Normalize 与 TrySave。</summary>
    public void CopyFrom(AppConfig other)
    {
        ArgumentNullException.ThrowIfNull(other);
        SchemaVersion = other.SchemaVersion;
        FfmpegPath = other.FfmpegPath;
        FfprobePath = other.FfprobePath;
        LibmpvPath = other.LibmpvPath;
        DefaultQuality = other.DefaultQuality;
        KeyframeWindowSeconds = other.KeyframeWindowSeconds;
        KeyframeThreads = other.KeyframeThreads;
        KeyframeCacheCapacity = other.KeyframeCacheCapacity;
        KeyframeCacheTtlDays = other.KeyframeCacheTtlDays;
        SeekStepSeconds = other.SeekStepSeconds;
        VolumePercent = other.VolumePercent;
        Muted = other.Muted;
        ShowThumbnails = other.ShowThumbnails;
        ShowWaveform = other.ShowWaveform;
        ShowKeyframeDensity = other.ShowKeyframeDensity;
        WaveformHeight = other.WaveformHeight;
        ThemeMode = other.ThemeMode;
        VideoScaling = other.VideoScaling;
        TimecodeDisplay = other.TimecodeDisplay;
        HardwareDecode = other.HardwareDecode;
        ConfirmOnClose = other.ConfirmOnClose;
        AskOnOpenNewFile = other.AskOnOpenNewFile;
        ShowExportDialog = other.ShowExportDialog;
        SegmentModifierKey = other.SegmentModifierKey;
        WheelZoomModifierKey = other.WheelZoomModifierKey;
        WheelFrameModifierKey = other.WheelFrameModifierKey;
        WheelKeyframeModifierKey = other.WheelKeyframeModifierKey;
        WheelSensitivity = other.WheelSensitivity;
        WheelInvert = other.WheelInvert;
        ExportContainer = other.ExportContainer;
        ExportCutMode = other.ExportCutMode;
        ExportKeepAudio = other.ExportKeepAudio;
        ExportKeepSubtitles = other.ExportKeepSubtitles;
        ExportFastStart = other.ExportFastStart;
        ExportKeepMetadata = other.ExportKeepMetadata;
        ExportKeepChapters = other.ExportKeepChapters;
        ExportOverwrite = other.ExportOverwrite;
        ExportFileNameTemplate = other.ExportFileNameTemplate;
        ExportDirectory = other.ExportDirectory;
        ExportRevealAfter = other.ExportRevealAfter;
        ExportAutoIngest = other.ExportAutoIngest;
    }

    private static string? NullIfBlank(string? value) => value?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    private static string ClampChoice(string? value, string[] allowed, string fallback)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        return Array.IndexOf(allowed, v) >= 0 ? v : fallback;
    }
}
