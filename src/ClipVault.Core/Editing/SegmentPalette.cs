namespace ClipVault.Editing;

/// <summary>
/// 片段配色 module：固定 10 色环形分配，按生成序号取模；与直接重叠片段撞色时顺延到下一个未占用颜色，
/// 10 色都被同时重叠占用时复用重叠片段中生成序号最小者的颜色。
/// </summary>
public static class SegmentPalette
{
    /// <summary>调色板槽位数量（色位编号 1..10）。</summary>
    public const int ColorCount = 10;

    private const double OverlapTolerance = 1e-6;

    /// <summary>配色输入：片段在原片上的起止时间与生成序号。</summary>
    public sealed record Input(double StartSeconds, double EndSeconds, int GenerationIndex);

    /// <summary>生成序号对应的首选色位（1..10）：生成序号小于 1 时按 1 处理，否则按 10 色循环回绕。</summary>
    public static int PreferredSlot(int generationIndex)
    {
        if (generationIndex <= 1) return 1;
        return ((generationIndex - 1) % ColorCount) + 1;
    }

    /// <summary>
    /// 按输入顺序返回每个片段的色位（1..10）。处理顺序为生成序号升序（同序号按输入下标）；
    /// 只与时间区间严格重叠（端点相接不算重叠）的已分配片段避让颜色，首选被占时循环顺延，
    /// 10 色全被直接重叠片段占用时复用其中生成序号最小者的色位。
    /// </summary>
    public static IReadOnlyList<int> Assign(IReadOnlyList<Input> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        int count = segments.Count;
        var slots = new int[count];
        if (count == 0) return slots;

        var order = Enumerable.Range(0, count)
            .OrderBy(i => segments[i].GenerationIndex)
            .ThenBy(i => i)
            .ToList();
        var assigned = new bool[count];

        foreach (int i in order)
        {
            Input seg = segments[i];
            int preferred = PreferredSlot(seg.GenerationIndex);
            var occupied = new bool[ColorCount + 1];
            int fallbackSlot = 0;
            int fallbackGeneration = int.MaxValue;

            for (int j = 0; j < count; j++)
            {
                if (!assigned[j] || !Overlaps(seg, segments[j])) continue;
                int slot = slots[j];
                if (slot >= 1 && slot <= ColorCount) occupied[slot] = true;
                if (segments[j].GenerationIndex < fallbackGeneration)
                {
                    fallbackGeneration = segments[j].GenerationIndex;
                    fallbackSlot = slot;
                }
            }

            int chosen = preferred;
            if (occupied[preferred])
            {
                chosen = 0;
                for (int step = 1; step < ColorCount; step++)
                {
                    int candidate = ((preferred - 1 + step) % ColorCount) + 1;
                    if (!occupied[candidate])
                    {
                        chosen = candidate;
                        break;
                    }
                }
                if (chosen == 0)
                {
                    chosen = fallbackSlot >= 1 && fallbackSlot <= ColorCount ? fallbackSlot : preferred;
                }
            }

            slots[i] = chosen;
            assigned[i] = true;
        }

        return slots;
    }

    private static bool Overlaps(Input a, Input b)
    {
        double start = Math.Max(a.StartSeconds, b.StartSeconds);
        double end = Math.Min(a.EndSeconds, b.EndSeconds);
        return end - start > OverlapTolerance;
    }
}
