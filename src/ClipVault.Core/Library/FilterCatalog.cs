namespace ClipVault.Library;

/// <summary>
/// 筛选目录：媒体库筛选项的唯一词汇表。
/// 每项同时给出下拉里的标签、判定条目是否落在该项内的条件，以及存储层的查询解释，
/// 让界面选项、条目判定与查询解释不再各写一份。
/// </summary>
public sealed record FilterCatalogItem(string Key, string Label)
{
    /// <summary>该项对应的查询条件片段；空表示该项不额外限制条件。</summary>
    public string WhereClause { get; init; } = "";

    /// <summary>短标签：用于条目上的字段链接等窄空间展示；为空时用 <see cref="Label"/>。</summary>
    public string ShortLabel { get; init; } = "";

    /// <summary>该项是否为按值精确匹配（存储层用参数化查询而非内联片段）。</summary>
    public bool MatchesValue { get; init; }

    /// <summary>该项是否落在给定的分辨率上；用于把条目的技术参数归到某一档。</summary>
    public Func<int, int, bool>? MatchesResolution { get; init; }
}

/// <summary>筛选目录 module：独占筛选项的标签、判定与查询解释。</summary>
public static class FilterCatalog
{
    /// <summary>分辨率档位：4K（≥3840×2160）、1080p 及以上、720p 及以上、低于 720p。</summary>
    public static readonly IReadOnlyList<FilterCatalogItem> Resolutions =
    [
        new("", "全部"),
        new("4k", "4K（≥3840×2160）")
        {
            ShortLabel = "4K",
            WhereClause = "e.width >= 3840 AND e.height >= 2160",
            MatchesResolution = (w, h) => w >= 3840 && h >= 2160,
        },
        new("1080p", "1080p 及以上")
        {
            ShortLabel = "1080p",
            WhereClause = "e.width >= 1920 AND e.height >= 1080",
            MatchesResolution = (w, h) => w >= 1920 && h >= 1080,
        },
        new("720p", "720p 及以上")
        {
            ShortLabel = "720p",
            WhereClause = "e.width >= 1280 AND e.height >= 720",
            MatchesResolution = (w, h) => w >= 1280 && h >= 720,
        },
        new("sd", "低于 720p")
        {
            ShortLabel = "SD",
            WhereClause = "e.height > 0 AND e.height < 720",
            MatchesResolution = (w, h) => h > 0 && h < 720,
        },
    ];

    /// <summary>视频编码档位。</summary>
    public static readonly IReadOnlyList<FilterCatalogItem> VideoCodecs =
    [
        new("", "全部"),
        new("h264", "H.264") { MatchesValue = true },
        new("hevc", "HEVC") { MatchesValue = true },
        new("av1", "AV1") { MatchesValue = true },
        new("vp9", "VP9") { MatchesValue = true },
        new("mpeg4", "MPEG-4") { MatchesValue = true },
    ];

    /// <summary>音频编码档位；none 表示无音轨。</summary>
    public static readonly IReadOnlyList<FilterCatalogItem> AudioCodecs =
    [
        new("", "全部"),
        new("aac", "AAC") { MatchesValue = true },
        new("ac3", "AC3") { MatchesValue = true },
        new("eac3", "E-AC3") { MatchesValue = true },
        new("flac", "FLAC") { MatchesValue = true },
        new("opus", "Opus") { MatchesValue = true },
        new("mp3", "MP3") { MatchesValue = true },
        new("none", "无音频") { WhereClause = "e.audio_codec = ''" },
    ];

    /// <summary>文件状态：在线、丢失、待关联。</summary>
    public static readonly IReadOnlyList<FilterCatalogItem> FileStatuses =
    [
        new("", "全部"),
        new(LibraryStore.StatusOnline, "在线") { MatchesValue = true },
        new(LibraryStore.StatusMissing, "丢失") { MatchesValue = true },
        new(LibraryStore.StatusPending, "待关联") { MatchesValue = true },
    ];

    /// <summary>
    /// 条目标记：仅看标题待补全。
    /// 界面不再单列「仅看无原片」——它与文件状态的「待关联」是同一条件（file_status=pending），
    /// 保留两份会让同一个筛选有两处口径；需要时用文件状态筛选。
    /// 「pending」仍可作为查询条件使用（与文件状态等价），但不再出现在界面的下拉里。
    /// </summary>
    public static readonly IReadOnlyList<FilterCatalogItem> EntryFlags =
    [
        new("", "全部"),
        new("placeholder", "仅看标题待补全") { WhereClause = "e.title_is_placeholder = 1" },
    ];

    /// <summary>与文件状态等价的条目标记（file_status=pending）：供查询使用，不出现在界面下拉里。</summary>
    public const string FlagPending = "pending";

    /// <summary>按 key 取目录项；取不到时返回 null。</summary>
    public static FilterCatalogItem? Find(IReadOnlyList<FilterCatalogItem> items, string? key)
    {
        string normalized = (key ?? "").Trim().ToLowerInvariant();
        foreach (FilterCatalogItem item in items)
        {
            if (string.Equals(item.Key, normalized, StringComparison.OrdinalIgnoreCase)) return item;
        }
        return null;
    }

    /// <summary>
    /// 条目标记的查询解释。
    /// 「pending」与文件状态的「待关联」等价，仍可作为查询条件使用，但不在界面下拉里单列。
    /// </summary>
    public static string EntryFlagClause(string? key)
    {
        string normalized = (key ?? "").Trim().ToLowerInvariant();
        if (normalized == FlagPending) return $"e.file_status = '{LibraryStore.StatusPending}'";
        FilterCatalogItem? item = Find(EntryFlags, normalized);
        return item == null ? "" : item.WhereClause;
    }

    /// <summary>条目的分辨率落在哪一档；尺寸未知时返回空 key。</summary>
    public static string ResolutionKey(int width, int height)
    {
        foreach (FilterCatalogItem item in Resolutions)
        {
            if (item.MatchesResolution is { } matches && matches(width, height)) return item.Key;
        }
        return "";
    }

    /// <summary>分辨率档位的中文标签；key 不存在时返回空串。</summary>
    public static string ResolutionLabel(string? key)
    {
        FilterCatalogItem? item = Find(Resolutions, key);
        return item == null || item.Key.Length == 0 ? "" : item.Label;
    }

    /// <summary>分辨率档位的短标签（条目字段链接用）；key 不存在时返回空串。</summary>
    public static string ResolutionShortLabel(string? key)
    {
        FilterCatalogItem? item = Find(Resolutions, key);
        if (item == null || item.Key.Length == 0) return "";
        return item.ShortLabel.Length > 0 ? item.ShortLabel : item.Label;
    }
}
