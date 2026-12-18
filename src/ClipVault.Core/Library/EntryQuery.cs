namespace ClipVault.Library;

/// <summary>多条件搜索筛选参数；空值表示不限。</summary>
public sealed class EntryQuery
{
    /// <summary>关键词：编号/标题/人员/类别（FTS5 + LIKE 子串兜底）。</summary>
    public string Keyword { get; set; } = "";
    public string Code { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Director { get; set; } = "";
    public string Category { get; set; } = "";
    public double? MinDuration { get; set; }
    public double? MaxDuration { get; set; }
    /// <summary>4k / 1080p / 720p / sd。</summary>
    public string Resolution { get; set; } = "";
    public string VideoCodec { get; set; } = "";
    /// <summary>音频编码；none 表示无音轨。</summary>
    public string AudioCodec { get; set; } = "";
    /// <summary>online / missing / pending。</summary>
    public string FileStatus { get; set; } = "";
    /// <summary>条目标记：空 / pending（无原片）/ placeholder（标题待补全）。</summary>
    public string EntryFlag { get; set; } = "";

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Keyword) && string.IsNullOrWhiteSpace(Code) &&
        string.IsNullOrWhiteSpace(Actor) && string.IsNullOrWhiteSpace(Director) &&
        string.IsNullOrWhiteSpace(Category) && MinDuration == null && MaxDuration == null &&
        string.IsNullOrWhiteSpace(Resolution) && string.IsNullOrWhiteSpace(VideoCodec) &&
        string.IsNullOrWhiteSpace(AudioCodec) && string.IsNullOrWhiteSpace(FileStatus) &&
        string.IsNullOrWhiteSpace(EntryFlag);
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
