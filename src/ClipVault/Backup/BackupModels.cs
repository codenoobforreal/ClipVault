using ClipVault.Library;

namespace ClipVault.Backup;

public enum ImportMode
{
    Merge,
    Replace,
}

public sealed class BackupManifest
{
    public const int SupportedSchemaVersion = 1;

    public string Format { get; set; } = "ClipVault.mblib";
    public int SchemaVersion { get; set; } = SupportedSchemaVersion;
    public string AppVersion { get; set; } = "";
    public string ExportedAt { get; set; } = "";
    public int EntryCount { get; set; }
    public int PeopleCount { get; set; }
    public int CategoryCount { get; set; }
}

public sealed class BackupPerson
{
    public string Name { get; set; } = "";
    /// <summary>actor / director。</summary>
    public string Role { get; set; } = "";
}

public sealed class BackupEntry
{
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
    public string FileStatus { get; set; } = "";
    public string FileModifiedUtc { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";

    public List<string> Actors { get; set; } = new();
    public List<string> Directors { get; set; } = new();
    public List<string> Categories { get; set; } = new();
}

public sealed class BackupLibrary
{
    public int SchemaVersion { get; set; } = BackupManifest.SupportedSchemaVersion;
    public List<BackupEntry> Entries { get; set; } = new();
    public List<BackupPerson> People { get; set; } = new();
    public List<string> Categories { get; set; } = new();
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
    public long SizeBytes { get; init; }
    public string ExportedAt { get; init; } = "";
}

public sealed class ImportOptions
{
    public ImportMode Mode { get; set; } = ImportMode.Merge;
    /// <summary>导入后扫描该目录，把缺失的新条目按内容指纹重新绑定（可选）。</summary>
    public string? RelocateDirectory { get; set; }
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
    public int RelocatedCount { get; init; }
    public RelocationResult? Relocation { get; init; }
}
