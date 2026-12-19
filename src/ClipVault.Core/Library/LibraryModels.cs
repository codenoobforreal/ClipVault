using System.Globalization;

namespace ClipVault.Library;

/// <summary>可编辑的条目元数据集合（编号/标题/扩展字段/人员与类别名称列表）。</summary>
public sealed class EntryMetadata
{
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string TitleZh { get; set; } = "";
    public int? Rating { get; set; }
    public string Series { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string Magnet { get; set; } = "";
    public string SubtitleMode { get; set; } = LibraryStore.SubtitleModeAuto;
    public bool Watched { get; set; }
    public bool Favorite { get; set; }
    public string Notes { get; set; } = "";
    public List<string> Actors { get; set; } = new();
    public List<string> Directors { get; set; } = new();
    public List<string> Categories { get; set; } = new();

    public static EntryMetadata FromEntry(LibraryEntry e) => new()
    {
        Code = e.Code,
        Title = e.Title,
        TitleZh = e.TitleZh,
        Rating = e.Rating,
        Series = e.SeriesName,
        Publisher = e.PublisherName,
        ReleaseDate = e.ReleaseDate,
        Magnet = e.Magnet,
        SubtitleMode = e.SubtitleMode,
        Watched = e.Watched,
        Favorite = e.Favorite,
        Notes = e.Notes,
        Actors = new List<string>(e.Actors),
        Directors = new List<string>(e.Directors),
        Categories = new List<string>(e.Categories),
    };
}

/// <summary>人员资料（演员与导演统一存储，可同时担任两种角色）。</summary>
public sealed class PersonRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string RealName { get; set; } = "";
    public List<string> FormerNames { get; set; } = new();
    public string Birthday { get; set; } = "";
    public string Birthplace { get; set; } = "";
    public string Bio { get; set; } = "";
    public string AvatarAsset { get; set; } = "";
    public List<string> Photos { get; set; } = new();
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

/// <summary>人员详情页数据：资料、参演与执导作品（各自分页上限内）。</summary>
public sealed class PersonDetail
{
    public PersonRecord Person { get; init; } = new();
    public List<LibraryEntry> ActorEntries { get; init; } = new();
    public List<LibraryEntry> DirectorEntries { get; init; } = new();
    public int ActorCount { get; init; }
    public int DirectorCount { get; init; }
}

public sealed class PersonUpdateInput
{
    public string Name { get; set; } = "";
    public string RealName { get; set; } = "";
    public List<string> FormerNames { get; set; } = new();
    public string Birthday { get; set; } = "";
    public string Birthplace { get; set; } = "";
    public string Bio { get; set; } = "";
}

/// <summary>类别 / 系列 / 出版商详情页数据。</summary>
public sealed class NamedEntityDetail
{
    public string Kind { get; init; } = LibraryStore.EntityCategory;
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public int EntryCount { get; init; }
    public double? AverageRating { get; init; }
    public List<LibraryEntry> Entries { get; init; } = new();
}

public sealed class ActivityItem
{
    public long Id { get; init; }
    public string Kind { get; init; } = "";
    public long? EntryId { get; init; }
    public string Summary { get; init; } = "";
    public string CreatedAt { get; init; } = "";

    public string KindLabel => Kind switch
    {
        "ingest" => "入库",
        "edit" => "编辑",
        "watch" => "观看",
        "export" => "剪辑",
        "import" => "导入",
        _ => "活动",
    };

    public string TimeDisplay => FormatLocal(CreatedAt);

    public static string FormatLocal(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            return dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        return iso;
    }
}

/// <summary>媒体库主页总览：库存统计、最近活动与最近更新条目。</summary>
public sealed class HomeSummary
{
    public long TotalEntries { get; init; }
    public int OnlineCount { get; init; }
    public int MissingCount { get; init; }
    public int PendingCount { get; init; }
    public double TotalDurationSeconds { get; init; }
    public long TotalFileSize { get; init; }
    public int PeopleCount { get; init; }
    public int ActorCount { get; init; }
    public int DirectorCount { get; init; }
    public int CategoryCount { get; init; }
    public int SeriesCount { get; init; }
    public int PublisherCount { get; init; }
    public int WatchedCount { get; init; }
    public int FavoriteCount { get; init; }
    public int RatedCount { get; init; }
    public double? AverageRating { get; init; }
    public List<ActivityItem> RecentActivities { get; init; } = new();
    public List<LibraryEntry> RecentEntries { get; init; } = new();
}

/// <summary>备份导入携带的人员资料（含角色与图片引用）。</summary>
public sealed class PersonImportRecord
{
    public PersonRecord Person { get; set; } = new();
    public List<string> Roles { get; set; } = new();
}

/// <summary>类别/系列/出版商完整记录（含说明）。</summary>
public sealed class NamedEntityRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

/// <summary>备份导入携带的类别/系列/出版商名称与说明。</summary>
public sealed class NamedEntityImportRecord
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
}

/// <summary>自动入库或手动关联后回填的导出记录信息。</summary>
public sealed class ExportIngestOutcome
{
    public bool AutoIngested { get; init; }
    public long EntryId { get; init; }
    public bool Created { get; init; }
    public string Message { get; init; } = "";
}
