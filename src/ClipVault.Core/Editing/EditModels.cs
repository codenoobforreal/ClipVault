using System.Globalization;

namespace ClipVault.Editing;

/// <summary>待裁剪/合并的一个片段：原片上的 [StartSeconds, EndSeconds] 区间，裁剪点落在关键帧上。</summary>
public sealed class ClipSegment
{
    public string SourcePath { get; set; } = "";
    public double StartSeconds { get; set; }
    public double EndSeconds { get; set; }

    /// <summary>生成序号（“第 x 个片段”）：创建时分配、单调递增、不复用，不随拖拽/重排/分割改变。</summary>
    public int GenerationIndex { get; set; } = 1;

    /// <summary>排列序号（1 起始、随列表顺序连续重算）：拖拽排序/按开始时间重排/删除/分割后变化，导出按此顺序。</summary>
    public int Index { get; set; } = 1;

    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);

    public string TimeRangeText =>
        $"{FormatSeconds(StartSeconds)} → {FormatSeconds(EndSeconds)}";

    /// <summary>片段身份文案：生成序号（第 x 个片段）。</summary>
    public string GenerationText => $"第 {GenerationIndex} 个片段";

    /// <summary>片段列表中的排列位置（与生成序号区分）。</summary>
    public string PositionText => $"位置 {Index}";

    public string SummaryText =>
        $"{GenerationText}（{PositionText}）. {TimeRangeText}（{DurationSeconds:0.00}s）";

    /// <summary>卡片副标题：时长（两位小数）。</summary>
    public string DurationText => DurationSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s";

    /// <summary>界面选中标记（集合重建时由工作台写入）。</summary>
    public bool IsSelected { get; set; }

    /// <summary>配色色位（1..10，由工作台按 <see cref="SegmentPalette"/> 计算；卡片左侧色条与时间轴共用）。</summary>
    public int ColorSlot { get; set; } = 1;

    public static string FormatSeconds(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        return seconds.ToString("0.000", CultureInfo.InvariantCulture) + "s";
    }
}

/// <summary>
/// 时间轴上叠加显示的片段区间（供 TimelineCanvas 绘制）：Index 为标签数字，IsSelected 高亮当前选中片段，
/// GenerationIndex 用于重叠命中优先级（最新创建者优先）与兜底配色，ColorSlot 为 1..10 色位。
/// </summary>
public readonly record struct SegmentRange(
    double Start,
    double End,
    int Index,
    bool IsSelected = false,
    int GenerationIndex = 0,
    int ColorSlot = 1);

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

/// <summary>导出结果：单段裁剪，或参数一致的多段无损合并。</summary>
public sealed class MergeResult
{
    public string OutputPath { get; set; } = "";
    public int SegmentCount { get; set; }
    /// <summary>true 表示无损剪辑（裁剪或参数一致的 concat copy）。</summary>
    public bool Lossless { get; set; }
    /// <summary>single-cut / concat-copy。</summary>
    public string Mode { get; set; } = "";
    public double DurationSeconds { get; set; }
    public long SizeBytes { get; set; }
    public long ElapsedMs { get; set; }
    public string Message { get; set; } = "";
    public List<SegmentCutResult> Segments { get; set; } = new();
    public List<string> Signatures { get; set; } = new();
}
