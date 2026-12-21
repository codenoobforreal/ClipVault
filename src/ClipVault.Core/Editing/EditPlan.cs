using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>剪辑规划 module：统一裁剪点吸附与校验（起点须关键帧，终点须关键帧或片尾）；生成序号单调递增不复用，排列序号随列表顺序重算。</summary>
public sealed class EditPlan
{
    private const double SplitMarginSeconds = 0.001;
    private readonly List<ClipSegment> _segments = new();
    private KeyframeIndex _keyframeIndex = KeyframeIndex.Empty;
    private int _generationHighWater;
    public string? OriginalPath { get; private set; }
    public double Duration { get; private set; }
    public IReadOnlyList<double> Keyframes { get; private set; } = Array.Empty<double>();
    public IReadOnlyList<ClipSegment> Segments => _segments;
    public int SegmentCount => _segments.Count;
    public int GenerationHighWater => _generationHighWater;
    public bool HasSegments => _segments.Count > 0;
    public double TotalDurationSeconds => _segments.Sum(s => s.DurationSeconds);

    public void Begin(string originalPath, double duration)
    {
        (OriginalPath, Duration, Keyframes) = (originalPath, duration > 0 ? duration : 0, Array.Empty<double>());
        _keyframeIndex = KeyframeIndex.Empty;
        _segments.Clear();
        _generationHighWater = 0;
    }
    public void SetKeyframes(IReadOnlyList<double> keyframes)
    {
        Keyframes = keyframes ?? Array.Empty<double>();
        _keyframeIndex = KeyframeIndex.Create(Keyframes);
    }
    public void End() => _segments.Clear();

    /// <summary>分配生成序号：单调递增、空号不回收；达到 int.MaxValue 后拒绝，不回绕不复用。</summary>
    private bool TryNextGeneration(out int generation, out string error)
    {
        bool ok = _generationHighWater != int.MaxValue;
        generation = ok ? ++_generationHighWater : 0;
        error = ok ? "" : $"片段生成序号已达上限（{int.MaxValue}），无法继续新增或分割片段";
        return ok;
    }
    private void ObserveGeneration(int generation) => _generationHighWater = Math.Max(_generationHighWater, generation);

    public SnapResult? SnapStart(double playhead)
    {
        if (_keyframeIndex.Count == 0) return null;
        double raw = double.IsNaN(playhead) || playhead < 0 ? 0 : playhead;
        return _keyframeIndex.SnapNearest(raw, Duration, isEnd: false);
    }
    public SnapResult? SnapEnd(double playhead)
    {
        if (_keyframeIndex.Count == 0) return null;
        double clamped = Math.Clamp(double.IsNaN(playhead) ? 0 : playhead, 0, Duration > 0 ? Duration : 1e9);
        return _keyframeIndex.SnapNearest(clamped, Duration, isEnd: true);
    }
    public SegmentValidation Validate(double start, double end) => _keyframeIndex.Validate(start, end, Duration);

    private bool TryValidateRange(double start, ref double end, out string error)
    {
        var validation = Validate(start, end);
        error = validation.Ok ? "" : validation.Error;
        if (!validation.Ok) return false;
        if (Duration > 0 && Math.Abs(end - Duration) <= KeyframeIndex.EndToleranceSeconds) end = Duration;
        return true;
    }
    private static bool InvalidIndex(out string error)
    {
        error = "片段不存在";
        return false;
    }

    public bool TryAddSegment(double start, double end, out ClipSegment? segment, out string error)
    {
        segment = null;
        if (!TryValidateRange(start, ref end, out error)) return false;
        if (!TryNextGeneration(out int generation, out error)) return false;
        segment = new ClipSegment
        {
            SourcePath = OriginalPath ?? "",
            StartSeconds = start,
            EndSeconds = end,
            GenerationIndex = generation,
            Index = _segments.Count + 1,
        };
        _segments.Add(segment);
        return true;
    }
    public bool TryUpdateSegment(int index, double start, double end, out string error)
    {
        if (index < 0 || index >= _segments.Count) return InvalidIndex(out error);
        if (!TryValidateRange(start, ref end, out error)) return false;
        var seg = _segments[index];
        seg.StartSeconds = start;
        seg.EndSeconds = end;
        return true;
    }

    /// <summary>在指定位置一分为二：前半段保留原生成序号，后半段取新序号紧随其后；分割点须严格位于内部且落在关键帧上。</summary>
    public bool TrySplitSegment(int index, double splitTime, out ClipSegment? newSegment, out string error)
    {
        newSegment = null;
        if (index < 0 || index >= _segments.Count) return InvalidIndex(out error);
        var seg = _segments[index];
        if (!double.IsFinite(splitTime))
        {
            error = "分割点不是有效数字";
            return false;
        }
        if (splitTime <= seg.StartSeconds + SplitMarginSeconds || splitTime >= seg.EndSeconds - SplitMarginSeconds)
        {
            error = $"分割点 {KeyframeIndex.Format(splitTime)} 必须严格位于片段内部（不能与起点或终点重合）";
            return false;
        }
        var left = Validate(seg.StartSeconds, splitTime);
        var right = Validate(splitTime, seg.EndSeconds);
        if (!left.Ok || !right.Ok)
        {
            error = "分割点非法：" + (left.Ok ? right.Error : left.Error);
            return false;
        }
        if (!TryNextGeneration(out int generation, out error)) return false;
        double oldEnd = seg.EndSeconds;
        seg.EndSeconds = splitTime;
        newSegment = new ClipSegment
        {
            SourcePath = seg.SourcePath,
            StartSeconds = splitTime,
            EndSeconds = oldEnd,
            GenerationIndex = generation,
        };
        _segments.Insert(index + 1, newSegment);
        Renumber();
        error = "";
        return true;
    }

