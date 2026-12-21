using System.Globalization;

namespace ClipVault.Editing;

/// <summary>关键帧索引 module：持有按时间升序去重的关键帧列表，独占步进、对齐、最近、吸附、校验与可视区间查询的语义。</summary>
public sealed class KeyframeIndex
{
    /// <summary>裁剪点对齐容差（秒）。</summary>
    public const double AlignToleranceSeconds = 0.01;
    /// <summary>片尾对齐容差（秒）。</summary>
    public const double EndToleranceSeconds = 0.05;
    /// <summary>步进严格越过当前位置的容差（秒）。</summary>
    public const double StepToleranceSeconds = 1e-4;

    private readonly double[] _times;

    private KeyframeIndex(double[] times) => _times = times;

    /// <summary>空索引（无关键帧）。</summary>
    public static KeyframeIndex Empty { get; } = new(Array.Empty<double>());

    /// <summary>从关键帧列表构建索引：排序并去重，容忍乱序或含重复值的输入。</summary>
    public static KeyframeIndex Create(IReadOnlyList<double>? keyframes)
    {
        if (keyframes is null || keyframes.Count == 0) return Empty;
        var times = new List<double>(keyframes.Count);
        foreach (double t in keyframes)
            if (double.IsFinite(t)) times.Add(t);
        if (times.Count == 0) return Empty;
        times.Sort();
        var deduped = new List<double>(times.Count) { times[0] };
        for (int i = 1; i < times.Count; i++)
            if (times[i] > deduped[^1]) deduped.Add(times[i]);
        return new KeyframeIndex([.. deduped]);
    }

    public int Count => _times.Length;

    public double this[int index] => _times[index];

    /// <summary>步进到下一个/上一个关键帧：须严格越过当前位置；无则返回 NaN。</summary>
    public double Step(double current, int direction)
    {
        if (direction > 0)
        {
            for (int i = LowerBound(current + StepToleranceSeconds); i < Count; i++)
                if (_times[i] > current + StepToleranceSeconds) return _times[i];
        }
        else if (direction < 0)
        {
            for (int i = LowerBound(current - StepToleranceSeconds) - 1; i >= 0; i--)
                if (_times[i] < current - StepToleranceSeconds) return _times[i];
        }
        return double.NaN;
    }

    /// <summary>时间点是否落在关键帧上（对齐容差内）。</summary>
    public bool IsAligned(double time)
    {
        if (Count == 0) return false;
        int i = LowerBound(time);
        return i < Count && _times[i] - time <= AlignToleranceSeconds
            || i > 0 && time - _times[i - 1] <= AlignToleranceSeconds;
    }

    /// <summary>终点对齐：在关键帧上，或与片尾距离在容差内。</summary>
    public bool IsEndAligned(double time, double duration)
        => (duration > 0 && Math.Abs(time - duration) <= EndToleranceSeconds) || IsAligned(time);

    /// <summary>最近关键帧；isEnd 时片尾亦可作为候选（平局取更早的关键帧）。</summary>
    public double? Nearest(double time, bool isEnd, double duration)
    {
        if (Count == 0) return null;
        int i = LowerBound(time);
        double? best = null;
        double bestDist = double.MaxValue;
        if (i < Count && !(isEnd && duration > 0 && _times[i] > duration))
        {
            double d = _times[i] - time;
            bestDist = d;
            best = _times[i];
        }
        if (i > 0 && !(isEnd && duration > 0 && _times[i - 1] > duration))
        {
            double d = time - _times[i - 1];
            if (d <= bestDist)
            {
                bestDist = d;
                best = _times[i - 1];
            }
        }
        if (isEnd && duration > 0 && Math.Abs(duration - time) < bestDist) best = duration;
        return best;
    }

    /// <summary>吸附到最近关键帧：终点先截到片尾，负时间截到 0；无关键帧时原样保留。</summary>
    public SnapResult SnapNearest(double time, double duration, bool isEnd)
    {
        if (isEnd && duration > 0) time = Math.Min(time, duration);
        else if (time < 0) time = 0;
        if (Nearest(time, isEnd, duration) is not double target) return new SnapResult(time, false, 0);
        double dist = Math.Abs(target - time);
        return new SnapResult(target, dist > AlignToleranceSeconds, dist);
    }

    /// <summary>裁剪点校验：起点必须是关键帧，终点必须是关键帧或片尾。</summary>
    public SegmentValidation Validate(double start, double end, double duration)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end)) return SegmentValidation.Fail("起止时间不是有效数字");
        if (start < 0) return SegmentValidation.Fail("起点不能小于 0");
        if (duration > 0 && end > duration + EndToleranceSeconds) return SegmentValidation.Fail($"终点 {Format(end)} 超过原片时长 {Format(duration)}");
        if (end > duration + EndToleranceSeconds) end = duration;
        if (start >= end - 0.001) return SegmentValidation.Fail("起点必须早于终点");
        if (Count == 0) return SegmentValidation.Fail("尚未取得关键帧列表，无法校验裁剪点");
        if (!IsAligned(start))
            return SegmentValidation.Fail($"起点 {Format(start)} 不在关键帧上（{Hint(Nearest(start, false, duration), "最近关键帧")}），请吸附到关键帧");
        if (!IsEndAligned(end, duration))
            return SegmentValidation.Fail($"终点 {Format(end)} 不在关键帧上（{Hint(Nearest(end, true, duration), "最近关键帧/片尾")}），请吸附到关键帧或片尾");
        return SegmentValidation.Success();
    }

    /// <summary>首个时间 ≥ <paramref name="value"/> 的下标（越界返回 <see cref="Count"/>）。</summary>
    public int LowerBound(double value)
    {
        int lo = 0, hi = Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (_times[mid] < value) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static string Hint(double? nearest, string label) => nearest is double n ? $"{label} {Format(n)}" : "未找到关键帧";
    public static string Format(double seconds) => seconds.ToString("0.000", CultureInfo.InvariantCulture) + "s";
}

public readonly record struct SnapResult(double Time, bool Snapped, double Distance);

public sealed class SegmentValidation
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    public static SegmentValidation Success() => new() { Ok = true };
    public static SegmentValidation Fail(string error) => new() { Ok = false, Error = error };
}
