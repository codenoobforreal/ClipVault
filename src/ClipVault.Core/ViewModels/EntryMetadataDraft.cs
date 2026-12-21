using System.Globalization;
using ClipVault.Library;

namespace ClipVault.ViewModels;

public enum MetadataFieldKind
{
    Text,
    Multiline,
    Number,
    Choice,
    Flag,
}

/// <summary>元数据草稿字段描述：Key 与 EntryMetadata 属性同名，视图按 {Key}Box / {Key}Check 约定接线。</summary>
public sealed record MetadataField(string Key, string Label, MetadataFieldKind Kind);

/// <summary>条目元数据草稿：持有编辑态文本/复选值，负责装载快照、校验、脏判定与到 EntryMetadata 的转换；不认识控件与存储。</summary>
public sealed class EntryMetadataDraft
{
    private static readonly MetadataField[] FieldTable =
    [
        new("Code", "编号", MetadataFieldKind.Text),
        new("Title", "标题", MetadataFieldKind.Text),
        new("TitleZh", "中文标题", MetadataFieldKind.Text),
        new("Rating", "评分", MetadataFieldKind.Number),
        new("Series", "系列", MetadataFieldKind.Text),
        new("Publisher", "出版商", MetadataFieldKind.Text),
        new("ReleaseDate", "发行日期", MetadataFieldKind.Text),
        new("Magnet", "磁力链接", MetadataFieldKind.Multiline),
        new("SubtitleMode", "字幕策略", MetadataFieldKind.Choice),
        new("Watched", "已看过", MetadataFieldKind.Flag),
        new("Notes", "备注", MetadataFieldKind.Multiline),
        new("Content", "内容描述", MetadataFieldKind.Multiline),
        new("AudioLanguage", "语言", MetadataFieldKind.Text),
        new("SubtitleLanguages", "字幕语言", MetadataFieldKind.Text),
        new("ContentGroupCodes", "同内容组", MetadataFieldKind.Text),
        new("SegmentMatchText", "片段映射", MetadataFieldKind.Multiline),
        new("Actors", "演员", MetadataFieldKind.Text),
        new("Directors", "导演", MetadataFieldKind.Text),
        new("Categories", "类别", MetadataFieldKind.Text),
    ];

    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _flags = new(StringComparer.Ordinal);
    private Dictionary<string, string> _snapshotTexts = new(StringComparer.Ordinal);
    private Dictionary<string, bool> _snapshotFlags = new(StringComparer.Ordinal);
    private EntryMetadata _snapshot = new();

    public EntryMetadataDraft() => Load(null);

    public static IReadOnlyList<MetadataField> Fields => FieldTable;

    /// <summary>规范化后的草稿内容与装载快照不同即为脏；改回原值或等价输入不算脏。</summary>
    public bool IsDirty
    {
        get
        {
            if (!TryBuildMetadata(out EntryMetadata metadata, out _)) return !RawEqualsSnapshot();
            return !MetadataModule.ContentEquals(metadata, _snapshot);
        }
    }

    /// <summary>从条目装载编辑态文本与快照；entry 为 null 时回到空草稿（字幕策略 auto）。</summary>
    public void Load(LibraryEntry? entry)
    {
        EntryMetadata metadata = entry == null
            ? new EntryMetadata()
            : Normalized(EntryMetadata.FromEntry(entry));
        _snapshot = metadata;
        _snapshotTexts = CanonicalTexts(metadata);
        _snapshotFlags = CanonicalFlags(metadata);
        _texts.Clear();
        _flags.Clear();
        foreach (var pair in _snapshotTexts) _texts[pair.Key] = pair.Value;
        foreach (var pair in _snapshotFlags) _flags[pair.Key] = pair.Value;
    }
    public string GetText(string key)
    {
        var field = RequireField(key);
        if (field.Kind == MetadataFieldKind.Flag)
            throw new InvalidOperationException($"字段 {key} 为复选字段，请使用 GetFlag/SetFlag");
        return _texts[key];
    }

    public void SetText(string key, string? value)
    {
        var field = RequireField(key);
        if (field.Kind == MetadataFieldKind.Flag)
            throw new InvalidOperationException($"字段 {key} 为复选字段，请使用 GetFlag/SetFlag");
        _texts[key] = value ?? "";
    }

    public bool GetFlag(string key)
    {
        var field = RequireField(key);
        if (field.Kind != MetadataFieldKind.Flag)
            throw new InvalidOperationException($"字段 {key} 不是复选字段，请使用 GetText/SetText");
        return _flags[key];
    }

