using System.Globalization;
using System.Text;
using ClipVault.Config;

namespace ClipVault.Editing;

/// <summary>无损导出选项（仅 stream copy，无重编码）：容器、保留/剔除模式、保留轨道、faststart、元数据/章节、覆盖策略、目录与命名模板。</summary>
public sealed class ExportOptions
{
    public string Container { get; set; } = AppConfig.DefaultExportContainer;
    public string CutMode { get; set; } = AppConfig.DefaultExportCutMode;
    public bool KeepAudio { get; set; } = true;
    public bool KeepSubtitles { get; set; }
    public bool FastStart { get; set; } = true;
    public bool KeepMetadata { get; set; }
    public bool KeepChapters { get; set; }
    public string Overwrite { get; set; } = AppConfig.DefaultExportOverwrite;
    public string FileNameTemplate { get; set; } = AppConfig.DefaultExportFileNameTemplate;
    public string OutputDirectory { get; set; } = "";
    public bool RevealAfter { get; set; }
    /// <summary>合并导出成功后自动入库；单段裁剪结果不自动入库。</summary>
    public bool AutoIngest { get; set; } = true;

    public ExportOptions Normalize()
    {
        Container = Pick(Container, AppConfig.ExportContainers, AppConfig.DefaultExportContainer);
        CutMode = Pick(CutMode, AppConfig.ExportCutModes, AppConfig.DefaultExportCutMode);
        Overwrite = Pick(Overwrite, AppConfig.ExportOverwrites, AppConfig.DefaultExportOverwrite);
        OutputDirectory = (OutputDirectory ?? "").Trim();
        FileNameTemplate = string.IsNullOrWhiteSpace(FileNameTemplate) ? AppConfig.DefaultExportFileNameTemplate : FileNameTemplate.Trim();
        return this;
    }

    public ExportOptions Clone() => (ExportOptions)MemberwiseClone();

    /// <summary>仅合并结果（多段拼接）且未关闭自动入库开关时自动入库；单段裁剪默认不自动入库。</summary>
    public bool ShouldAutoIngest(MergeResult? result)
        => AutoIngest && result != null && result.SegmentCount > 1 && result.Mode != "single-cut";

    public string Extension => ExtensionOf(Container);

    public string MuxerName => MuxerOf(Container);

    public static string ExtensionOf(string? container) => Pick(container, AppConfig.ExportContainers, AppConfig.DefaultExportContainer) switch
    {
        "mov" => ".mov",
        "mkv" => ".mkv",
        "ts" => ".ts",
        _ => ".mp4",
    };

    public static string MuxerOf(string? container) => Pick(container, AppConfig.ExportContainers, AppConfig.DefaultExportContainer) switch
    {
        "mov" => "mov",
        "mkv" => "matroska",
        "ts" => "mpegts",
        _ => "mp4",
    };

    public static ExportOptions FromConfig(AppConfig cfg) => new ExportOptions
    {
        Container = cfg.ExportContainer,
        CutMode = cfg.ExportCutMode,
        KeepAudio = cfg.ExportKeepAudio,
        KeepSubtitles = cfg.ExportKeepSubtitles,
        FastStart = cfg.ExportFastStart,
        KeepMetadata = cfg.ExportKeepMetadata,
        KeepChapters = cfg.ExportKeepChapters,
        Overwrite = cfg.ExportOverwrite,
        FileNameTemplate = cfg.ExportFileNameTemplate,
        OutputDirectory = cfg.ExportDirectory ?? "",
        RevealAfter = cfg.ExportRevealAfter,
        AutoIngest = cfg.ExportAutoIngest,
    }.Normalize();

