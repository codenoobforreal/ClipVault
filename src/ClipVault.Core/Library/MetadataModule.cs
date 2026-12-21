using System.Globalization;

namespace ClipVault.Library;

/// <summary>字段级校验错误：FieldKey 指向元数据字段，Message 面向用户。</summary>
public sealed record MetadataFieldError(string FieldKey, string Message);

/// <summary>
/// 条目元数据 module：独占元数据的规范化、字段级校验与内容相等判定。
/// 规范化入口只做一次：字段级错误随结果一起返回，由调用方决定是「保存失败」（录入）还是「丢弃该字段并报告」（导入）。
/// 本 module 不查库、不认识界面控件，也不负责编号唯一性这类需要跨条目判断的规则。
/// </summary>
public static class MetadataModule
{
    public const string RatingError = "评分必须为 0–10 的整数（留空表示未评分）";
    public const string ReleaseDateError = "发行日期需为有效日期，例如 2026-12-19 或 20261219";
    public const string ReleaseDateFormat = "yyyy-MM-dd";

    /// <summary>发行日期可接受的输入格式；保存与显示统一为 yyyy-MM-dd。</summary>
    public static readonly string[] ReleaseDateInputFormats = ["yyyy-MM-dd", "yyyyMMdd", "yyyy/MM/dd", "yyyy.MM.dd"];

    /// <summary>把评分文本解析为 0–10 的整数；空串表示未评分，非法文本给出错误消息。</summary>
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

    /// <summary>校验评分取值：null（未评分）或 0–10 的整数为合法。</summary>
    public static bool TryValidateRating(int? rating, out string error)
    {
        error = "";
        if (rating is int ratingValue && (ratingValue < 0 || ratingValue > 10))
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

    /// <summary>校验发行日期文本是否为可接受格式。</summary>
    public static bool TryValidateReleaseDate(string? text, out string error)
        => TryNormalizeReleaseDate(text, out _, out error);

    /// <summary>字幕策略规范化：只认 yes / no，其余一律落到 auto。</summary>
    public static string NormalizeSubtitleMode(string? mode)
        => (mode ?? "").Trim().ToLowerInvariant() switch
        {
            LibraryStore.SubtitleModeYes => LibraryStore.SubtitleModeYes,
            LibraryStore.SubtitleModeNo => LibraryStore.SubtitleModeNo,
            _ => LibraryStore.SubtitleModeAuto,
        };

    /// <summary>磁力链接规范化：换行统一为 \n 并去首尾空白。</summary>
    public static string NormalizeMagnet(string? value)
        => string.IsNullOrWhiteSpace(value) ? "" : value.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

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

    /// <summary>
    /// 按保存语义规范化一份元数据并做字段级校验。
    /// 非法字段（评分越界、发行日期格式错）在规范化结果里被置空，同时进入错误清单；
    /// 调用方决定这些错误是「保存失败」（录入）还是「丢弃该字段并报告」（导入）。
    /// </summary>
    public static bool TryNormalize(EntryMetadata raw, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors)
    {
        var problems = new List<MetadataFieldError>();
        var result = new EntryMetadata
        {
            Code = (raw.Code ?? "").Trim(),
            Title = (raw.Title ?? "").Trim(),
            TitleZh = (raw.TitleZh ?? "").Trim(),
            Rating = raw.Rating,
            Series = (raw.Series ?? "").Trim(),
            Publisher = (raw.Publisher ?? "").Trim(),
            ReleaseDate = "",
            Magnet = NormalizeMagnet(raw.Magnet),
            SubtitleMode = NormalizeSubtitleMode(raw.SubtitleMode),
            Watched = raw.Watched,
            Notes = (raw.Notes ?? "").Trim(),
            Content = (raw.Content ?? "").Trim(),
            AudioLanguage = NormalizeLanguageList(raw.AudioLanguage),
            SubtitleLanguages = NormalizeLanguageList(raw.SubtitleLanguages),
            ContentGroupCodes = EntryRelationRef.NormalizeRefs(raw.ContentGroupCodes),
            SegmentMatchText = (raw.SegmentMatchText ?? "").Trim(),
            Actors = NameListRules.Normalize(raw.Actors),
            Directors = NameListRules.Normalize(raw.Directors),
            Categories = NameListRules.Normalize(raw.Categories),
        };
        if (!TryValidateRating(result.Rating, out string ratingError))
        {
            problems.Add(new MetadataFieldError("Rating", ratingError));
            result.Rating = null;
        }
        if (!TryNormalizeReleaseDate(raw.ReleaseDate, out string releaseDate, out string releaseDateError))
        {
            problems.Add(new MetadataFieldError("ReleaseDate", releaseDateError));
            releaseDate = "";
        }
        result.ReleaseDate = releaseDate;
        normalized = result;
        errors = problems;
        return problems.Count == 0;
    }

    /// <summary>
    /// 导入路径的入口：从条目的元数据取一份可保存的元数据。
    /// 与录入不同，导入的数据来自外部备份包：非法字段被丢弃并逐条报告，不阻断整次导入。
    /// </summary>
    public static EntryMetadata NormalizeForImport(LibraryEntry entry, out IReadOnlyList<MetadataImportWarning> warnings)
    {
        EntryMetadata raw = new()
        {
            Code = entry.Code,
            Title = entry.Title,
            TitleZh = entry.TitleZh,
            Rating = entry.Rating,
            Series = entry.SeriesName,
            Publisher = entry.PublisherName,
            ReleaseDate = entry.ReleaseDate,
            Magnet = entry.Magnet,
            SubtitleMode = entry.SubtitleMode,
            Watched = entry.Watched,
            Notes = entry.Notes,
            Content = entry.Content,
            AudioLanguage = entry.AudioLanguage,
            SubtitleLanguages = entry.SubtitleLanguages,
            ContentGroupCodes = entry.ContentGroupCodes,
            SegmentMatchText = EntrySegmentMatch.FormatText(entry.SegmentMatches),
            Actors = entry.Actors,
            Directors = entry.Directors,
            Categories = entry.Categories,
        };
        TryNormalize(raw, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors);
        var problems = new List<MetadataImportWarning>();
        foreach (MetadataFieldError error in errors)
        {
            problems.Add(new MetadataImportWarning(
                entry.Code,
                error.FieldKey,
                FieldLabel(error.FieldKey),
                RawValue(raw, error.FieldKey),
                error.Message));
        }
        warnings = problems;
        return normalized;
    }

    /// <summary>元数据字段的中文名，供界面直接展示丢弃了哪个字段。</summary>
    public static string FieldLabel(string fieldKey) => fieldKey switch
    {
        "Rating" => "评分",
        "ReleaseDate" => "发行日期",
        _ => fieldKey,
    };

    /// <summary>字段的原始值，用于在警告里说明丢的是什么。</summary>
    private static string RawValue(EntryMetadata raw, string fieldKey) => fieldKey switch
    {
        "Rating" => raw.Rating?.ToString(CultureInfo.InvariantCulture) ?? "",
        _ => raw.ReleaseDate ?? "",
    };

    /// <summary>比较两份已规范化的元数据是否表示同一内容。</summary>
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
