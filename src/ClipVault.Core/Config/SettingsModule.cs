using System.Text.Json;
using System.Text.Json.Serialization;
using ClipVault.Editing;

namespace ClipVault.Config;

/// <summary>设置 module：独占 config.json 的读取、规范化、保存与设置文件导入导出；外部只读 Current，写入只经类型化操作并触发 Changed(previous, current)。</summary>
public sealed class SettingsModule
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
    private static readonly AppJsonContext JsonContext = new(JsonOptions);

    private readonly string _configPath;
    private AppConfig _current;

    public SettingsModule(string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath)) throw new ArgumentException("配置路径为空", nameof(configPath));
        _configPath = Path.GetFullPath(configPath);
        _current = LoadOrCreate(_configPath);
    }

    /// <summary>当前生效配置快照；调用方只读，不得修改其字段。</summary>
    public AppConfig Current => _current;

    public ExportOptions CurrentExportOptions => ExportOptions.FromConfig(_current);

    /// <summary>配置变更通知：参数为变更前快照与变更后快照。</summary>
    public event Action<AppConfig, AppConfig>? Changed;

    /// <summary>比较前后快照，产出本次变更中需立即套用的部分（ADR-0009：分类由设置 module 独占，界面只按清单套用）；仅下次启动生效字段或音量/静音变化时返回空清单。</summary>
    public static ImmediateSettingsPatch DiffImmediate(AppConfig previous, AppConfig current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        return new ImmediateSettingsPatch
        {
            ThemeMode = previous.ThemeMode != current.ThemeMode,
            WaveformHeight = previous.WaveformHeight != current.WaveformHeight,
            ShowKeyframeDensity = previous.ShowKeyframeDensity != current.ShowKeyframeDensity,
            WheelSensitivity = previous.WheelSensitivity != current.WheelSensitivity,
            WheelInvert = previous.WheelInvert != current.WheelInvert,
            WheelZoomModifierKey = previous.WheelZoomModifierKey != current.WheelZoomModifierKey,
            WheelFrameModifierKey = previous.WheelFrameModifierKey != current.WheelFrameModifierKey,
            WheelKeyframeModifierKey = previous.WheelKeyframeModifierKey != current.WheelKeyframeModifierKey,
            SegmentModifierKey = previous.SegmentModifierKey != current.SegmentModifierKey,
            ShowThumbnails = previous.ShowThumbnails != current.ShowThumbnails,
            ShowWaveform = previous.ShowWaveform != current.ShowWaveform,
            TimecodeDisplay = previous.TimecodeDisplay != current.TimecodeDisplay,
            VideoScaling = previous.VideoScaling != current.VideoScaling,
            HardwareDecode = previous.HardwareDecode != current.HardwareDecode,
            KeyframeCacheCapacity = previous.KeyframeCacheCapacity != current.KeyframeCacheCapacity,
            KeyframeCacheTtlDays = previous.KeyframeCacheTtlDays != current.KeyframeCacheTtlDays,
        };
    }

    /// <summary>从最新当前值克隆一份设置草稿供设置对话框编辑。</summary>
    public AppConfig CreateDraft() => _current.Clone();

    /// <summary>提交设置对话框草稿：保留最新音量/静音字段，规范化后应用并落盘；返回是否写盘成功。</summary>
    public bool Commit(AppConfig draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var next = draft.Clone();
        var latest = _current;
        next.VolumePercent = latest.VolumePercent;
        next.Muted = latest.Muted;
        return ApplyAndSave(next);
    }

    /// <summary>写入播放器实时音量/静音（防抖由界面层负责）；返回是否写盘成功。</summary>
    public bool SetPlaybackVolume(int percent, bool muted)
    {
        var next = _current.Clone();
        next.VolumePercent = percent;
        next.Muted = muted;
        return ApplyAndSave(next);
    }

    /// <summary>保存剪辑台缩略图/声波显示开关；返回是否写盘成功。</summary>
    public bool SaveEditDisplayFlags(bool showThumbnails, bool showWaveform)
    {
        var next = _current.Clone();
        next.ShowThumbnails = showThumbnails;
        next.ShowWaveform = showWaveform;
        return ApplyAndSave(next);
    }

    /// <summary>保存导出默认值并可选关闭导出选项对话框；返回是否写盘成功。</summary>
    public bool SaveExportDefaults(ExportOptions options, bool skipDialog)
    {
        ArgumentNullException.ThrowIfNull(options);
        var next = _current.Clone();
        options.ApplyToConfig(next);
        if (skipDialog) next.ShowExportDialog = false;
        return ApplyAndSave(next);
    }

    /// <summary>把一份设置草稿导出为独立 JSON 文件（含 schemaVersion）；不修改当前配置。</summary>
    public static bool TryExportDraft(AppConfig draft, string path, out string error)
    {
        error = "";
        try
        {
            var copy = draft.Clone();
            copy.Normalize();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonContext.AppConfig));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>导入设置文件为草稿：schemaVersion 高于当前版本直接拒绝；空白/损坏/非对象报错；成功后返回收敛后的草稿。</summary>
    public static bool TryImportDraft(string path, out AppConfig? imported, out string error)
    {
        imported = null;
        error = "";
        try
        {
            if (!File.Exists(path))
            {
                error = "设置文件不存在";
                return false;
            }
            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "设置文件为空";
                return false;
            }
            var cfg = JsonSerializer.Deserialize(json, JsonContext.AppConfig);
            if (cfg is null)
            {
                error = "设置文件内容无效";
                return false;
            }
            if (cfg.SchemaVersion > AppConfig.CurrentSchemaVersion)
            {
                error = $"设置文件版本更高（schemaVersion={cfg.SchemaVersion}，当前支持 {AppConfig.CurrentSchemaVersion}），已拒绝导入";
                return false;
            }
            cfg.Normalize();
            imported = cfg;
            return true;
        }
        catch (Exception ex)
        {
            error = "无法读取设置文件：" + ex.Message;
            return false;
        }
    }

    private bool ApplyAndSave(AppConfig next)
    {
        var previous = _current;
        next.Normalize();
        _current = next;
        bool saved = TrySaveFile(_configPath, next);
        Changed?.Invoke(previous, next);
        return saved;
    }

    private static AppConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var created = new AppConfig();
            created.Normalize();
            TrySaveFile(path, created);
            return created;
        }
        try
        {
            var cfg = JsonSerializer.Deserialize(File.ReadAllText(path), JsonContext.AppConfig) ?? new AppConfig();
            if (cfg.SchemaVersion > AppConfig.CurrentSchemaVersion)
            {
                DiagLog.Write($"config schema newer than supported ({cfg.SchemaVersion} > {AppConfig.CurrentSchemaVersion}); using defaults");
                return new AppConfig();
            }
            cfg.Normalize();
            return cfg;
        }
        catch (Exception ex)
        {
            DiagLog.Write("config load failed: " + ex.Message);
            return new AppConfig();
        }
    }

    private static bool TrySaveFile(string path, AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(cfg, JsonContext.AppConfig));
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>本次配置变更中需立即套用的字段清单：由 <see cref="SettingsModule.DiffImmediate"/> 独占产出，界面按清单套用，不再各自比较字段。</summary>
public sealed record ImmediateSettingsPatch
{
    public bool ThemeMode { get; init; }
    public bool WaveformHeight { get; init; }
    public bool ShowKeyframeDensity { get; init; }
    public bool WheelSensitivity { get; init; }
    public bool WheelInvert { get; init; }
    public bool WheelZoomModifierKey { get; init; }
    public bool WheelFrameModifierKey { get; init; }
    public bool WheelKeyframeModifierKey { get; init; }
    public bool SegmentModifierKey { get; init; }
    public bool ShowThumbnails { get; init; }
    public bool ShowWaveform { get; init; }
    public bool TimecodeDisplay { get; init; }
    public bool VideoScaling { get; init; }
    public bool HardwareDecode { get; init; }
    public bool KeyframeCacheCapacity { get; init; }
    public bool KeyframeCacheTtlDays { get; init; }

    /// <summary>16 项即时生效字段均未变化：界面无需套用。</summary>
    public bool IsEmpty =>
        !ThemeMode && !WaveformHeight && !ShowKeyframeDensity && !WheelSensitivity && !WheelInvert
        && !WheelZoomModifierKey && !WheelFrameModifierKey && !WheelKeyframeModifierKey && !SegmentModifierKey
        && !ShowThumbnails && !ShowWaveform && !TimecodeDisplay && !VideoScaling && !HardwareDecode
        && !KeyframeCacheCapacity && !KeyframeCacheTtlDays;
}