    public void SetFlag(string key, bool value)
    {
        var field = RequireField(key);
        if (field.Kind != MetadataFieldKind.Flag)
            throw new InvalidOperationException($"字段 {key} 不是复选字段，请使用 GetText/SetText");
        _flags[key] = value;
    }

    /// <summary>校验并转换成可保存的 EntryMetadata；失败时给字段键与中文错误，不修改草稿。</summary>
    public bool TryBuildMetadata(out EntryMetadata metadata, out MetadataFieldError? error)
    {
        metadata = new EntryMetadata();
        if (!MetadataModule.TryParseRatingText(_texts["Rating"], out int? rating, out string ratingError))
        {
            error = new MetadataFieldError("Rating", ratingError);
            return false;
        }
        EntryMetadata raw = new()
        {
            Code = _texts["Code"],
            Title = _texts["Title"],
            TitleZh = _texts["TitleZh"],
            Rating = rating,
            Series = _texts["Series"],
            Publisher = _texts["Publisher"],
            ReleaseDate = _texts["ReleaseDate"],
            Magnet = _texts["Magnet"],
            SubtitleMode = _texts["SubtitleMode"],
            Watched = _flags["Watched"],
            Notes = _texts["Notes"],
            Content = _texts["Content"],
            AudioLanguage = _texts["AudioLanguage"],
            SubtitleLanguages = _texts["SubtitleLanguages"],
            ContentGroupCodes = EntryRelationRef.ParseRefs(_texts["ContentGroupCodes"]),
            SegmentMatchText = _texts["SegmentMatchText"],
            Actors = NameListRules.Parse(_texts["Actors"]),
            Directors = NameListRules.Parse(_texts["Directors"]),
            Categories = NameListRules.Parse(_texts["Categories"]),
        };
        if (!MetadataModule.TryNormalize(raw, out EntryMetadata normalized, out IReadOnlyList<MetadataFieldError> errors))
        {
            error = errors.Count > 0 ? errors[0] : new MetadataFieldError("", "元数据校验失败");
            metadata = new EntryMetadata();
            return false;
        }
        metadata = normalized;
        error = null;
        return true;
    }

    /// <summary>按保存语义规范化元数据；装载快照时忽略字段级错误，只取规范化结果。</summary>
    private static EntryMetadata Normalized(EntryMetadata raw)
    {
        MetadataModule.TryNormalize(raw, out EntryMetadata normalized, out _);
        return normalized;
    }

    private bool RawEqualsSnapshot()
    {
        foreach (var pair in _snapshotTexts)
        {
            if (!_texts.TryGetValue(pair.Key, out string? value) || value != pair.Value) return false;
        }
        foreach (var pair in _snapshotFlags)
        {
            if (!_flags.TryGetValue(pair.Key, out bool value) || value != pair.Value) return false;
        }
        return true;
    }

    private static MetadataField RequireField(string key)
    {
        foreach (var field in FieldTable)
        {
            if (field.Key == key) return field;
        }
        throw new ArgumentException("未知元数据字段：" + key, nameof(key));
    }

    private static Dictionary<string, string> CanonicalTexts(EntryMetadata metadata) => new(StringComparer.Ordinal)
    {
        ["Code"] = metadata.Code,
        ["Title"] = metadata.Title,
        ["TitleZh"] = metadata.TitleZh,
        ["Rating"] = metadata.Rating is int rating ? rating.ToString(CultureInfo.InvariantCulture) : "",
        ["Series"] = metadata.Series,
        ["Publisher"] = metadata.Publisher,
        ["ReleaseDate"] = metadata.ReleaseDate,
        ["Magnet"] = metadata.Magnet,
        ["SubtitleMode"] = metadata.SubtitleMode,
        ["Notes"] = metadata.Notes,
        ["Content"] = metadata.Content,
        ["AudioLanguage"] = metadata.AudioLanguage,
        ["SubtitleLanguages"] = metadata.SubtitleLanguages,
        ["ContentGroupCodes"] = string.Join("、", metadata.ContentGroupCodes),
        ["SegmentMatchText"] = metadata.SegmentMatchText,
        ["Actors"] = string.Join("、", metadata.Actors),
        ["Directors"] = string.Join("、", metadata.Directors),
        ["Categories"] = string.Join("、", metadata.Categories),
    };

    private static Dictionary<string, bool> CanonicalFlags(EntryMetadata metadata) => new(StringComparer.Ordinal)
    {
        ["Watched"] = metadata.Watched,
    };
}
