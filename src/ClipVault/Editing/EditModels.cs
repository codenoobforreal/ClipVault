using System.Globalization;

namespace ClipVault.Editing;

/// <summary>待裁剪/合并的一个片段：原片上的 [StartSeconds, EndSeconds] 区间，裁剪点落在关键帧上。</summary>
public sealed class ClipSegment
{
    public string SourcePath { get; set; } = "";
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public int Index { get; set; } = 1;

    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);

    public string TimeRangeText =>
        $"{FormatSeconds(StartSeconds)} → {FormatSeconds(EndSeconds)}";

    public string SummaryText =>
        $"{Index}. {TimeRangeText}（{DurationSeconds:0.00}s）";

    public static string FormatSeconds(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        return seconds.ToString("0.000", CultureInfo.InvariantCulture) + "s";
    }
}

/// <summary>时间轴上叠加显示的片段区间（供 TimelineControl 绘制）。</summary>
public readonly record struct SegmentRange(double Start, double End, int Index);

/// <summary>FFmpeg -progress 进度回报（单段裁剪与多段合并共用，Fraction 为整体进度）。</summary>
public sealed class EditProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public string Phase { get; init; } = "";
    public int SegmentIndex { get; init; }
    public int SegmentCount { get; init; }
}

/// <summary>单段裁剪结果（服务内部与单段导出共用）。</summary>
public sealed class SegmentCutResult
{
    public string SourcePath { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public long SizeBytes { get; set; }
    public string Signature { get; set; } = "";
    public long CutMs { get; set; }
}

/// <summary>导出结果：单段裁剪、参数一致的无损合并，或参数不一致时的重编码合并。</summary>
public sealed class MergeResult
{
    public string OutputPath { get; set; } = "";
    public int SegmentCount { get; set; }
    /// <summary>true 表示无损剪辑（裁剪或参数一致的 concat copy）；false 表示重编码合并。</summary>
    public bool Lossless { get; set; }
    /// <summary>single-cut / concat-copy / reencode-concat。</summary>
    public string Mode { get; set; } = "";
    public double DurationSeconds { get; set; }
    public long SizeBytes { get; set; }
    public long ElapsedMs { get; set; }
    public string Message { get; set; } = "";
    public string MismatchSummary { get; set; } = "";
    public List<SegmentCutResult> Segments { get; set; } = new();
    public List<string> Signatures { get; set; } = new();
}
