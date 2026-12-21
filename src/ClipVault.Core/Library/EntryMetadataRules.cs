using System.Globalization;

namespace ClipVault.Library;

/// <summary>条目元数据规则：评分、发行日期、磁力链接与字幕策略的规范化与校验，草稿与 LibraryStore 共用。</summary>
public static class EntryMetadataRules
{
    public const string RatingError = "评分必须为 0–10 的整数（留空表示未评分）";
    public const string ReleaseDateError = "发行日期需为有效日期，例如 2026-12-19 或 20261219";
    public const string ReleaseDateFormat = "yyyy-MM-dd";
    /// <summary>发行日期可接受的输入格式；保存与显示统一为 yyyy-MM-dd。</summary>
    public static readonly string[] ReleaseDateInputFormats = ["yyyy-MM-dd", "yyyyMMdd", "yyyy/MM/dd", "yyyy.MM.dd"];

    public static string NormalizeSubtitleMode(string? mode)
        => (mode ?? "").Trim().ToLowerInvariant() switch
        {
            LibraryStore.SubtitleModeYes => LibraryStore.SubtitleModeYes,
            LibraryStore.SubtitleModeNo => LibraryStore.SubtitleModeNo,
            _ => LibraryStore.SubtitleModeAuto,
        };

    public static string NormalizeMagnet(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : value.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

    public static bool TryParseRatingText(string? text, out int? rating, out string error)
    {
        rating = null;
        error = "";
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return true;
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            || parsed < 0 || parsed > 10)
        {
            error = RatingError;
            return false;
        }
        rating = parsed;
        return true;
    }

    public static bool TryValidateRating(int? rating, out string error)
    {
        error = "";
        if (rating is int value && (value < 0 || value > 10))
        {
            error = RatingError;
            return false;
        }
        return true;
    }

    /// <summary>把发行日期文本规范化为 yyyy-MM-dd；接受 yyyy-MM-dd、yyyyMMdd、yyyy/MM/dd、yyyy.MM.dd，空串合法。</summary>
    public static bool TryNormalizeReleaseDate(string? text, out string normalized, out string error)
    {
        error = "";
        normalized = "";
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return true;
        if (!DateOnly.TryParseExact(trimmed, ReleaseDateInputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            error = ReleaseDateError;
            return false;
        }
        normalized = date.ToString(ReleaseDateFormat, CultureInfo.InvariantCulture);
        return true;
    }

    public static bool TryValidateReleaseDate(string? text, out string error)
        => TryNormalizeReleaseDate(text, out _, out error);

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

    /// <summary>语言标签列表：逗号/分号/顿号分隔，去空白、转小写、去重。</summary>
    public static string NormalizeLanguageList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var parts = value.Split([',', '，', ';', '；', '、', '/', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToLowerInvariant())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return string.Join(",", parts);
    }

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

    /// <summary>按保存语义规范化一份元数据；不改变调用方对象。</summary>
    public static EntryMetadata Normalize(EntryMetadata meta) => new()
    {
        Code = (meta.Code ?? "").Trim(),
        Title = (meta.Title ?? "").Trim(),
        TitleZh = (meta.TitleZh ?? "").Trim(),
        Rating = meta.Rating,
        Series = (meta.Series ?? "").Trim(),
        Publisher = (meta.Publisher ?? "").Trim(),
        ReleaseDate = TryNormalizeReleaseDate(meta.ReleaseDate, out string releaseDate, out _)
            ? releaseDate : (meta.ReleaseDate ?? "").Trim(),
        Magnet = NormalizeMagnet(meta.Magnet),
        SubtitleMode = NormalizeSubtitleMode(meta.SubtitleMode),
        Watched = meta.Watched,
        Notes = (meta.Notes ?? "").Trim(),
        Content = (meta.Content ?? "").Trim(),
        AudioLanguage = NormalizeLanguageList(meta.AudioLanguage),
        SubtitleLanguages = NormalizeLanguageList(meta.SubtitleLanguages),
        ContentGroupCodes = LibraryStore.NormalizeNames(meta.ContentGroupCodes),
        SegmentMatchText = (meta.SegmentMatchText ?? "").Trim(),
        Actors = LibraryStore.NormalizeNames(meta.Actors),
        Directors = LibraryStore.NormalizeNames(meta.Directors),
        Categories = LibraryStore.NormalizeNames(meta.Categories),
    };

    /// <summary>比较两份已规范化的元数据是否表示同一草稿内容。</summary>
    public static bool ContentEquals(EntryMetadata left, EntryMetadata right)
        => left.Code == right.Code
            && left.Title == right.Title
            && left.TitleZh == right.TitleZh
            && left.Rating == right.Rating
            && left.Series == right.Series
            && left.Publisher == right.Publisher
            && left.ReleaseDate == right.ReleaseDate
            && left.Magnet == right.Magnet
            && left.SubtitleMode == right.SubtitleMode
            && left.Watched == right.Watched
            && left.Notes == right.Notes
            && left.Content == right.Content
            && left.AudioLanguage == right.AudioLanguage
            && left.SubtitleLanguages == right.SubtitleLanguages
            && left.ContentGroupCodes.SequenceEqual(right.ContentGroupCodes)
            && left.SegmentMatchText == right.SegmentMatchText
            && left.Actors.SequenceEqual(right.Actors)
            && left.Directors.SequenceEqual(right.Directors)
            && left.Categories.SequenceEqual(right.Categories);
}
