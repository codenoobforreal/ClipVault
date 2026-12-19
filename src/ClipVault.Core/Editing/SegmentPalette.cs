namespace ClipVault.Editing;

/// <summary>片段配色 module：固定 10 色环形分配，按生成序号取模；与直接重叠片段撞色时顺延到下一个未占用颜色，10 色都被同时重叠占用时复用重叠片段中生成序号最小者的颜色。</summary>
public static class SegmentPalette
{
    public const int ColorCount = 10;
    private const double OverlapTolerance = 1e-6;
    public sealed record Input(double StartSeconds, double EndSeconds, int GenerationIndex);
    public static int PreferredSlot(int generationIndex)
        => generationIndex <= 1 ? 1 : ((generationIndex - 1) % ColorCount) + 1;

    public static IReadOnlyList<int> Assign(IReadOnlyList<Input> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        int count = segments.Count;
        var slots = new int[count];
        if (count == 0) return slots;
        var order = Enumerable.Range(0, count).OrderBy(i => segments[i].GenerationIndex).ThenBy(i => i).ToList();
        var assigned = new bool[count];
        foreach (int i in order)
        {
            Input seg = segments[i];
            int preferred = PreferredSlot(seg.GenerationIndex);
            var occupied = new bool[ColorCount + 1];
            int fallbackSlot = 0, fallbackGeneration = int.MaxValue;
            for (int j = 0; j < count; j++)
            {
                if (!assigned[j] || !Overlaps(seg, segments[j])) continue;
                occupied[slots[j]] = true;
                if (segments[j].GenerationIndex < fallbackGeneration) (fallbackGeneration, fallbackSlot) = (segments[j].GenerationIndex, slots[j]);
            }
            int chosen = preferred;
            if (occupied[preferred])
            {
                chosen = Enumerable.Range(1, ColorCount - 1).Select(s => ((preferred - 1 + s) % ColorCount) + 1).FirstOrDefault(c => !occupied[c]);
                if (chosen == 0) chosen = fallbackSlot > 0 ? fallbackSlot : preferred;
            }
            (slots[i], assigned[i]) = (chosen, true);
        }
        return slots;
    }

    private static bool Overlaps(Input a, Input b)
        => Math.Min(a.EndSeconds, b.EndSeconds) - Math.Max(a.StartSeconds, b.StartSeconds) > OverlapTolerance;
}
