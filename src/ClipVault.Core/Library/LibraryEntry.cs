using ClipVault.Media;

namespace ClipVault.Library;

/// <summary>媒体库中的一条条目，包含元数据、原片引用和技术参数。</summary>
public sealed class LibraryEntry
{
    public long Id { get; set; }
    /// <summary>备份包内稳定标识（编号或指纹）；不入库，仅用于导入时重建关系。</summary>
    public string ImportKey { get; set; } = "";
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public double DurationSeconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public string VideoCodec { get; set; } = "";
    public string VideoProfile { get; set; } = "";
    public string PixelFormat { get; set; } = "";
    public string AudioCodec { get; set; } = "";
    public int AudioSampleRate { get; set; }
    public int AudioChannels { get; set; }
    public long BitRate { get; set; }
    public long FileSize { get; set; }
    public string Container { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string FileStatus { get; set; } = "online";
    public string FileModifiedUtc { get; set; } = "";
    /// <summary>入库时记下的文件名；标题乱码或缺失时可据此分辨原片。</summary>
    public string OriginalFileName { get; set; } = "";
    /// <summary>非零表示标题由占位编号生成；用户改成自有标题后标记清零。</summary>
    public long PlaceholderNo { get; set; }
    public bool TitleIsPlaceholder { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public List<string> Actors { get; set; } = new();
    public List<string> Directors { get; set; } = new();
    public List<string> Categories { get; set; } = new();
    public List<long> ActorIds { get; set; } = new();
    public List<long> DirectorIds { get; set; } = new();
    public List<long> CategoryIds { get; set; } = new();

    // 扩展元数据（schema v3）
    public string TitleZh { get; set; } = "";
    public int? Rating { get; set; }
    public long? SeriesId { get; set; }
    public string SeriesName { get; set; } = "";
    public long? PublisherId { get; set; }
    public string PublisherName { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string Magnet { get; set; } = "";
    /// <summary>字幕覆盖策略：auto 自动探测 / yes 有 / no 无。</summary>
    public string SubtitleMode { get; set; } = "auto";
    public bool SubtitleAutoDetected { get; set; }
    public bool Watched { get; set; }
    public string LastWatchedAt { get; set; } = "";
    public int WatchCount { get; set; }
    public string Notes { get; set; } = "";
    /// <summary>视频内容描述；与备注分开保存和检索。</summary>
    public string Content { get; set; } = "";
    /// <summary>上次观看位置（秒，0 表示无记录）；仅当原片播放暂停/切回媒体库/关闭时回写。</summary>
    public double WatchProgressSeconds { get; set; }
    /// <summary>最近一次从本条目导出剪辑结果的时间（UTC ISO）。</summary>
    public string LastEditedAt { get; set; } = "";
    /// <summary>原片音轨语言（FFprobe tags.language，如 ja / zh / en）。</summary>
    public string AudioLanguage { get; set; } = "";
    /// <summary>原片字幕语言（内封字幕流语言，逗号分隔；如 zh,en）。</summary>
    public string SubtitleLanguages { get; set; } = "";
    /// <summary>除当前路径外的历史文件位置（最近优先）；由重定位/重新关联保留。</summary>
    public List<string> PathHistory { get; set; } = new();
    /// <summary>所属同内容组；无组时为 null。</summary>
    public long? ContentGroupId { get; set; }
    /// <summary>同内容组中除本条目外的成员引用：编号优先，成员无编号时为 #&lt;条目 id&gt;。</summary>
    public List<string> ContentGroupCodes { get; set; } = new();
    /// <summary>同内容组成员的条目 id；与 <see cref="ContentGroupCodes"/> 一一对应，供界面按条目跳转。</summary>
    public List<long> ContentGroupMemberIds { get; set; } = new();
    /// <summary>同内容组成员的标题；与 <see cref="ContentGroupCodes"/> 一一对应，供界面显示。</summary>
    public List<string> ContentGroupMemberTitles { get; set; } = new();
    /// <summary>与本条目相关的有向片段映射。</summary>
    public List<EntrySegmentMatch> SegmentMatches { get; set; } = new();
    public long? SourceEntryId { get; set; }
    /// <summary>预览图资产文件名（位于 data/assets，首张为封面）。</summary>
    public List<string> Images { get; set; } = new();

    public bool IsOnline => string.Equals(FileStatus, "online", StringComparison.OrdinalIgnoreCase);
    public bool IsPending => string.Equals(FileStatus, "pending", StringComparison.OrdinalIgnoreCase);
    public bool HasOriginalFile => FilePath.Length > 0;
    public string StatusText => IsPending ? "待关联" : IsOnline ? "在线" : "丢失";

    public string TitleDisplay => !string.IsNullOrWhiteSpace(Title) ? Title
        : !string.IsNullOrWhiteSpace(Code) ? Code
        : OriginalFileName.Length > 0 ? OriginalFileName
        : Path.GetFileName(FilePath);

    public string CodeDisplay => string.IsNullOrWhiteSpace(Code) ? "（无编号）" : Code;
    public bool HasSubtitles => SubtitleMode == "yes" || (SubtitleMode != "no" && SubtitleAutoDetected);
    public string SubtitleDisplay => HasSubtitles ? "有字幕" : "无字幕";
    public string RatingDisplay => Rating is int rating ? $"{rating}/10" : "未评分";
    public string WatchedDisplay => Watched ? "已看" : "未看";
    public string ExtendedSummary => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(TitleZh) ? "" : TitleZh,
        string.IsNullOrWhiteSpace(Content) ? "" : Content,
        Rating is int r ? $"评分 {r}/10" : "",
        string.IsNullOrWhiteSpace(SeriesName) ? "" : "系列 " + SeriesName,
        string.IsNullOrWhiteSpace(PublisherName) ? "" : PublisherName,
        Watched ? "已看" : "",
        SubtitleDisplay,
    }.Where(x => x.Length > 0));

    /// <summary>列表行预览文本：只保留译名与内容描述，其余字段由可点击链接展示。</summary>
    public string ListPreviewText => JoinParts(" · ",
        string.IsNullOrWhiteSpace(TitleZh) ? "" : TitleZh,
        string.IsNullOrWhiteSpace(Content) ? "" : Content);

    public string WatchProgressDisplay
    {
        get
        {
            if (WatchProgressSeconds <= 0) return "未记录观看进度";
            string elapsed = FormatSeconds(WatchProgressSeconds);
            if (DurationSeconds <= 0) return $"观看进度 {elapsed}";
            double pct = Math.Clamp(WatchProgressSeconds / DurationSeconds * 100, 0, 100);
            return $"观看进度 {elapsed} / {FormatSeconds(DurationSeconds)}（{pct:0}%）";
        }
    }

    public string LanguageDisplay
        => $"语言：{(AudioLanguage.Length > 0 ? AudioLanguage : "未探测")} · 字幕语言：{(SubtitleLanguages.Length > 0 ? SubtitleLanguages : "未探测")}";

    public string LastEditedDisplay
        => LastEditedAt.Length > 0 ? "最近剪辑：" + ActivityItem.FormatLocal(LastEditedAt) : "最近剪辑：尚未剪辑";

    /// <summary>列表行可点击字段（评分/已看/字幕/演员/导演/类别/系列/出版商）。</summary>
    public List<EntryLink> QuickLinks
    {
        get
        {
            var links = new List<EntryLink>();
            if (Rating is int rating) links.Add(new EntryLink($"评分 {rating}/10", BrowseScope.Rating(rating)));
            if (Watched) links.Add(new EntryLink("已看", BrowseScope.Watched()));
            links.Add(new EntryLink(HasSubtitles ? "有字幕" : "无字幕", BrowseScope.Subtitle(HasSubtitles)));
            for (int i = 0; i < Actors.Count && i < ActorIds.Count; i++)
                links.Add(new EntryLink("演员：" + Actors[i], BrowseScope.Person(ActorIds[i], Actors[i], LibraryStore.RoleActor)));
            for (int i = 0; i < Directors.Count && i < DirectorIds.Count; i++)
                links.Add(new EntryLink("导演：" + Directors[i], BrowseScope.Person(DirectorIds[i], Directors[i], LibraryStore.RoleDirector)));
            for (int i = 0; i < Categories.Count && i < CategoryIds.Count; i++)
                links.Add(new EntryLink("类别：" + Categories[i], BrowseScope.Category(CategoryIds[i], Categories[i])));
            if (SeriesId is long sid && SeriesName.Length > 0)
                links.Add(new EntryLink("系列：" + SeriesName, BrowseScope.Series(sid, SeriesName)));
            if (PublisherId is long pid && PublisherName.Length > 0)
                links.Add(new EntryLink("出版商：" + PublisherName, BrowseScope.Publisher(pid, PublisherName)));
            return links;
        }
    }

    public BrowseScope CodeScope => BrowseScope.Code(Code);
    public BrowseScope StatusScope => BrowseScope.FileStatus(FileStatus);

    private static string FormatSeconds(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
    public string DurationText => DurationSeconds > 0 ? MainViewModelFormatTime(DurationSeconds) : "--:--";
    public string ResolutionText => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "";
    public string FpsText => Fps > 0 ? $"{Fps:0.##} fps" : "";
    public string SizeText => FileSize > 0 ? MediaProbe.FormatSize(FileSize) : "";

    public string VideoCodecDisplay =>
        (VideoCodec.ToLowerInvariant() switch
        {
            "h264" => "H.264",
            "hevc" => "HEVC",
            "av1" => "AV1",
            "vp9" => "VP9",
            "vp8" => "VP8",
            "mpeg4" => "MPEG-4",
            "mpeg2video" => "MPEG-2",
            "" => "",
            var other => other.ToUpperInvariant(),
        }) is { Length: > 0 } b
            ? (string.IsNullOrWhiteSpace(VideoProfile) ? b : $"{b} {VideoProfile}")
            : "";

    public string TechnicalSummary => JoinParts(
        " · ",
        Container,
        VideoCodecDisplay,
        ResolutionText,
        FpsText,
        PixelFormat,
        BitRate > 0 ? $"{BitRate / 1_000_000.0:0.0} Mbps" : "",
        SizeText,
        AudioCodec.Length == 0
            ? ""
            : string.Join(
                ' ',
                new List<string> { "音频", AudioCodec.ToUpperInvariant() }
                    .Concat(AudioSampleRate > 0 ? [$"{AudioSampleRate / 1000.0:0.#} kHz"] : [])
                    .Concat(AudioChannels > 0 ? [$"{AudioChannels} ch"] : [])));

    public string ListSummary
        => JoinParts(" · ", DurationText != "--:--" ? DurationText : "", ResolutionText, VideoCodecDisplay, SizeText);

    public string PeopleSummary
        => JoinParts(
            "　",
            Actors.Count > 0 ? "演员：" + string.Join("、", Actors) : "",
            Directors.Count > 0 ? "导演：" + string.Join("、", Directors) : "",
            Categories.Count > 0 ? "类别：" + string.Join("、", Categories) : "");

    private static string JoinParts(string separator, params string[] parts)
        => string.Join(separator, parts.Where(p => p.Length > 0));

    private static string MainViewModelFormatTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
}

public sealed class IngestResult
{
    public long EntryId { get; init; }
    public bool Created { get; init; }
    public LibraryEntry Entry { get; init; } = new();
}

internal sealed class IngestBatchItem
{
    public string Path { get; init; } = "";
    public MediaInfo? Info { get; init; }
    public string Fingerprint { get; init; } = "";
}
