using ClipVault.Media;

namespace ClipVault.Library;

/// <summary>媒体库中的一条条目，包含元数据、原片引用和技术参数。</summary>
public sealed class LibraryEntry
{
    public long Id { get; set; }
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

    public bool IsOnline => string.Equals(FileStatus, "online", StringComparison.OrdinalIgnoreCase);
    public bool IsPending => string.Equals(FileStatus, "pending", StringComparison.OrdinalIgnoreCase);
    public bool HasOriginalFile => FilePath.Length > 0;
    public string StatusText => IsPending ? "待关联" : IsOnline ? "在线" : "丢失";

    public string TitleDisplay =>
        !string.IsNullOrWhiteSpace(Title) ? Title
        : !string.IsNullOrWhiteSpace(Code) ? Code
        : OriginalFileName.Length > 0 ? OriginalFileName
        : Path.GetFileName(FilePath);

    public string CodeDisplay => string.IsNullOrWhiteSpace(Code) ? "（无编号）" : Code;
    public string DurationText => DurationSeconds > 0 ? MainViewModelFormatTime(DurationSeconds) : "--:--";
    public string ResolutionText => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "";
    public string FpsText => Fps > 0 ? $"{Fps:0.##} fps" : "";
    public string SizeText => FileSize > 0 ? MediaProbe.FormatSize(FileSize) : "";

    public string VideoCodecDisplay
    {
        get
        {
            var baseName = VideoCodec.ToLowerInvariant() switch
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
            };
            if (baseName.Length == 0) return "";
            return string.IsNullOrWhiteSpace(VideoProfile) ? baseName : $"{baseName} {VideoProfile}";
        }
    }

    public string TechnicalSummary
    {
        get
        {
            var parts = new List<string>();
            if (Container.Length > 0) parts.Add(Container);
            if (VideoCodecDisplay.Length > 0) parts.Add(VideoCodecDisplay);
            if (ResolutionText.Length > 0) parts.Add(ResolutionText);
            if (FpsText.Length > 0) parts.Add(FpsText);
            if (PixelFormat.Length > 0) parts.Add(PixelFormat);
            if (BitRate > 0) parts.Add($"{BitRate / 1_000_000.0:0.0} Mbps");
            if (SizeText.Length > 0) parts.Add(SizeText);
            if (AudioCodec.Length > 0)
            {
                var audio = new List<string> { "音频", AudioCodec.ToUpperInvariant() };
                if (AudioSampleRate > 0) audio.Add($"{AudioSampleRate / 1000.0:0.#} kHz");
                if (AudioChannels > 0) audio.Add($"{AudioChannels} ch");
                parts.Add(string.Join(' ', audio));
            }
            return string.Join(" · ", parts);
        }
    }

    public string ListSummary
    {
        get
        {
            var parts = new List<string>();
            if (DurationText != "--:--") parts.Add(DurationText);
            if (ResolutionText.Length > 0) parts.Add(ResolutionText);
            if (VideoCodecDisplay.Length > 0) parts.Add(VideoCodecDisplay);
            if (SizeText.Length > 0) parts.Add(SizeText);
            return string.Join(" · ", parts);
        }
    }

    public string PeopleSummary
    {
        get
        {
            var parts = new List<string>();
            if (Actors.Count > 0) parts.Add("演员：" + string.Join("、", Actors));
            if (Directors.Count > 0) parts.Add("导演：" + string.Join("、", Directors));
            if (Categories.Count > 0) parts.Add("类别：" + string.Join("、", Categories));
            return string.Join("　", parts);
        }
    }

    private static string MainViewModelFormatTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        return $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
}

public sealed class IngestResult
{
    public long EntryId { get; init; }
    public bool Created { get; init; }
    public LibraryEntry Entry { get; init; } = new();
}

/// <summary>批量入库项：已完成探测与指纹计算后的文件信息（入库核心的内部输入）。</summary>
internal sealed class IngestBatchItem
{
    public string Path { get; init; } = "";
    public MediaInfo? Info { get; init; }
    public string Fingerprint { get; init; } = "";
}
