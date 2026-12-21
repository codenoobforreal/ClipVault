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
    public string Notes { get; set; } = "";
    /// <summary>视频内容描述；与录入备注分开保存和检索。</summary>
    public string Content { get; set; } = "";
    /// <summary>音轨语言（用户可覆盖；FFprobe 自动探测回填）。</summary>
    public string AudioLanguage { get; set; } = "";
    /// <summary>字幕语言（逗号分隔，如 zh,en；用户可覆盖）。</summary>
    public string SubtitleLanguages { get; set; } = "";
    /// <summary>同内容组其它成员的编号；保存时解析为组关系。</summary>
    public List<string> ContentGroupCodes { get; set; } = new();
    /// <summary>片段映射文本，每行：目标编号|类型|起点|终点|目标起点|目标终点|备注。</summary>
    public string SegmentMatchText { get; set; } = "";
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
        Notes = e.Notes,
        Content = e.Content,
        AudioLanguage = e.AudioLanguage,
        SubtitleLanguages = e.SubtitleLanguages,
        ContentGroupCodes = new List<string>(e.ContentGroupCodes),
        SegmentMatchText = EntrySegmentMatch.FormatText(e.SegmentMatches),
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
    /// <summary>带生效期的艺名使用；停用后重拾用多条记录表示。</summary>
    public List<PersonNameUsage> NameUsages { get; set; } = new();
    /// <summary>多平台社交账号。</summary>
    public List<PersonSocialAccount> SocialAccounts { get; set; } = new();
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
    /// <summary>每行：艺名|开始日期|结束日期；日期留空表示当前在用。</summary>
    public string NameUsageText { get; set; } = "";
    /// <summary>每行：平台|账号|显示名|URL|开始日期|结束日期。</summary>
    public string SocialAccountText { get; set; } = "";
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
    public string Slug { get; init; } = "";
    public List<string> Aliases { get; init; } = new();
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

/// <summary>媒体库主页总览：库存统计与最近更新条目。</summary>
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
    public int RatedCount { get; init; }
    public double? AverageRating { get; init; }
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
    public string Slug { get; set; } = "";
    public long? MergedIntoId { get; set; }
    public List<string> Aliases { get; set; } = new();
}

/// <summary>备份导入携带的类别/系列/出版商名称与说明。</summary>
public sealed class NamedEntityImportRecord
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Slug { get; set; } = "";
    public List<string> Aliases { get; set; } = new();
    public string MergedIntoName { get; set; } = "";
}

