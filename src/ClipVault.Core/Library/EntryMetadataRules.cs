namespace ClipVault.Library;

/// <summary>
/// 条目元数据规则：评分、发行日期、磁力链接与字幕策略的规范化与校验。
/// 规则实现已下沉到 <see cref="MetadataModule"/>；本类保留旧入口名供既有调用方过渡，元数据自身的规范化不再在此重复实现。
/// 星级点击换算与类别 slug 不属于元数据字段规则，迁往各自的使用方。
/// </summary>
public static class EntryMetadataRules
{
    public const string RatingError = MetadataModule.RatingError;
    public const string ReleaseDateError = MetadataModule.ReleaseDateError;
    public const string ReleaseDateFormat = MetadataModule.ReleaseDateFormat;
    /// <summary>发行日期可接受的输入格式；保存与显示统一为 yyyy-MM-dd。</summary>
    public static readonly string[] ReleaseDateInputFormats = MetadataModule.ReleaseDateInputFormats;

    public static string NormalizeSubtitleMode(string? mode) => MetadataModule.NormalizeSubtitleMode(mode);

    public static string NormalizeMagnet(string? value) => MetadataModule.NormalizeMagnet(value);

    public static bool TryParseRatingText(string? text, out int? rating, out string error)
        => MetadataModule.TryParseRatingText(text, out rating, out error);

    public static bool TryValidateRating(int? rating, out string error)
        => MetadataModule.TryValidateRating(rating, out error);

    /// <summary>把发行日期文本规范化为 yyyy-MM-dd；接受 yyyy-MM-dd、yyyyMMdd、yyyy/MM/dd、yyyy.MM.dd，空串合法。</summary>
    public static bool TryNormalizeReleaseDate(string? text, out string normalized, out string error)
        => MetadataModule.TryNormalizeReleaseDate(text, out normalized, out error);

    public static bool TryValidateReleaseDate(string? text, out string error)
        => MetadataModule.TryValidateReleaseDate(text, out error);

    /// <summary>语言标签列表：逗号/分号/顿号分隔，去空白、转小写、去重。</summary>
    public static string NormalizeLanguageList(string? value) => MetadataModule.NormalizeLanguageList(value);

    /// <summary>类别 slug：小写、空格与常见标点转连字符；空值留空由调用方生成。</summary>
    public static string Slugify(string? value)
    {
        var chars = new List<char>();
        bool dash = false;
        foreach (char c in (value ?? "").Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '-')
            {
                chars.Add(c);
                dash = false;
            }
            else if (!dash && chars.Count > 0)
            {
                chars.Add('-');
                dash = true;
            }
        }
        return new string(chars.ToArray()).Trim('-');
    }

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
    /// 每颗星左半区给奇数分（半星），右半区给偶数分（整星）；点中当前相同分值视为清空评分（null）。
    /// </summary>
    public static int RatingAtStarPointer(double x, double starWidth)
    {
        if (starWidth <= 0) return 1;
        int star = (int)Math.Floor(Math.Clamp(x, 0, starWidth * 5 - 1e-6) / starWidth);
        star = Math.Clamp(star, 0, 4);
        double local = Math.Clamp(x - star * starWidth, 0, starWidth);
        return Math.Clamp(star * 2 + (local < starWidth / 2 ? 1 : 2), 1, 10);
    }

    public static int? RatingFromStarPointer(double x, double starWidth, int? currentRating)
    {
        if (starWidth <= 0) return currentRating;
        int rating = RatingAtStarPointer(x, starWidth);
        return currentRating == rating ? null : rating;
    }

    /// <summary>按保存语义规范化一份元数据；不改变调用方对象。</summary>
    public static EntryMetadata Normalize(EntryMetadata meta)
    {
        MetadataModule.TryNormalize(meta, out EntryMetadata normalized, out _);
        return normalized;
    }

    /// <summary>比较两份已规范化的元数据是否表示同一草稿内容。</summary>
    public static bool ContentEquals(EntryMetadata left, EntryMetadata right)
        => MetadataModule.ContentEquals(left, right);
}
