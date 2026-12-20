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
    public bool? Favorite { get; set; }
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

    public bool IsEmpty => string.IsNullOrWhiteSpace(Keyword) && string.IsNullOrWhiteSpace(Code) && string.IsNullOrWhiteSpace(Actor)
        && string.IsNullOrWhiteSpace(Director) && string.IsNullOrWhiteSpace(Category)
        && string.IsNullOrWhiteSpace(Series) && string.IsNullOrWhiteSpace(Publisher)
        && PersonId == null && CategoryId == null && SeriesId == null && PublisherId == null
        && Watched == null && Favorite == null
        && Rating == null && HasRating == null && HasSubtitles == null
        && SourceEntryId == null && ContentGroupId == null
        && MinDuration == null && MaxDuration == null
        && string.IsNullOrWhiteSpace(Resolution) && string.IsNullOrWhiteSpace(VideoCodec) && string.IsNullOrWhiteSpace(AudioCodec)
        && string.IsNullOrWhiteSpace(FileStatus) && string.IsNullOrWhiteSpace(EntryFlag);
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