    public bool MoveSegment(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _segments.Count || toIndex < 0 || toIndex >= _segments.Count || fromIndex == toIndex) return false;
        var seg = _segments[fromIndex];
        _segments.RemoveAt(fromIndex);
        _segments.Insert(toIndex, seg);
        Renumber();
        return true;
    }
    public bool SortByStartTime()
    {
        if (_segments.Count <= 1)
        {
            Renumber();
            return false;
        }
        var ordered = _segments.Select((seg, pos) => (seg, pos)).OrderBy(x => x.seg.StartSeconds)
            .ThenBy(x => x.seg.GenerationIndex).ThenBy(x => x.pos).Select(x => x.seg).ToList();
        bool changed = !ordered.SequenceEqual(_segments, ReferenceEqualityComparer.Instance);
        if (changed)
        {
            _segments.Clear();
            _segments.AddRange(ordered);
        }
        Renumber();
        return changed;
    }
    public void InsertAt(int index, ClipSegment segment)
    {
        _segments.Insert(Math.Clamp(index, 0, _segments.Count), segment);
        ObserveGeneration(segment.GenerationIndex);
        Renumber();
    }
    /// <summary>从项目文件恢复片段：信任已保存的起止/顺序/生成序号，仅校验有限值、顺序范围与时长上界；序号高水位不低于最大生成序号。</summary>
    public bool TryRestoreSessionSegments(IReadOnlyList<EditProjectSegment> restored, int generationHighWater)
    {
        if (OriginalPath == null || restored.Count > EditProjectStore.MaxProjectSegments)
            return false;
        var staged = new List<ClipSegment>(restored.Count);
        int maxGeneration = 0;
        foreach (var item in restored)
        {
            if (!double.IsFinite(item.StartSeconds) || !double.IsFinite(item.EndSeconds) || item.StartSeconds < 0
                || item.EndSeconds <= item.StartSeconds || item.GenerationIndex <= 0)
                return false;
            if (Duration > 0 && item.EndSeconds > Duration + 0.01)
                return false;
            staged.Add(new ClipSegment
            {
                SourcePath = OriginalPath,
                StartSeconds = item.StartSeconds,
                EndSeconds = Duration > 0 ? Math.Min(item.EndSeconds, Duration) : item.EndSeconds,
                GenerationIndex = item.GenerationIndex,
                Index = staged.Count + 1,
            });
            maxGeneration = Math.Max(maxGeneration, item.GenerationIndex);
        }
        _segments.Clear();
        _generationHighWater = Math.Max(Math.Max(0, generationHighWater), maxGeneration);
        _segments.AddRange(staged);
        return _segments.Count > 0;
    }

    public bool TryAddPlannedSegment(ClipSegment segment, out string error)
    {
        if (!TryNextGeneration(out int generation, out error)) return false;
        segment.GenerationIndex = generation;
        segment.Index = _segments.Count + 1;
        _segments.Add(segment);
        return true;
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
    public List<ClipSegment> Snapshot() => _segments.Select(s => new ClipSegment
    {
        SourcePath = s.SourcePath,
        StartSeconds = s.StartSeconds,
        EndSeconds = s.EndSeconds,
        GenerationIndex = s.GenerationIndex,
        Index = s.Index,
    }).ToList();

    /// <summary>导出前校验：必须有原片与片段，且每个片段的裁剪点都必须落在关键帧 / 片尾上。</summary>
    public void EnsureExportable()
    {
        if (OriginalPath == null) throw new InvalidOperationException("请先进入剪辑台并添加片段");
        if (_segments.Count == 0) throw new InvalidOperationException("没有可导出的片段，请先添加至少一个片段");
        for (int i = 0; i < _segments.Count; i++)
            if (_keyframeIndex.Validate(_segments[i].StartSeconds, _segments[i].EndSeconds, Duration) is { Ok: false } validation)
                throw new InvalidOperationException($"片段 {i + 1} 裁剪点非法：{validation.Error}");
    }

    public async Task<MergeResult> ExportAsync(string ffmpegPath, string ffprobePath, string outputPath,
        IProgress<EditProgress>? progress = null, IMediaProcess? process = null, ExportOptions? options = null, CancellationToken ct = default)
    {
        EnsureExportable();
        var opts = (options ?? new ExportOptions()).Clone().Normalize();
        var effective = ExportPlanner.BuildEffectiveSegments(Snapshot(), Duration, opts.CutMode);
        if (effective.Count == 0)
            throw new InvalidOperationException(opts.CutMode == "remove" ? "剔除选中片段后没有剩余内容可导出" : "没有可导出的片段，请先添加至少一个片段");
        return await EditService.ExportSegmentsAsync(ffmpegPath, ffprobePath, effective, outputPath, progress, process, opts, ct).ConfigureAwait(false);
    }
}
