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
    /// <summary>排列序号（1 起始、随列表顺序连续重算）：拖拽排序/按时间重排/删除/分割后变化，导出按此顺序。</summary>
    public int Index { get; set; } = 1;
    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);
    public string TimeRangeText => $"{FormatSeconds(StartSeconds)} → {FormatSeconds(EndSeconds)}";
    public string GenerationText => $"第 {GenerationIndex} 个片段";
    public string PositionText => $"位置 {Index}";
    public string SummaryText => $"{GenerationText}（{PositionText}）. {TimeRangeText}（{DurationSeconds:0.00}s）";
    public string DurationText => DurationSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s";
    public bool IsSelected { get; set; }
    public int ColorSlot { get; set; } = 1;
    public static string FormatSeconds(double seconds)
        => (double.IsNaN(seconds) || seconds < 0 ? 0 : seconds).ToString("0.000", CultureInfo.InvariantCulture) + "s";
}

public readonly record struct SegmentRange(double Start, double End, int Index, bool IsSelected = false, int GenerationIndex = 0, int ColorSlot = 1);

public sealed class EditProgress
{
    public double Fraction { get; init; }
    public double OutSeconds { get; init; }
    public string Phase { get; init; } = "";
    public int SegmentIndex { get; init; }
    public int SegmentCount { get; init; }
}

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

public sealed class MergeResult
{
    public string OutputPath { get; set; } = "";
    public int SegmentCount { get; set; }
    /// <summary>true 表示无损剪辑（裁剪或参数一致的 concat copy）。</summary>
    public bool Lossless { get; set; }
    public string Mode { get; set; } = "";
    public double DurationSeconds { get; set; }
    public long SizeBytes { get; set; }
    public long ElapsedMs { get; set; }
    public string Message { get; set; } = "";
    public List<SegmentCutResult> Segments { get; set; } = new();
    public List<string> Signatures { get; set; } = new();
}
