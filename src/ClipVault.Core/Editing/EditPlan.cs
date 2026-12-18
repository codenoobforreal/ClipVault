using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>
/// 剪辑规划 module：持有当前原片 / 时长 / 关键帧与片段列表，
/// 统一裁剪点吸附与校验（起点必须是关键帧；终点必须是关键帧或片尾），
/// 导出入口自身再次校验每个片段，直接调用也无法交出非法裁剪点。
/// </summary>
public sealed class EditPlan
{
    private readonly List<ClipSegment> _segments = new();

    public string? OriginalPath { get; private set; }
    public double Duration { get; private set; }
    public IReadOnlyList<double> Keyframes { get; private set; } = Array.Empty<double>();
    public IReadOnlyList<ClipSegment> Segments => _segments;
    public int SegmentCount => _segments.Count;
    public bool HasSegments => _segments.Count > 0;
    public double TotalDurationSeconds => _segments.Sum(s => s.DurationSeconds);

    /// <summary>开始一次剪辑会话：登记原片与时长，清空关键帧与片段。</summary>
    public void Begin(string originalPath, double duration)
    {
        OriginalPath = originalPath;
        Duration = duration > 0 ? duration : 0;
        Keyframes = Array.Empty<double>();
        _segments.Clear();
    }

    public void SetKeyframes(IReadOnlyList<double> keyframes)
    {
        Keyframes = keyframes ?? Array.Empty<double>();
    }

    /// <summary>结束剪辑会话：清空片段（保留原片上下文，供重新进入前清理）。</summary>
    public void End()
    {
        _segments.Clear();
    }

    /// <summary>起点吸附到最近关键帧（播放头为负或 NaN 视为 0）；无关键帧返回 null。</summary>
    public SnapResult? SnapStart(double playhead)
    {
        var kfs = Keyframes;
        if (kfs.Count == 0) return null;
        double raw = double.IsNaN(playhead) || playhead < 0 ? 0 : playhead;
        return KeyframeSnap.SnapNearest(raw, kfs, Duration, isEnd: false);
    }

    /// <summary>终点吸附到最近关键帧或片尾；无关键帧返回 null。</summary>
    public SnapResult? SnapEnd(double playhead)
    {
        var kfs = Keyframes;
        if (kfs.Count == 0) return null;
        double clamped = Math.Clamp(double.IsNaN(playhead) ? 0 : playhead, 0, Duration > 0 ? Duration : 1e9);
        return KeyframeSnap.SnapNearest(clamped, kfs, Duration, isEnd: true);
    }

    public SegmentValidation Validate(double start, double end)
        => KeyframeSnap.Validate(start, end, Keyframes, Duration);

    /// <summary>校验并追加片段；终点落在片尾容差内时规范化为片尾时长。</summary>
    public bool TryAddSegment(double start, double end, out ClipSegment? segment, out string error)
    {
        segment = null;
        var validation = Validate(start, end);
        if (!validation.Ok)
        {
            error = validation.Error;
            return false;
        }
        if (Duration > 0 && Math.Abs(end - Duration) <= KeyframeSnap.EndToleranceSeconds) end = Duration;
        segment = new ClipSegment
        {
            SourcePath = OriginalPath ?? "",
            StartSeconds = start,
            EndSeconds = end,
            Index = _segments.Count + 1,
        };
        _segments.Add(segment);
        error = "";
        return true;
    }

    /// <summary>校验并原地调整片段区间（用于选中片段按 I/O 改起止）；规则与添加一致，允许与其他片段重叠。</summary>
    public bool TryUpdateSegment(int index, double start, double end, out string error)
    {
        if (index < 0 || index >= _segments.Count)
        {
            error = "片段不存在";
            return false;
        }
        var validation = Validate(start, end);
        if (!validation.Ok)
        {
            error = validation.Error;
            return false;
        }
        if (Duration > 0 && Math.Abs(end - Duration) <= KeyframeSnap.EndToleranceSeconds) end = Duration;
        var seg = _segments[index];
        seg.StartSeconds = start;
        seg.EndSeconds = end;
        error = "";
        return true;
    }

    /// <summary>在指定位置插回片段（一级撤销删除用）；越界位置收敛到两端并重排序号。</summary>
    public void InsertAt(int index, ClipSegment segment)
    {
        index = Math.Clamp(index, 0, _segments.Count);
        _segments.Insert(index, segment);
        Renumber();
    }

    /// <summary>追加已准备好的片段（多源合并等场景）；索引重排，导出时仍会校验裁剪点。</summary>
    public void AddPlannedSegment(ClipSegment segment)
    {
        segment.Index = _segments.Count + 1;
        _segments.Add(segment);
    }

    public bool RemoveAt(int index)
    {
        if (index < 0 || index >= _segments.Count) return false;
        _segments.RemoveAt(index);
        Renumber();
        return true;
    }

    public void Clear() => _segments.Clear();

    private void Renumber()
    {
        for (int i = 0; i < _segments.Count; i++) _segments[i].Index = i + 1;
    }

    public List<ClipSegment> Snapshot()
        => _segments.Select(s => new ClipSegment
        {
            SourcePath = s.SourcePath,
            StartSeconds = s.StartSeconds,
            EndSeconds = s.EndSeconds,
            Index = s.Index,
        }).ToList();

    /// <summary>导出前校验：必须有原片与片段，且每个片段的裁剪点都必须落在关键帧 / 片尾上。</summary>
    public void EnsureExportable()
    {
        if (OriginalPath == null) throw new InvalidOperationException("请先进入剪辑台并添加片段");
        if (_segments.Count == 0) throw new InvalidOperationException("没有可导出的片段，请先添加至少一个片段");
        for (int i = 0; i < _segments.Count; i++)
        {
            var seg = _segments[i];
            var validation = KeyframeSnap.Validate(seg.StartSeconds, seg.EndSeconds, Keyframes, Duration);
            if (!validation.Ok)
                throw new InvalidOperationException($"片段 {i + 1} 裁剪点非法：{validation.Error}");
        }
    }

    /// <summary>剪辑 module 导出入口：先由本 module 校验裁剪点约束，再交给 EditService 执行。</summary>
    public async Task<MergeResult> ExportAsync(
        string ffmpegPath,
        string ffprobePath,
        string outputPath,
        IProgress<EditProgress>? progress = null,
        IMediaProcess? process = null,
        CancellationToken ct = default)
    {
        EnsureExportable();
        return await EditService.ExportSegmentsAsync(ffmpegPath, ffprobePath, Snapshot(), outputPath, progress, process, ct)
            .ConfigureAwait(false);
    }
}
