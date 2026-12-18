using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>
/// 剪辑规划 module：持有当前原片 / 时长 / 关键帧与片段列表，
/// 统一裁剪点吸附与校验（起点必须是关键帧；终点必须是关键帧或片尾），
/// 维护生成序号（创建时分配、单调递增、不复用）与排列序号（列表顺序、连续重算），
/// 支持拖拽重排、按开始时间重排与光标处分割；导出入口自身再次校验每个片段，按排列顺序导出。
/// </summary>
public sealed class EditPlan
{
    private const double SplitMarginSeconds = 0.001;

    private readonly List<ClipSegment> _segments = new();
    private int _generationHighWater;

    public string? OriginalPath { get; private set; }
    public double Duration { get; private set; }
    public IReadOnlyList<double> Keyframes { get; private set; } = Array.Empty<double>();
    public IReadOnlyList<ClipSegment> Segments => _segments;
    public int SegmentCount => _segments.Count;
    public bool HasSegments => _segments.Count > 0;
    public double TotalDurationSeconds => _segments.Sum(s => s.DurationSeconds);

    /// <summary>开始一次剪辑会话：登记原片与时长，清空关键帧/片段并重置生成序号计数（新会话从 1 开始）。</summary>
    public void Begin(string originalPath, double duration)
    {
        OriginalPath = originalPath;
        Duration = duration > 0 ? duration : 0;
        Keyframes = Array.Empty<double>();
        _segments.Clear();
        _generationHighWater = 0;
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

    /// <summary>分配下一个生成序号：单调递增、删除后空号不回收；达到 int.MaxValue 后拒绝，不回绕不复用。</summary>
    private bool TryNextGeneration(out int generation, out string error)
    {
        if (_generationHighWater == int.MaxValue)
        {
            generation = 0;
            error = $"片段生成序号已达上限（{int.MaxValue}），无法继续新增或分割片段";
            return false;
        }
        generation = ++_generationHighWater;
        error = "";
        return true;
    }

    private void ObserveGeneration(int generation)
    {
        if (generation > _generationHighWater) _generationHighWater = generation;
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

    /// <summary>校验并追加片段（分配新生成序号，排列序号为列表末尾）；终点落在片尾容差内时规范化为片尾时长。</summary>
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

    /// <summary>
    /// 在指定位置把片段一分为二：前半段保留原生成序号，后半段取新的生成序号并紧随其后；
    /// 分割点必须严格位于片段内部且落在关键帧上（两半都通过关键帧校验），失败时不修改片段。
    /// </summary>
    public bool TrySplitSegment(int index, double splitTime, out ClipSegment? newSegment, out string error)
    {
        newSegment = null;
        if (index < 0 || index >= _segments.Count)
        {
            error = "片段不存在";
            return false;
        }
        var seg = _segments[index];
        if (double.IsNaN(splitTime) || double.IsInfinity(splitTime))
        {
            error = "分割点不是有效数字";
            return false;
        }
        if (splitTime <= seg.StartSeconds + SplitMarginSeconds || splitTime >= seg.EndSeconds - SplitMarginSeconds)
        {
            error = $"分割点 {KeyframeSnap.Format(splitTime)} 必须严格位于片段内部（不能与起点或终点重合）";
            return false;
        }
        var left = Validate(seg.StartSeconds, splitTime);
        if (!left.Ok)
        {
            error = "分割点非法：" + left.Error;
            return false;
        }
        var right = Validate(splitTime, seg.EndSeconds);
        if (!right.Ok)
        {
            error = "分割点非法：" + right.Error;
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

    /// <summary>调整排列顺序：把 from 位置的片段移到 to 位置（0 起始最终位置），生成序号不变，排列序号重算。</summary>
    public bool MoveSegment(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _segments.Count) return false;
        if (toIndex < 0 || toIndex >= _segments.Count || fromIndex == toIndex) return false;
        var seg = _segments[fromIndex];
        _segments.RemoveAt(fromIndex);
        _segments.Insert(toIndex, seg);
        Renumber();
        return true;
    }

    /// <summary>按开始时间升序重排（相同开始时间按生成序号升序），一次性调整排列顺序并重算排列序号；返回顺序是否发生变化。</summary>
    public bool SortByStartTime()
    {
        if (_segments.Count <= 1)
        {
            Renumber();
            return false;
        }
        var ordered = _segments
            .Select((seg, pos) => (seg, pos))
            .OrderBy(x => x.seg.StartSeconds)
            .ThenBy(x => x.seg.GenerationIndex)
            .ThenBy(x => x.pos)
            .Select(x => x.seg)
            .ToList();
        bool changed = false;
        for (int i = 0; i < ordered.Count; i++)
        {
            if (!ReferenceEquals(ordered[i], _segments[i]))
            {
                changed = true;
                break;
            }
        }
        if (changed)
        {
            _segments.Clear();
            _segments.AddRange(ordered);
        }
        Renumber();
        return changed;
    }

    /// <summary>在指定位置插回片段（一级撤销删除用，保留原生成序号）；越界位置收敛到两端并重排序号。</summary>
    public void InsertAt(int index, ClipSegment segment)
    {
        index = Math.Clamp(index, 0, _segments.Count);
        _segments.Insert(index, segment);
        ObserveGeneration(segment.GenerationIndex);
        Renumber();
    }

    /// <summary>追加已准备好的片段（多源合并/默认整片等场景），分配新生成序号；索引重排，导出时仍会校验裁剪点。</summary>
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

    public List<ClipSegment> Snapshot()
        => _segments.Select(s => new ClipSegment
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
        {
            var seg = _segments[i];
            var validation = KeyframeSnap.Validate(seg.StartSeconds, seg.EndSeconds, Keyframes, Duration);
            if (!validation.Ok)
                throw new InvalidOperationException($"片段 {i + 1} 裁剪点非法：{validation.Error}");
        }
    }

    /// <summary>剪辑 module 导出入口：先由本 module 校验裁剪点约束，再按当前排列顺序交给 EditService 执行。</summary>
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