    public void ApplyToConfig(AppConfig cfg)
    {
        var opts = Clone().Normalize();
        cfg.ExportContainer = opts.Container;
        cfg.ExportCutMode = opts.CutMode;
        cfg.ExportKeepAudio = opts.KeepAudio;
        cfg.ExportKeepSubtitles = opts.KeepSubtitles;
        cfg.ExportFastStart = opts.FastStart;
        cfg.ExportKeepMetadata = opts.KeepMetadata;
        cfg.ExportKeepChapters = opts.KeepChapters;
        cfg.ExportOverwrite = opts.Overwrite;
        cfg.ExportFileNameTemplate = opts.FileNameTemplate;
        cfg.ExportDirectory = opts.OutputDirectory.Length > 0 ? opts.OutputDirectory : null;
        cfg.ExportRevealAfter = opts.RevealAfter;
        cfg.ExportAutoIngest = opts.AutoIngest;
    }

    private static string Pick(string? value, string[] allowed, string fallback)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        return Array.IndexOf(allowed, v) >= 0 ? v : fallback;
    }
}

/// <summary>导出文件名模板：支持 {name} 源视频名、{mode} cut/merged/removed、{timestamp} 时间戳、{count} 片段数。</summary>
public static class ExportNaming
{
    public static string ModeToken(string cutMode, int segmentCount)
        => cutMode == "remove" ? "removed" : segmentCount > 1 ? "merged" : "cut";

    public static string SuggestBaseName(string? template, string sourcePath, string cutMode, int segmentCount, DateTime now)
    {
        string pattern = string.IsNullOrWhiteSpace(template) ? AppConfig.DefaultExportFileNameTemplate : template.Trim();
        string name = Path.GetFileNameWithoutExtension(sourcePath);
        string result = pattern
            .Replace("{name}", name, StringComparison.OrdinalIgnoreCase)
            .Replace("{mode}", ModeToken(cutMode, segmentCount), StringComparison.OrdinalIgnoreCase)
            .Replace("{timestamp}", now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{count}", segmentCount.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(result.Length);
        foreach (char c in result)
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string cleaned = sb.ToString().Trim().TrimEnd('.');
        return cleaned.Length == 0 ? name + "_" + ModeToken(cutMode, segmentCount) : cleaned;
    }
}

/// <summary>导出片段规划：保留模式按原顺序导出选中片段；剔除模式以全片 [0,duration] 减去选中片段（重叠合并）的补集作为导出段。</summary>
public static class ExportPlanner
{
    public const double MinSegmentSeconds = 0.001;

    public static List<ClipSegment> BuildEffectiveSegments(IReadOnlyList<ClipSegment> selected, double duration, string cutMode)
    {
        if (cutMode != "remove")
        {
            var keep = new List<ClipSegment>(selected.Count);
            for (int i = 0; i < selected.Count; i++)
            {
                var s = selected[i];
                keep.Add(new ClipSegment
                {
                    SourcePath = s.SourcePath,
                    StartSeconds = s.StartSeconds,
                    EndSeconds = s.EndSeconds,
                    GenerationIndex = s.GenerationIndex,
                    Index = i + 1,
                });
            }
            return keep;
        }
        var result = new List<ClipSegment>();
        if (duration <= 0 || selected.Count == 0)
            return result;
        var ordered = selected.OrderBy(s => s.StartSeconds).ThenBy(s => s.EndSeconds).ToList();
        double cursor = 0;
        string source = selected[0].SourcePath;
        foreach (var s in ordered)
        {
            double start = Math.Clamp(s.StartSeconds, 0, duration);
            double end = Math.Clamp(s.EndSeconds, 0, duration);
            if (end <= start)
                continue;
            if (start - cursor > MinSegmentSeconds)
                AddGap(result, source, cursor, start);
            cursor = Math.Max(cursor, end);
        }
        if (duration - cursor > MinSegmentSeconds)
            AddGap(result, source, cursor, duration);
        return result;
    }

    private static void AddGap(List<ClipSegment> result, string source, double start, double end)
        => result.Add(new ClipSegment { SourcePath = source, StartSeconds = start, EndSeconds = end, Index = result.Count + 1 });
}
