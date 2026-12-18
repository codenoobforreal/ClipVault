using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ClipVault.Config;
using ClipVault.Library;

namespace ClipVault.Backup;

/// <summary>
/// .mblib 备份包导出与导入：单文件 zip，包含 manifest.json（格式/版本/导出时间/计数）
/// 与 library.json（条目、人员、类别、原片引用与内容指纹）。导出视频文件本身不进入备份包。
/// </summary>
public static class BackupService
{
    public const string ManifestEntryName = "manifest.json";
    public const string LibraryEntryName = "library.json";
    public const string Extension = ".mblib";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly AppJsonContext JsonContext = new(JsonOptions);

    public static string AppVersion
    {
        get
        {
            var asm = typeof(BackupService).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var plus = info.IndexOf('+');
                return plus > 0 ? info[..plus] : info;
            }
            var ver = asm.GetName().Version;
            return ver == null ? "0.1.0" : $"{ver.Major}.{ver.Minor}.{ver.Build}";
        }
    }

    // ---------------------------------------------------------------- 导出

    public static BackupExportResult Export(LibraryStore store, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("导出路径为空", nameof(outputPath));
        outputPath = Path.GetFullPath(outputPath);
        if (!outputPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            outputPath += Extension;

        var entries = store.GetAll();
        var exportedAt = DateTimeOffset.Now.ToString("o");
        var people = new List<BackupPerson>();
        var peopleSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new List<string>();
        var categorySeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var libEntries = new List<BackupEntry>(entries.Count);
        foreach (var e in entries)
        {
            foreach (var a in e.Actors)
                if (peopleSeen.Add("actor:" + a)) people.Add(new BackupPerson { Name = a, Role = LibraryStore.RoleActor });
            foreach (var d in e.Directors)
                if (peopleSeen.Add("director:" + d)) people.Add(new BackupPerson { Name = d, Role = LibraryStore.RoleDirector });
            foreach (var c in e.Categories)
                if (categorySeen.Add(c)) categories.Add(c);

            libEntries.Add(new BackupEntry
            {
                Code = e.Code,
                Title = e.Title,
                DurationSeconds = e.DurationSeconds,
                Width = e.Width,
                Height = e.Height,
                Fps = e.Fps,
                VideoCodec = e.VideoCodec,
                VideoProfile = e.VideoProfile,
                PixelFormat = e.PixelFormat,
                AudioCodec = e.AudioCodec,
                AudioSampleRate = e.AudioSampleRate,
                AudioChannels = e.AudioChannels,
                BitRate = e.BitRate,
                FileSize = e.FileSize,
                Container = e.Container,
                FilePath = e.FilePath,
                Fingerprint = e.Fingerprint,
                FileStatus = e.FileStatus,
                FileModifiedUtc = e.FileModifiedUtc,
                OriginalFileName = e.OriginalFileName,
                PlaceholderNo = e.PlaceholderNo,
                TitleIsPlaceholder = e.TitleIsPlaceholder,
                CreatedAt = e.CreatedAt,
                UpdatedAt = e.UpdatedAt,
                Actors = new List<string>(e.Actors),
                Directors = new List<string>(e.Directors),
                Categories = new List<string>(e.Categories),
            });
        }

        var manifest = new BackupManifest
        {
            Format = "ClipVault.mblib",
            SchemaVersion = BackupManifest.SupportedSchemaVersion,
            AppVersion = AppVersion,
            ExportedAt = exportedAt,
            EntryCount = libEntries.Count,
            PeopleCount = people.Count,
            CategoryCount = categories.Count,
        };
        var library = new BackupLibrary
        {
            SchemaVersion = BackupManifest.SupportedSchemaVersion,
            Entries = libEntries,
            People = people,
            Categories = categories,
        };

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tempPath = outputPath + ".part";
        try
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                WriteJsonEntry(zip, ManifestEntryName, manifest);
                WriteJsonEntry(zip, LibraryEntryName, library);
            }
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore */ }
            throw;
        }

        var info = new FileInfo(outputPath);
        return new BackupExportResult
        {
            FilePath = outputPath,
            EntryCount = libEntries.Count,
            SizeBytes = info.Length,
            ExportedAt = exportedAt,
        };
    }

    private static void WriteJsonEntry(ZipArchive zip, string name, BackupManifest value)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, value, JsonContext.BackupManifest);
    }

    private static void WriteJsonEntry(ZipArchive zip, string name, BackupLibrary value)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, value, JsonContext.BackupLibrary);
    }

    // ---------------------------------------------------------------- 读取与校验

    public static BackupArchive ReadArchive(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("备份包路径为空");
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException("备份包不存在", path);

        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new InvalidDataException("备份包损坏或不是有效的 .mblib 归档：" + ex.Message, ex);
        }

        using (zip)
        {
            var manifest = ReadJsonEntry(zip, ManifestEntryName, JsonContext.BackupManifest)
                ?? throw new InvalidDataException("备份包缺少 manifest.json 或内容为空");
            if (manifest.SchemaVersion <= 0)
                throw new InvalidDataException("备份包 manifest.json 的 schemaVersion 无效");
            if (manifest.SchemaVersion > BackupManifest.SupportedSchemaVersion)
                throw new InvalidDataException(
                    $"备份包 schema 版本 {manifest.SchemaVersion} 高于当前支持版本 {BackupManifest.SupportedSchemaVersion}，请升级 ClipVault");

            var library = ReadJsonEntry(zip, LibraryEntryName, JsonContext.BackupLibrary)
                ?? throw new InvalidDataException("备份包缺少 library.json 或内容为空");
            if (library.SchemaVersion > BackupManifest.SupportedSchemaVersion)
                throw new InvalidDataException(
                    $"备份包 library.json schema 版本 {library.SchemaVersion} 高于当前支持版本 {BackupManifest.SupportedSchemaVersion}");
            library.Entries ??= new List<BackupEntry>();
            library.People ??= new List<BackupPerson>();
            library.Categories ??= new List<string>();
            foreach (var e in library.Entries)
            {
                e.Actors ??= new List<string>();
                e.Directors ??= new List<string>();
                e.Categories ??= new List<string>();
            }
            if (manifest.EntryCount != library.Entries.Count)
                throw new InvalidDataException(
                    $"备份包清单不一致：manifest 记录 {manifest.EntryCount} 条，library.json 含 {library.Entries.Count} 条");
            return new BackupArchive { Manifest = manifest, Library = library };
        }
    }

    private static T? ReadJsonEntry<T>(ZipArchive zip, string name, JsonTypeInfo<T> typeInfo)
    {
        var entry = zip.GetEntry(name)
            ?? throw new InvalidDataException($"备份包缺少 {name}");
        try
        {
            using var stream = entry.Open();
            return JsonSerializer.Deserialize(stream, typeInfo);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{name} 无法解析：{ex.Message}", ex);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"读取 {name} 失败：{ex.Message}", ex);
        }
    }

    // ---------------------------------------------------------------- 导入

    public static BackupImportSummary Import(LibraryStore store, string archivePath, ImportMode mode = ImportMode.Merge)
    {
        var archive = ReadArchive(archivePath);
        var entries = archive.Library.Entries.Select(ToLibraryEntry).ToList();
        var apply = store.ApplyImport(entries, mode == ImportMode.Replace);

        return new BackupImportSummary
        {
            TotalInBackup = entries.Count,
            Created = apply.Created,
            Merged = apply.Merged,
            ReplacedCleared = apply.ReplacedCleared,
            CreatedIds = apply.CreatedIds,
            MergedIds = apply.MergedIds,
            MissingCount = apply.MissingCount,
            MissingCreatedIds = apply.MissingCreatedIds,
        };
    }

    private static LibraryEntry ToLibraryEntry(BackupEntry b)
    {
        return new LibraryEntry
        {
            Code = b.Code ?? "",
            Title = b.Title ?? "",
            DurationSeconds = b.DurationSeconds,
            Width = b.Width,
            Height = b.Height,
            Fps = b.Fps,
            VideoCodec = b.VideoCodec ?? "",
            VideoProfile = b.VideoProfile ?? "",
            PixelFormat = b.PixelFormat ?? "",
            AudioCodec = b.AudioCodec ?? "",
            AudioSampleRate = b.AudioSampleRate,
            AudioChannels = b.AudioChannels,
            BitRate = b.BitRate,
            FileSize = b.FileSize,
            Container = b.Container ?? "",
            FilePath = b.FilePath ?? "",
            Fingerprint = b.Fingerprint ?? "",
            FileStatus = b.FileStatus ?? "",
            FileModifiedUtc = b.FileModifiedUtc ?? "",
            OriginalFileName = b.OriginalFileName ?? "",
            PlaceholderNo = b.PlaceholderNo,
            TitleIsPlaceholder = b.TitleIsPlaceholder,
            CreatedAt = b.CreatedAt ?? "",
            UpdatedAt = b.UpdatedAt ?? "",
            Actors = (b.Actors ?? new List<string>()).ToList(),
            Directors = (b.Directors ?? new List<string>()).ToList(),
            Categories = (b.Categories ?? new List<string>()).ToList(),
        };
    }
}
