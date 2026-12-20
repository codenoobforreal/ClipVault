using System.Globalization;

namespace ClipVault.Library;

/// <summary>媒体库"全部条目"页面的字段范围：把点击的实体/枚举字段转成查询条件与标题。</summary>
public enum BrowseScopeKind
{
    All,
    Code,
    Category,
    Series,
    Publisher,
    Person,
    Rating,
    Rated,
    Watched,
    Favorite,
    Subtitle,
    FileStatus,
    VideoCodec,
    AudioCodec,
    Resolution,
    SourceEntry,
    ContentGroup,
}

/// <summary>字段跳转范围：Kind + 目标 id / 文本值 + 面包屑与范围条显示用的 Label。</summary>
public sealed record BrowseScope(BrowseScopeKind Kind, long Id = 0, string Value = "", string Label = "")
{
    public static readonly BrowseScope All = new(BrowseScopeKind.All, Label: "全部条目");

    public static BrowseScope Code(string code) => new(BrowseScopeKind.Code, Value: code, Label: "编号：" + code);

    public static BrowseScope Category(long id, string name) => new(BrowseScopeKind.Category, id, Label: "类别：" + name);

    public static BrowseScope Series(long id, string name) => new(BrowseScopeKind.Series, id, Label: "系列：" + name);

    public static BrowseScope Publisher(long id, string name) => new(BrowseScopeKind.Publisher, id, Label: "出版商：" + name);

    public static BrowseScope Person(long id, string name, string role)
        => new(BrowseScopeKind.Person, id, role, (role == LibraryStore.RoleDirector ? "导演：" : "演员：") + name);

    public static BrowseScope Rating(int rating)
        => new(BrowseScopeKind.Rating, Value: rating.ToString(CultureInfo.InvariantCulture), Label: $"评分 {rating}/10");

    public static BrowseScope Rated() => new(BrowseScopeKind.Rated, Label: "已评分");

    public static BrowseScope Watched() => new(BrowseScopeKind.Watched, Label: "已看");

    public static BrowseScope Favorite() => new(BrowseScopeKind.Favorite, Label: "收藏");

    public static BrowseScope Subtitle(bool hasSubtitles)
        => new(BrowseScopeKind.Subtitle, Value: hasSubtitles ? "yes" : "no", Label: hasSubtitles ? "有字幕" : "无字幕");

    public static BrowseScope FileStatus(string status) => new(
        BrowseScopeKind.FileStatus, Value: status, Label: "状态：" + status switch
        {
            LibraryStore.StatusOnline => "在线",
            LibraryStore.StatusMissing => "丢失",
            LibraryStore.StatusPending => "待关联",
            _ => status,
        });

    public static BrowseScope VideoCodec(string codec, string label)
        => new(BrowseScopeKind.VideoCodec, Value: codec, Label: "视频编码：" + (label.Length > 0 ? label : codec));

    public static BrowseScope AudioCodec(string codec, string label)
        => new(BrowseScopeKind.AudioCodec, Value: codec, Label: "音频编码：" + (label.Length > 0 ? label : "无音频"));

    public static BrowseScope Resolution(string key, string label)
        => new(BrowseScopeKind.Resolution, Value: key, Label: "分辨率：" + label);

    public static BrowseScope SourceEntry(long entryId, string code)
        => new(BrowseScopeKind.SourceEntry, entryId, Label: "来源条目：" + (code.Length > 0 ? code : "#" + entryId.ToString(CultureInfo.InvariantCulture)));

    public static BrowseScope ContentGroup(long groupId, string text = "")
        => new(BrowseScopeKind.ContentGroup, groupId, Label: "同内容组" + (text.Length > 0 ? "：" + text : ""));

    public bool IsAll => Kind == BrowseScopeKind.All;

    /// <summary>该范围对应一个人员/类别/系列/出版商资料页。</summary>
    public bool HasProfile => Kind is BrowseScopeKind.Category or BrowseScopeKind.Series or BrowseScopeKind.Publisher or BrowseScopeKind.Person;

    /// <summary>把范围条件写入查询（只设置自己拥有的字段，其他条件保持不变）。</summary>
    public void ApplyTo(EntryQuery query)
    {
        switch (Kind)
        {
            case BrowseScopeKind.Code:
                query.Code = Value;
                break;
            case BrowseScopeKind.Category:
                query.CategoryId = Id;
                break;
            case BrowseScopeKind.Series:
                query.SeriesId = Id;
                break;
            case BrowseScopeKind.Publisher:
                query.PublisherId = Id;
                break;
            case BrowseScopeKind.Person:
                query.PersonId = Id;
                query.PersonRole = Value;
                break;
            case BrowseScopeKind.Rating:
                if (int.TryParse(Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rating))
                    query.Rating = rating;
                break;

            case BrowseScopeKind.Rated:
                query.HasRating = true;
                break;
            case BrowseScopeKind.Watched:
                query.Watched = true;
                break;
            case BrowseScopeKind.Favorite:
                query.Favorite = true;
                break;
            case BrowseScopeKind.Subtitle:
                query.HasSubtitles = string.Equals(Value, "yes", StringComparison.OrdinalIgnoreCase);
                break;
            case BrowseScopeKind.FileStatus:
                query.FileStatus = Value;
                break;
            case BrowseScopeKind.VideoCodec:
                query.VideoCodec = Value;
                break;
            case BrowseScopeKind.AudioCodec:
                query.AudioCodec = Value;
                break;
            case BrowseScopeKind.Resolution:
                query.Resolution = Value;
                break;
            case BrowseScopeKind.SourceEntry:
                query.SourceEntryId = Id;
                break;
            case BrowseScopeKind.ContentGroup:
                query.ContentGroupId = Id;
                break;
        }
    }
}

/// <summary>条目上的一个可点击字段：跳转到分面结果（Scope）或另一条目（EntryId）。</summary>
public sealed record EntryLink(string Label, BrowseScope? Scope = null, long EntryId = 0);
