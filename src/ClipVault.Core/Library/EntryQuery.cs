using System.Reflection;

namespace ClipVault.Library;

public sealed class EntryQuery
{
    /// <summary>关键词：编号/标题/人员/类别（FTS5 + LIKE 子串兜底）。</summary>
    public string Keyword { get; set; } = "";
    public string Code { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Director { get; set; } = "";
    public string Category { get; set; } = "";
    public string Series { get; set; } = "";
    public string Publisher { get; set; } = "";
    public long? PersonId { get; set; }
    public string PersonRole { get; set; } = "";
    public long? CategoryId { get; set; }
    public long? SeriesId { get; set; }
    public long? PublisherId { get; set; }
    public bool? Watched { get; set; }
    /// <summary>精确评分（0–10）。</summary>
    public int? Rating { get; set; }
    /// <summary>true 只看已评分条目。</summary>
    public bool? HasRating { get; set; }
    /// <summary>字幕策略解析后是否有字幕（含自动探测）。</summary>
    public bool? HasSubtitles { get; set; }
    public long? SourceEntryId { get; set; }
    public long? ContentGroupId { get; set; }
    public double? MinDuration { get; set; }
    public double? MaxDuration { get; set; }
    public string Resolution { get; set; } = "";
    public string VideoCodec { get; set; } = "";
    /// <summary>音频编码；none 表示无音轨。</summary>
    public string AudioCodec { get; set; } = "";
    public string FileStatus { get; set; } = "";
    /// <summary>条目标记：空 / pending（无原片）/ placeholder（标题待补全）。</summary>
    public string EntryFlag { get; set; } = "";

    private static readonly PropertyInfo[] FilterProperties = typeof(EntryQuery)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite)
        .ToArray();

    /// <summary>
    /// 没有任何筛选条件：所有属性都为空。
    /// 由属性列表推导而非逐个手写，避免新增筛选项时漏改这里而误判成「未筛选」。
    /// </summary>
    public bool IsEmpty
    {
        get
        {
            foreach (PropertyInfo property in FilterProperties)
            {
                object? value = property.GetValue(this);
                if (value is string text)
                {
                    if (!string.IsNullOrWhiteSpace(text)) return false;
                    continue;
                }
                if (value is null) continue;
                if (value is bool flag)
                {
                    if (flag) return false;
                    continue;
                }
                if (value is long or int or double or float or decimal) return false;
                return false;
            }
            return true;
        }
    }
}

public sealed class SearchResult
{
    public List<LibraryEntry> Entries { get; init; } = new();
    public int TotalCount { get; init; }
    public int OnlineCount { get; init; }
    public int MissingCount { get; init; }
    public int PendingCount { get; init; }
    public int Offset { get; init; }
    public bool HasMore => Offset + Entries.Count < TotalCount;
}
