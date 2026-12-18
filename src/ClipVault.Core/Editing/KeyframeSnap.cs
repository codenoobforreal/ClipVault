using System.Globalization;

namespace ClipVault.Editing;

/// <summary>裁剪点 → 关键帧的吸附与校验。起点必须是关键帧；终点允许关键帧或片尾。</summary>
public static class KeyframeSnap
{
    /// <summary>判定“落在关键帧上”的时间容差（秒）。</summary>
    public const double AlignToleranceSeconds = 0.01;
    /// <summary>判定“落在片尾”的时间容差（秒）。</summary>
    public const double EndToleranceSeconds = 0.05;

    public static bool IsStartAligned(double time, IReadOnlyList<double> keyframes)
    {
        foreach (var kf in keyframes)
            if (Math.Abs(kf - time) <= AlignToleranceSeconds) return true;
        return false;
    }

    public static bool IsEndAligned(double time, IReadOnlyList<double> keyframes, double duration)
    {
        if (duration > 0 && Math.Abs(time - duration) <= EndToleranceSeconds) return true;
        foreach (var kf in keyframes)
            if (Math.Abs(kf - time) <= AlignToleranceSeconds) return true;
        return false;
    }

    public static double? NearestKeyframe(double time, IReadOnlyList<double> keyframes, bool isEnd, double duration)
    {
        double? best = null;
        double bestDist = double.MaxValue;
        foreach (var kf in keyframes)
        {
            if (isEnd && duration > 0 && kf > duration) continue;
            double d = Math.Abs(kf - time);
            if (d < bestDist)
            {
                bestDist = d;
                best = kf;
            }
        }
        if (isEnd && duration > 0 && Math.Abs(duration - time) < bestDist)
            best = duration;
        return best;
    }

    /// <summary>
    /// 把候选时间吸附到最近关键帧（终点还可吸附到片尾）。
    /// 无关键帧时返回原时间且 Snapped=false。
    /// </summary>
    public static SnapResult SnapNearest(double time, IReadOnlyList<double> keyframes, double duration, bool isEnd)
    {
        if (isEnd && duration > 0)
        {
            if (time > duration) time = duration;
        }
        else if (time < 0)
        {
            time = 0;
        }

        var nearest = NearestKeyframe(time, keyframes, isEnd, duration);
        if (nearest is not double target)
            return new SnapResult { Time = time, Snapped = false, Distance = 0 };

        double dist = Math.Abs(target - time);
        return new SnapResult
        {
            Time = target,
            Snapped = dist > AlignToleranceSeconds,
            Distance = dist,
        };
    }

    /// <summary>校验一个区间：起点须为关键帧，终点须为关键帧或片尾，且 start &lt; end。</summary>
    public static SegmentValidation Validate(double start, double end, IReadOnlyList<double> keyframes, double duration)
    {
        if (double.IsNaN(start) || double.IsNaN(end) || double.IsInfinity(start) || double.IsInfinity(end))
            return SegmentValidation.Fail("起止时间不是有效数字");
        if (start < 0) return SegmentValidation.Fail("起点不能小于 0");
        if (duration > 0 && end > duration + EndToleranceSeconds)
            return SegmentValidation.Fail($"终点 {Format(end)} 超过原片时长 {Format(duration)}");
        if (end > duration + EndToleranceSeconds) end = duration;
        if (start >= end - 0.001) return SegmentValidation.Fail("起点必须早于终点");

        if (keyframes.Count == 0)
            return SegmentValidation.Fail("尚未取得关键帧列表，无法校验裁剪点");

        if (!IsStartAligned(start, keyframes))
        {
            var nearest = NearestKeyframe(start, keyframes, isEnd: false, duration);
            string hint = nearest is double n ? $"最近关键帧 {Format(n)}" : "未找到关键帧";
            return SegmentValidation.Fail($"起点 {Format(start)} 不在关键帧上（{hint}），请吸附到关键帧");
        }
        if (!IsEndAligned(end, keyframes, duration))
        {
            var nearest = NearestKeyframe(end, keyframes, isEnd: true, duration);
            string hint = nearest is double n ? $"最近关键帧/片尾 {Format(n)}" : "未找到关键帧";
            return SegmentValidation.Fail($"终点 {Format(end)} 不在关键帧上（{hint}），请吸附到关键帧或片尾");
        }
        return SegmentValidation.Success();
    }

    public static string Format(double seconds)
        => seconds.ToString("0.000", CultureInfo.InvariantCulture) + "s";
}

public readonly record struct SnapResult(double Time, bool Snapped, double Distance);

public sealed class SegmentValidation
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";

    public static SegmentValidation Success() => new() { Ok = true };
    public static SegmentValidation Fail(string error) => new() { Ok = false, Error = error };
}
