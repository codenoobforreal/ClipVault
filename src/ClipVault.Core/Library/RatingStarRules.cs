namespace ClipVault.Library;

/// <summary>
/// 5 颗星评分控件的呈现规则：0–10 整数按每半星 1 分映射到 5 颗星，
/// 点击位置换算为评分，点中当前相同分值视为清空。控件只做命中与绘制，规则只此一处。
/// </summary>
public static class RatingStarRules
{
    /// <summary>评分 0–10 映射到 5 颗星：返回第 0–4 颗星的填充比例（0、0.5、1）。</summary>
    public static double StarFill(int? rating, int starIndex)
    {
        if (rating is not int value || value <= 0) return 0;
        int clamped = Math.Clamp(value, 0, 10);
        int tenths = clamped;
        int full = tenths / 2;
        if (starIndex < full) return 1;
        if (starIndex == full && tenths % 2 == 1) return 0.5;
        return 0;
    }

    /// <summary>
    /// 点击星星换算评分：x 为点击点相对 5 颗星区域左边的横向偏移，starWidth 为单颗星宽。
    /// 每颗星左半区给奇数分（半星），右半区给偶数分（整星）。
    /// </summary>
    public static int RatingAtStarPointer(double x, double starWidth)
    {
        if (starWidth <= 0) return 1;
        int star = (int)Math.Floor(Math.Clamp(x, 0, starWidth * 5 - 1e-6) / starWidth);
        star = Math.Clamp(star, 0, 4);
        double local = Math.Clamp(x - star * starWidth, 0, starWidth);
        return Math.Clamp(star * 2 + (local < starWidth / 2 ? 1 : 2), 1, 10);
    }

    /// <summary>点击换算评分并处理「点中当前分值即清空」。</summary>
    public static int? RatingFromStarPointer(double x, double starWidth, int? currentRating)
    {
        if (starWidth <= 0) return currentRating;
        int rating = RatingAtStarPointer(x, starWidth);
        return currentRating == rating ? null : rating;
    }
}
