using ClipVault.Library;

namespace ClipVault.Backup;

public enum ImportMode
{
    Merge,
    Replace,
}

public sealed class BackupManifest
{
    /// <summary>v1：条目元数据；v2：扩展元数据/人员资料/图片资产；v3：内容描述、条目关系、艺名、社交账号与类别别名；v4：观看进度、最近剪辑、语言/字幕语言与历史路径。</summary>
    public const int SupportedSchemaVersion = 4;

    public string Format { get; set; } = "ClipVault.mblib";
    public int SchemaVersion { get; set; } = SupportedSchemaVersion;
    public string AppVersion { get; set; } = "";
    public string ExportedAt { get; set; } = "";
    public int EntryCount { get; set; }
    public int PeopleCount { get; set; }
    public int CategoryCount { get; set; }
    public int AssetCount { get; set; }
}

public sealed class BackupPerson
{
    public string Name { get; set; } = "";
    /// <summary>v1 兼容角色字段（取首个角色）；v2 使用 Roles 列表。</summary>
    public string Role { get; set; } = "";
    public List<string> Roles { get; set; } = new();
    public string RealName { get; set; } = "";
    public List<string> FormerNames { get; set; } = new();
    public List<PersonNameUsage> NameUsages { get; set; } = new();
    public List<PersonSocialAccount> SocialAccounts { get; set; } = new();
    public string Birthday { get; set; } = "";
    public string Birthplace { get; set; } = "";
    public string Bio { get; set; } = "";
    public string AvatarAsset { get; set; } = "";
    public List<string> PhotoAssets { get; set; } = new();
}

public sealed class BackupEntry
{
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string TitleZh { get; set; } = "";
    public int? Rating { get; set; }
    public string Series { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string Magnet { get; set; } = "";
    public string SubtitleMode { get; set; } = "auto";
    public bool SubtitleAutoDetected { get; set; }
    public bool Watched { get; set; }
    public string LastWatchedAt { get; set; } = "";
    public int WatchCount { get; set; }
    public string Notes { get; set; } = "";
    /// <summary>视频内容描述；v3 起写入。</summary>
    public string Content { get; set; } = "";
    /// <summary>上次观看位置（秒）；v4 起写入。</summary>
    public double WatchProgressSeconds { get; set; }
    /// <summary>最近一次导出剪辑结果时间；v4 起写入。</summary>
    public string LastEditedAt { get; set; } = "";
    /// <summary>音轨语言；v4 起写入。</summary>
    public string AudioLanguage { get; set; } = "";
    /// <summary>字幕语言；v4 起写入。</summary>
    public string SubtitleLanguages { get; set; } = "";
    /// <summary>历史文件位置（不含当前路径）；v4 起写入。</summary>
    public List<string> PathHistory { get; set; } = new();
    /// <summary>包内稳定条目键（编号或指纹）；仅用于重建关系。</summary>
    public string EntryKey { get; set; } = "";
    /// <summary>同内容组键；同键条目属于同一组。</summary>
    public string ContentGroupKey { get; set; } = "";
    public List<string> Images { get; set; } = new();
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
    public string FileStatus { get; set; } = "";
    public string FileModifiedUtc { get; set; } = "";
    /// <summary>无原片条目也能备份还原：原文件名、占位编号与标题占位标记。</summary>
    public string OriginalFileName { get; set; } = "";
    public long PlaceholderNo { get; set; }
    public bool TitleIsPlaceholder { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public List<string> Actors { get; set; } = new();
    public List<string> Directors { get; set; } = new();
    public List<string> Categories { get; set; } = new();
}

public sealed class BackupNamedEntity
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Slug { get; set; } = "";
    public List<string> Aliases { get; set; } = new();
    public string MergedIntoName { get; set; } = "";
}

/// <summary>备份中的有向片段映射；条目用包内稳定键引用。</summary>
public sealed class BackupSegmentMatch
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

public sealed class BackupLibrary
{
    public int SchemaVersion { get; set; } = BackupManifest.SupportedSchemaVersion;
    public List<BackupEntry> Entries { get; set; } = new();
    public List<BackupPerson> People { get; set; } = new();
    public List<string> Categories { get; set; } = new();
    public List<BackupNamedEntity> CategoryDetails { get; set; } = new();
    public List<BackupNamedEntity> Series { get; set; } = new();
    public List<BackupNamedEntity> Publishers { get; set; } = new();
    public List<BackupSegmentMatch> SegmentMatches { get; set; } = new();
    public List<SocialPlatformRecord> SocialPlatforms { get; set; } = new();
}

public sealed class BackupArchive
{
    public BackupManifest Manifest { get; init; } = new();
    public BackupLibrary Library { get; init; } = new();
}

public sealed class BackupExportResult
{
    public string FilePath { get; init; } = "";
    public int EntryCount { get; init; }
    public int AssetCount { get; init; }
    public long SizeBytes { get; init; }
    public string ExportedAt { get; init; } = "";
}

public sealed class BackupImportSummary
{
    public int TotalInBackup { get; init; }
    public int Created { get; init; }
    public int Merged { get; init; }
    public int ReplacedCleared { get; init; }
    public List<long> CreatedIds { get; init; } = new();
    public List<long> MergedIds { get; init; } = new();
    public int MissingCount { get; init; }
    public List<long> MissingCreatedIds { get; init; } = new();
    public int ImportedAssets { get; init; }
    /// <summary>导入期间被丢弃的字段级警告；外部备份包里的非法值不阻断导入，但要报告。</summary>
    public List<MetadataImportWarning> Warnings { get; init; } = new();
}
