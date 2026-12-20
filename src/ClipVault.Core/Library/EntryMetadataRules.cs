using System.Globalization;

namespace ClipVault.Library;

/// <summary>条目元数据规则：评分、发行日期、磁力链接与字幕策略的规范化与校验，草稿与 LibraryStore 共用。</summary>
public static class EntryMetadataRules
{
    public const string RatingError = "评分必须为 0–10 的整数（留空表示未评分）";
    public const string ReleaseDateError = "发行日期格式需为 yyyy-MM-dd";
    public const string ReleaseDateFormat = "yyyy-MM-dd";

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

    public static bool TryValidateReleaseDate(string? text, out string error)
    {
        error = "";
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length > 0
            && !DateOnly.TryParseExact(trimmed, ReleaseDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            error = ReleaseDateError;
            return false;
        }
        return true;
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
        ReleaseDate = (meta.ReleaseDate ?? "").Trim(),
        Magnet = NormalizeMagnet(meta.Magnet),
        SubtitleMode = NormalizeSubtitleMode(meta.SubtitleMode),
        Watched = meta.Watched,
        Favorite = meta.Favorite,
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
            && left.Favorite == right.Favorite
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