/// <summary>自动入库或手动关联后回填的导出记录信息。</summary>
public sealed class ExportIngestOutcome
{
    public bool AutoIngested { get; init; }
    public long EntryId { get; init; }
    public bool Created { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>人员艺名的一次使用区间；结束日期留空表示当前仍在用。</summary>
public sealed class PersonNameUsage
{
    public long Id { get; set; }
    public long PersonId { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "stage";
    public string ValidFrom { get; set; } = "";
    public string ValidTo { get; set; } = "";
    public int Position { get; set; }

    public static string FormatText(IEnumerable<PersonNameUsage> usages)
        => string.Join("\n", usages.Select(u => string.Join('|', u.Name, u.ValidFrom, u.ValidTo)));

    /// <summary>每行：艺名|开始日期|结束日期；日期可留空。</summary>
    public static List<PersonNameUsage> ParseText(string? text)
    {
        var result = new List<PersonNameUsage>();
        int lineNo = 0;
        foreach (string raw in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            lineNo++;
            var parts = raw.Split('|');
            if (parts.Length is < 1 or > 3)
                throw new InvalidOperationException($"艺名第 {lineNo} 行格式错误：应为 艺名|开始日期|结束日期");
            string name = parts[0].Trim();
            if (name.Length == 0) throw new InvalidOperationException($"艺名第 {lineNo} 行缺少名字");
            string from = parts.Length > 1 ? ValidateDate(parts[1].Trim(), lineNo) : "";
            string to = parts.Length > 2 ? ValidateDate(parts[2].Trim(), lineNo) : "";
            if (from.Length > 0 && to.Length > 0 && string.CompareOrdinal(to, from) < 0)
                throw new InvalidOperationException($"艺名第 {lineNo} 行结束日期早于开始日期");
            result.Add(new PersonNameUsage { Name = name, Kind = "stage", ValidFrom = from, ValidTo = to, Position = result.Count });
        }
        return result;
    }

    internal static string ValidateDate(string value, int lineNo)
    {
        if (value.Length == 0) return "";
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            throw new InvalidOperationException($"第 {lineNo} 行日期格式需为 yyyy-MM-dd");
        return value;
    }
}

/// <summary>人员在某个社交平台上的账号；平台可为内置或用户自定义。</summary>
public sealed class PersonSocialAccount
{
    public long Id { get; set; }
    public long PersonId { get; set; }
    public long PlatformId { get; set; }
    public string PlatformKey { get; set; } = "";
    public string PlatformName { get; set; } = "";
    public string Handle { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Url { get; set; } = "";
    public bool IsPrimary { get; set; }
    public string ValidFrom { get; set; } = "";
    public string ValidTo { get; set; } = "";
    public int Position { get; set; }

    public static string FormatText(IEnumerable<PersonSocialAccount> accounts)
        => string.Join("\n", accounts.Select(a => string.Join('|',
            a.PlatformKey, a.Handle, a.DisplayName, a.Url, a.ValidFrom, a.ValidTo, a.IsPrimary ? "1" : "0")));

    /// <summary>每行：平台|账号|显示名|URL|开始日期|结束日期|主账号(1/0)。</summary>
    public static List<PersonSocialAccount> ParseText(string? text)
    {
        var result = new List<PersonSocialAccount>();
        int lineNo = 0;
        foreach (string raw in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            lineNo++;
            var parts = raw.Split('|');
            if (parts.Length is < 2 or > 7)
                throw new InvalidOperationException($"社交账号第 {lineNo} 行格式错误：应为 平台|账号|显示名|URL|开始|结束|主账号");
            string platform = parts[0].Trim();
            string handle = parts[1].Trim();
            if (platform.Length == 0 || handle.Length == 0)
                throw new InvalidOperationException($"社交账号第 {lineNo} 行缺少平台或账号");
            string from = parts.Length > 4 ? PersonNameUsage.ValidateDate(parts[4].Trim(), lineNo) : "";
            string to = parts.Length > 5 ? PersonNameUsage.ValidateDate(parts[5].Trim(), lineNo) : "";
            result.Add(new PersonSocialAccount
            {
                PlatformKey = platform,
                Handle = handle,
                DisplayName = parts.Length > 2 ? parts[2].Trim() : "",
                Url = parts.Length > 3 ? parts[3].Trim() : "",
                ValidFrom = from,
                ValidTo = to,
                IsPrimary = parts.Length > 6 && parts[6].Trim() == "1",
                Position = result.Count,
            });
        }
        return result;
    }
}

/// <summary>两条条目之间对应时间区间的有向映射。</summary>
public sealed class EntrySegmentMatch
{
    public long Id { get; set; }
    public long EntryId { get; set; }
    public long RelatedEntryId { get; set; }
    public string RelatedCode { get; set; } = "";
    public string RelatedTitle { get; set; } = "";
    public double? FromStart { get; set; }
    public double? FromEnd { get; set; }
    public double? ToStart { get; set; }
    public double? ToEnd { get; set; }
    public string MatchKind { get; set; } = "overlap";
    public double Confidence { get; set; } = 1;
    public string Note { get; set; } = "";

    /// <summary>
    /// 片段映射的文本往返：首列是关系另一端的引用（编号优先，编号缺失时退回 #&lt;id&gt;），
    /// 其余依次是类型、起点、终点、目标起点、目标终点与备注；一行一条，时间用 - 表示整片。
    /// </summary>
    public static string FormatText(IEnumerable<EntrySegmentMatch> matches)
        => string.Join("\n", matches.Select(m => string.Join('|',
            EntryRelationRef.Format(m.RelatedCode, m.RelatedEntryId),
            m.MatchKind, Time(m.FromStart), Time(m.FromEnd), Time(m.ToStart), Time(m.ToEnd), m.Note)));

    private static string Time(double? value) => value is double v ? v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "-";

    /// <summary>每行：目标引用|类型|起点|终点|目标起点|目标终点|备注；时间用 - 表示整片。</summary>
    public static List<EntrySegmentMatch> ParseText(string? text, Func<string, (long Id, string Code, string Title)?> resolve)
    {
        var result = new List<EntrySegmentMatch>();
        int lineNo = 0;
        foreach (string raw in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            lineNo++;
            var parts = raw.Split('|');
            if (parts.Length is < 2 or > 7)
                throw new InvalidOperationException($"片段映射第 {lineNo} 行格式错误：应为 目标引用|类型|起点|终点|目标起点|目标终点|备注");
            string reference = parts[0].Trim();
            string kind = parts[1].Trim().ToLowerInvariant() switch
            {
                "contains" => "contains",
                "contained_by" => "contained_by",
                "overlap" => "overlap",
                _ => throw new InvalidOperationException($"片段映射第 {lineNo} 行类型无效：{parts[1]}"),
            };
            if (reference.Length == 0)
                throw new InvalidOperationException($"片段映射第 {lineNo} 行缺少目标引用");
            var target = resolve(reference) ?? throw new InvalidOperationException($"片段映射第 {lineNo} 行找不到条目：{reference}");
            var match = new EntrySegmentMatch
            {
                RelatedEntryId = target.Id,
                RelatedCode = target.Code,
                RelatedTitle = target.Title,
                MatchKind = kind,
                FromStart = ParseTime(parts, 2, lineNo),
                FromEnd = ParseTime(parts, 3, lineNo),
                ToStart = ParseTime(parts, 4, lineNo),
                ToEnd = ParseTime(parts, 5, lineNo),
                Note = parts.Length > 6 ? parts[6].Trim() : "",
            };
            if ((match.FromStart is null) != (match.FromEnd is null) || (match.ToStart is null) != (match.ToEnd is null))
                throw new InvalidOperationException($"片段映射第 {lineNo} 行时间区间必须成对填写");
            if (match.FromStart is double a && match.FromEnd is double b && b <= a)
                throw new InvalidOperationException($"片段映射第 {lineNo} 行起点必须早于终点");
            if (match.ToStart is double c && match.ToEnd is double d && d <= c)
                throw new InvalidOperationException($"片段映射第 {lineNo} 行目标起点必须早于目标终点");
            result.Add(match);
        }
        return result;
    }

    private static double? ParseTime(string[] parts, int index, int lineNo)
    {
        if (parts.Length <= index) return null;
        string value = parts[index].Trim();
        if (value.Length == 0 || value == "-") return null;
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed) || parsed < 0)
            throw new InvalidOperationException($"片段映射第 {lineNo} 行时间无效：{value}");
        return parsed;
    }
}

/// <summary>社交平台注册表记录；内置平台随 schema 初始化写入，用户也可新增。</summary>
public sealed class SocialPlatformRecord
{
    public long Id { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string UrlTemplate { get; set; } = "";
    public bool IsBuiltin { get; set; }
}

/// <summary>备份导入的同内容组：成员用备份内稳定的条目键表示。</summary>
public sealed class ContentGroupImportRecord
{
    public string Key { get; set; } = "";
    public List<string> EntryKeys { get; set; } = new();
}

/// <summary>备份导入的片段映射：两端用备份内稳定的条目键表示。</summary>
public sealed class SegmentMatchImportRecord
{
    public string FromEntryKey { get; set; } = "";
    public string ToEntryKey { get; set; } = "";
    public double? FromStart { get; set; }
    public double? FromEnd { get; set; }
    public double? ToStart { get; set; }
    public double? ToEnd { get; set; }
    public string MatchKind { get; set; } = "overlap";
    public double Confidence { get; set; } = 1;
    public string Note { get; set; } = "";
}
