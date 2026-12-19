using System.Globalization;

namespace ClipVault.Editing;

/// <summary>裁剪点 → 关键帧的吸附与校验。起点必须是关键帧；终点允许关键帧或片尾。</summary>
public static class KeyframeSnap
{
    public const double AlignToleranceSeconds = 0.01, EndToleranceSeconds = 0.05;

    public static bool IsStartAligned(double time, IReadOnlyList<double> keyframes)
        => keyframes.Any(kf => Math.Abs(kf - time) <= AlignToleranceSeconds);
    public static bool IsEndAligned(double time, IReadOnlyList<double> keyframes, double duration)
        => (duration > 0 && Math.Abs(time - duration) <= EndToleranceSeconds) || IsStartAligned(time, keyframes);

    public static double? NearestKeyframe(double time, IReadOnlyList<double> keyframes, bool isEnd, double duration)
    {
        double? best = null;
        double bestDist = double.MaxValue;
        foreach (var kf in keyframes)
        {
            if (isEnd && duration > 0 && kf > duration) continue;
            double d = Math.Abs(kf - time);
            if (d >= bestDist) continue;
            bestDist = d;
            best = kf;
        }
        if (isEnd && duration > 0 && Math.Abs(duration - time) < bestDist) best = duration;
        return best;
    }

    public static SnapResult SnapNearest(double time, IReadOnlyList<double> keyframes, double duration, bool isEnd)
    {
        if (isEnd && duration > 0) time = Math.Min(time, duration);
        else if (time < 0) time = 0;
        if (NearestKeyframe(time, keyframes, isEnd, duration) is not double target) return new SnapResult(time, false, 0);
        double dist = Math.Abs(target - time);
        return new SnapResult(target, dist > AlignToleranceSeconds, dist);
    }

    public static SegmentValidation Validate(double start, double end, IReadOnlyList<double> keyframes, double duration)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end)) return SegmentValidation.Fail("起止时间不是有效数字");
        if (start < 0) return SegmentValidation.Fail("起点不能小于 0");
        if (duration > 0 && end > duration + EndToleranceSeconds) return SegmentValidation.Fail($"终点 {Format(end)} 超过原片时长 {Format(duration)}");
        if (end > duration + EndToleranceSeconds) end = duration;
        if (start >= end - 0.001) return SegmentValidation.Fail("起点必须早于终点");
        if (keyframes.Count == 0) return SegmentValidation.Fail("尚未取得关键帧列表，无法校验裁剪点");
        if (!IsStartAligned(start, keyframes))
            return SegmentValidation.Fail($"起点 {Format(start)} 不在关键帧上（{Hint(NearestKeyframe(start, keyframes, false, duration), "最近关键帧")}），请吸附到关键帧");
        if (!IsEndAligned(end, keyframes, duration))
            return SegmentValidation.Fail($"终点 {Format(end)} 不在关键帧上（{Hint(NearestKeyframe(end, keyframes, true, duration), "最近关键帧/片尾")}），请吸附到关键帧或片尾");
        return SegmentValidation.Success();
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
