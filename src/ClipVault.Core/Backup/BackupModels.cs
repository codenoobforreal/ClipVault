namespace ClipVault.Backup;

public enum ImportMode
{
    Merge,
    Replace,
}

public sealed class BackupManifest
{
    /// <summary>v1：条目元数据；v2：增加扩展元数据、人员资料与图片资产（assets/）。</summary>
    public const int SupportedSchemaVersion = 2;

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
    public bool Favorite { get; set; }
    public string Notes { get; set; } = "";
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
}
