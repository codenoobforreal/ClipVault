using System.IO.Compression;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault.Backup;

/// <summary>.mblib 备份包（单文件 zip：manifest.json + library.json + 可选 assets/ 图片资产，不含原片视频）的导出与导入。</summary>
public static class BackupService
{
    public const string ManifestEntryName = "manifest.json";
    public const string LibraryEntryName = "library.json";
    public const string AssetsFolder = "assets/";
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
            var ver = asm.GetName().Version;
            return !string.IsNullOrWhiteSpace(info)
                ? (info.IndexOf('+') is > 0 and var plus ? info[..plus] : info)
                : ver == null
                    ? "0.1.0"
                    : $"{ver.Major}.{ver.Minor}.{ver.Build}";
        }
    }

    /// <summary>可移植性断言：备份只携带媒体库数据（元数据/编号/指纹/原片路径/用户图片资产），不得夹带 proxies/thumbs 缓存（导出前与导入时都执行）。</summary>
    private static void EnsurePortable(BackupLibrary library)
    {
        // 只禁止派生缓存目录；data/ 仍可放原片（自测夹具与用户自定义位置都可能落在 data 下）
        string[] cacheRoots = [MediaCache.ProxiesDirectory, MediaCache.ThumbsDirectory];
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in library.Entries)
        {
            if (!string.IsNullOrWhiteSpace(e.Code) && !codes.Add(e.Code))
                throw new InvalidDataException($"备份包条目编号重复：{e.Code}");
            foreach (string asset in e.Images ?? [])
            {
                if (!AssetStore.IsValidAssetName(asset))
                    throw new InvalidDataException($"备份包条目图片引用无效：{asset}");
            }
            string fp = e.Fingerprint ?? "";
            if (fp.Contains(Path.DirectorySeparatorChar) || fp.Contains('/') || fp.Contains('\\'))
                throw new InvalidDataException($"备份包条目指纹不是内容标识而是路径：{fp}");
            string path = e.FilePath ?? "";
            if (path.Length == 0) continue; // 无原片占位条目：只有元数据，可安全移植
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"备份包条目原片路径无效：{path}（{ex.Message}）");
            }
            string name = Path.GetFileName(full);
            bool inCacheRoot = cacheRoots.Any(root => full.StartsWith(
                root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
            bool looksLikeCache = name.EndsWith("_strip.jpg", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_view_", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(name, @"_\d+p\.mp4$", RegexOptions.IgnoreCase);
            if (inCacheRoot || looksLikeCache) throw new InvalidDataException($"备份包条目引用了本地缓存文件，无法移植：{path}");
        }
        foreach (var p in library.People)
        {
            if (p.AvatarAsset.Length > 0 && !AssetStore.IsValidAssetName(p.AvatarAsset))
                throw new InvalidDataException($"备份包人员头像引用无效：{p.AvatarAsset}");
            foreach (string asset in p.PhotoAssets ?? [])
            {
                if (!AssetStore.IsValidAssetName(asset))
                    throw new InvalidDataException($"备份包人员图片引用无效：{asset}");
            }
        }
    }

    public static BackupExportResult Export(LibraryStore store, string outputPath, AssetStore assets)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("导出路径为空", nameof(outputPath));
        outputPath = Path.GetFullPath(outputPath);
        if (!outputPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) outputPath += Extension;
        var entries = store.GetAll();
        var exportedAt = DateTimeOffset.Now.ToString("o");
        var roleMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void AddRole(string name, string role)
        {
            if (!roleMap.TryGetValue(name, out var roles))
                roleMap[name] = roles = new List<string>();
            if (!roles.Contains(role)) roles.Add(role);
        }
        var assetNames = new HashSet<string>(StringComparer.Ordinal);
        string EntryKey(LibraryEntry e) => !string.IsNullOrWhiteSpace(e.Code) ? e.Code
            : !string.IsNullOrWhiteSpace(e.Fingerprint) ? e.Fingerprint
            : $"e{e.Id}";
        var keyById = entries.ToDictionary(e => e.Id, EntryKey);
        var groupKeyById = new Dictionary<long, string>();
        foreach (var group in entries.Where(e => e.ContentGroupId is long).GroupBy(e => e.ContentGroupId!.Value))
        {
            string key = "group-" + group.Min(e => e.Id);
            foreach (var e in group) groupKeyById[e.Id] = key;
        }
        var libEntries = new List<BackupEntry>(entries.Count);
        foreach (var e in entries)
        {
            foreach (var a in e.Actors) AddRole(a, LibraryStore.RoleActor);
            foreach (var d in e.Directors) AddRole(d, LibraryStore.RoleDirector);
            var images = e.Images.Where(assets.Exists).Distinct(StringComparer.Ordinal).ToList();
            foreach (string img in images) assetNames.Add(img);
            libEntries.Add(new BackupEntry
            {
                Code = e.Code,
                Title = e.Title,
                TitleZh = e.TitleZh,
                Rating = e.Rating,
                Series = e.SeriesName,
                Publisher = e.PublisherName,
                ReleaseDate = e.ReleaseDate,
                Magnet = e.Magnet,
                SubtitleMode = e.SubtitleMode,
                SubtitleAutoDetected = e.SubtitleAutoDetected,
                Watched = e.Watched,
                LastWatchedAt = e.LastWatchedAt,
                WatchCount = e.WatchCount,
                Favorite = e.Favorite,
                Notes = e.Notes,
                Content = e.Content,
                WatchProgressSeconds = e.WatchProgressSeconds,
                LastEditedAt = e.LastEditedAt,
                AudioLanguage = e.AudioLanguage,
                SubtitleLanguages = e.SubtitleLanguages,
                PathHistory = new List<string>(e.PathHistory),
                EntryKey = keyById[e.Id],
                ContentGroupKey = e.ContentGroupId is long && groupKeyById.TryGetValue(e.Id, out var gkey) ? gkey : "",
                Images = images,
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
        var people = new List<BackupPerson>();
        foreach (var p in store.GetAllPeople())
        {
            if (!roleMap.TryGetValue(p.Name, out var roles) || roles.Count == 0)
                continue;
            string avatar = assets.Exists(p.AvatarAsset) ? p.AvatarAsset : "";
            if (avatar.Length > 0) assetNames.Add(avatar);
            var photos = p.Photos.Where(assets.Exists).Distinct(StringComparer.Ordinal).ToList();
            foreach (string photo in photos) assetNames.Add(photo);
            people.Add(new BackupPerson
            {
                Name = p.Name,
                Role = roles[0],
                Roles = roles,
                RealName = p.RealName,
                FormerNames = new List<string>(p.FormerNames),
                NameUsages = new List<PersonNameUsage>(p.NameUsages),
                SocialAccounts = new List<PersonSocialAccount>(p.SocialAccounts),
                Birthday = p.Birthday,
                Birthplace = p.Birthplace,
                Bio = p.Bio,
                AvatarAsset = avatar,
                PhotoAssets = photos,
            });
        }
        var categoryRecords = store.GetAllNamedEntities(LibraryStore.EntityCategory);
        var seriesRecords = store.GetAllNamedEntities(LibraryStore.EntitySeries);
        var publisherRecords = store.GetAllNamedEntities(LibraryStore.EntityPublisher);
        var categoryNameById = categoryRecords.ToDictionary(c => c.Id, c => c.Name);
        var segmentMatches = new List<BackupSegmentMatch>();
        foreach (var e in entries)
        {
            foreach (var m in e.SegmentMatches)
            {
                if (!keyById.TryGetValue(m.RelatedEntryId, out var toKey)) continue;
                segmentMatches.Add(new BackupSegmentMatch
                {
                    FromEntryKey = keyById[e.Id],
                    ToEntryKey = toKey,
                    FromStart = m.FromStart,
                    FromEnd = m.FromEnd,
                    ToStart = m.ToStart,
                    ToEnd = m.ToEnd,
                    MatchKind = m.MatchKind,
                    Confidence = m.Confidence,
                    Note = m.Note,
                });
            }
        }
        var library = new BackupLibrary
        {
            SchemaVersion = BackupManifest.SupportedSchemaVersion,
            Entries = libEntries,
            People = people,
            Categories = categoryRecords.Select(c => c.Name).ToList(),
            CategoryDetails = categoryRecords.Select(c => new BackupNamedEntity
            {
                Name = c.Name,
                Description = c.Description,
                Slug = c.Slug,
                Aliases = new List<string>(c.Aliases),
                MergedIntoName = c.MergedIntoId is long mid && categoryNameById.TryGetValue(mid, out var mname) ? mname : "",
            }).ToList(),
            Series = seriesRecords.Select(c => new BackupNamedEntity { Name = c.Name, Description = c.Description, Slug = c.Slug, Aliases = new List<string>(c.Aliases) }).ToList(),
            Publishers = publisherRecords.Select(c => new BackupNamedEntity { Name = c.Name, Description = c.Description, Slug = c.Slug, Aliases = new List<string>(c.Aliases) }).ToList(),
            SegmentMatches = segmentMatches,
            SocialPlatforms = new List<SocialPlatformRecord>(store.GetAllSocialPlatforms()),
        };
        EnsurePortable(library);
        var assetList = assetNames.OrderBy(a => a, StringComparer.Ordinal).ToList();
        var manifest = new BackupManifest
        {
            Format = "ClipVault.mblib",
            SchemaVersion = BackupManifest.SupportedSchemaVersion,
            AppVersion = AppVersion,
            ExportedAt = exportedAt,
            EntryCount = libEntries.Count,
            PeopleCount = people.Count,
            CategoryCount = library.Categories.Count,
            AssetCount = assetList.Count,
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
                WriteJsonEntry(zip, ManifestEntryName, manifest, JsonContext.BackupManifest);
                WriteJsonEntry(zip, LibraryEntryName, library, JsonContext.BackupLibrary);
                foreach (string asset in assetList)
                {
                    var entry = zip.CreateEntry(AssetsFolder + asset, CompressionLevel.Optimal);
                    using var input = File.OpenRead(assets.PathOf(asset));
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            }
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                /* ignore */
            }
            throw;
        }
        return new BackupExportResult
        {
            FilePath = outputPath,
            EntryCount = libEntries.Count,
            AssetCount = assetList.Count,
            SizeBytes = new FileInfo(outputPath).Length,
            ExportedAt = exportedAt,
        };
    }

    private static void WriteJsonEntry<T>(ZipArchive zip, string name, T value, JsonTypeInfo<T> typeInfo)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        JsonSerializer.Serialize(stream, value, typeInfo);
    }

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
            var assetEntries = new List<string>();
            var extra = new List<string>();
            foreach (var e in zip.Entries)
            {
                if (string.Equals(e.FullName, ManifestEntryName, StringComparison.Ordinal)
                    || string.Equals(e.FullName, LibraryEntryName, StringComparison.Ordinal))
                    continue;
                if (e.FullName.StartsWith(AssetsFolder, StringComparison.Ordinal)
                    && AssetStore.IsValidAssetName(e.FullName[AssetsFolder.Length..]))
                {
                    assetEntries.Add(e.FullName[AssetsFolder.Length..]);
                    continue;
                }
                extra.Add(e.FullName);
            }
            if (extra.Count > 0)
                throw new InvalidDataException("备份包包含数据以外的文件，可能夹带本地缓存，拒绝导入：" + string.Join("、", extra));
            var manifest = ReadJsonEntry(zip, ManifestEntryName, JsonContext.BackupManifest) ?? throw new InvalidDataException("备份包缺少 manifest.json 或内容为空");
            if (manifest.SchemaVersion <= 0) throw new InvalidDataException("备份包 manifest.json 的 schemaVersion 无效");
            if (manifest.SchemaVersion > BackupManifest.SupportedSchemaVersion)
                throw new InvalidDataException($"备份包 schema 版本 {manifest.SchemaVersion} 高于当前支持版本 {BackupManifest.SupportedSchemaVersion}，请升级 ClipVault");
            var library = ReadJsonEntry(zip, LibraryEntryName, JsonContext.BackupLibrary) ?? throw new InvalidDataException("备份包缺少 library.json 或内容为空");
            if (library.SchemaVersion > BackupManifest.SupportedSchemaVersion)
                throw new InvalidDataException($"备份包 library.json schema 版本 {library.SchemaVersion} 高于当前支持版本 {BackupManifest.SupportedSchemaVersion}");
            (library.Entries, library.People, library.Categories) = (library.Entries ?? [], library.People ?? [], library.Categories ?? []);
            (library.CategoryDetails, library.Series, library.Publishers) = (library.CategoryDetails ?? [], library.Series ?? [], library.Publishers ?? []);
            (library.SegmentMatches, library.SocialPlatforms) = (library.SegmentMatches ?? [], library.SocialPlatforms ?? []);
            foreach (var e in library.Entries)
                (e.Actors, e.Directors, e.Categories, e.Images) = (e.Actors ?? [], e.Directors ?? [], e.Categories ?? [], e.Images ?? []);
            foreach (var p in library.People)
            {
                (p.Roles, p.FormerNames, p.PhotoAssets) = (p.Roles ?? [], p.FormerNames ?? [], p.PhotoAssets ?? []);
                (p.NameUsages, p.SocialAccounts) = (p.NameUsages ?? [], p.SocialAccounts ?? []);
                if (p.Roles.Count == 0 && p.Role.Length > 0) p.Roles.Add(p.Role);
                if (p.Role.Length == 0 && p.Roles.Count > 0) p.Role = p.Roles[0];
            }
            foreach (var c in library.CategoryDetails.Concat(library.Series).Concat(library.Publishers))
                c.Aliases ??= [];
            if (manifest.EntryCount != library.Entries.Count)
                throw new InvalidDataException($"备份包清单不一致：manifest 记录 {manifest.EntryCount} 条，library.json 含 {library.Entries.Count} 条");
            if (manifest.PeopleCount != library.People.Count || manifest.CategoryCount != library.Categories.Count)
                throw new InvalidDataException(
                    $"备份包清单不一致：manifest 记录人员 {manifest.PeopleCount} / 类别 {manifest.CategoryCount}，" +
                    $"library.json 含 {library.People.Count} / {library.Categories.Count}");
            if (manifest.AssetCount != assetEntries.Count)
                throw new InvalidDataException($"备份包清单不一致：manifest 记录图片 {manifest.AssetCount} 张，归档含 {assetEntries.Count} 张");
            EnsurePortable(library);
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in library.Entries)
                foreach (string asset in e.Images) referenced.Add(asset);
            foreach (var p in library.People)
            {
                if (p.AvatarAsset.Length > 0) referenced.Add(p.AvatarAsset);
                foreach (string asset in p.PhotoAssets) referenced.Add(asset);
            }
            var present = new HashSet<string>(assetEntries, StringComparer.Ordinal);
            if (!referenced.SetEquals(present))
                throw new InvalidDataException("备份包图片资产与条目/人员引用不一致，拒绝导入");
            return new BackupArchive { Manifest = manifest, Library = library };
        }
    }

    private static T? ReadJsonEntry<T>(ZipArchive zip, string name, JsonTypeInfo<T> typeInfo)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"备份包缺少 {name}");
        try
        {
            using var stream = entry.Open();
            return JsonSerializer.Deserialize(stream, typeInfo);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{name} 无法解析：{ex.Message}", ex);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"读取 {name} 失败：{ex.Message}", ex);
        }
    }

    public static BackupImportSummary Import(LibraryStore store, string archivePath, AssetStore assets, ImportMode mode = ImportMode.Merge)
    {
        var archive = ReadArchive(archivePath);
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in archive.Library.Entries)
            foreach (string asset in e.Images ?? []) referenced.Add(asset);
        foreach (var p in archive.Library.People)
        {
            if (p.AvatarAsset.Length > 0) referenced.Add(p.AvatarAsset);
            foreach (string asset in p.PhotoAssets) referenced.Add(asset);
        }
        int importedAssets = assets.ImportFromArchive(archivePath, AssetsFolder, referenced);
        var entries = archive.Library.Entries.Select(ToLibraryEntry).ToList();
        var people = new List<PersonImportRecord>();
        foreach (var p in archive.Library.People)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) continue;
            people.Add(new PersonImportRecord
            {
                Roles = new List<string>(p.Roles),
                Person = new PersonRecord
                {
                    Name = p.Name,
                    RealName = p.RealName,
                    FormerNames = new List<string>(p.FormerNames),
                    NameUsages = new List<PersonNameUsage>(p.NameUsages),
                    SocialAccounts = new List<PersonSocialAccount>(p.SocialAccounts),
                    Birthday = p.Birthday,
                    Birthplace = p.Birthplace,
                    Bio = p.Bio,
                    AvatarAsset = p.AvatarAsset,
                    Photos = new List<string>(p.PhotoAssets),
                },
            });
        }
        var series = archive.Library.Series.Select(s => new NamedEntityImportRecord { Name = s.Name, Description = s.Description }).ToList();
        var publishers = archive.Library.Publishers.Select(s => new NamedEntityImportRecord { Name = s.Name, Description = s.Description }).ToList();
        var categories = archive.Library.CategoryDetails.Select(s => new NamedEntityImportRecord
        {
            Name = s.Name,
            Description = s.Description,
            Slug = s.Slug,
            Aliases = new List<string>(s.Aliases),
            MergedIntoName = s.MergedIntoName,
        }).ToList();
        var contentGroups = archive.Library.Entries
            .Where(e => !string.IsNullOrWhiteSpace(e.ContentGroupKey))
            .GroupBy(e => e.ContentGroupKey)
            .Select(g => new ContentGroupImportRecord
            {
                Key = g.Key,
                EntryKeys = g.Select(e => string.IsNullOrWhiteSpace(e.EntryKey)
                    ? (!string.IsNullOrWhiteSpace(e.Code) ? e.Code : e.Fingerprint)
                    : e.EntryKey).Where(k => k.Length > 0).Distinct().ToList(),
            }).ToList();
        var segmentMatches = archive.Library.SegmentMatches.Select(m => new SegmentMatchImportRecord
        {
            FromEntryKey = m.FromEntryKey,
            ToEntryKey = m.ToEntryKey,
            FromStart = m.FromStart,
            FromEnd = m.FromEnd,
            ToStart = m.ToStart,
            ToEnd = m.ToEnd,
            MatchKind = m.MatchKind,
            Confidence = m.Confidence,
            Note = m.Note,
        }).ToList();
        var apply = store.ApplyImport(entries, mode == ImportMode.Replace, people, series, publishers, categories,
            contentGroups, segmentMatches, archive.Library.SocialPlatforms);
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
            ImportedAssets = importedAssets,
        };
    }

    private static LibraryEntry ToLibraryEntry(BackupEntry b) => new()
    {
        Code = b.Code ?? "",
        Title = b.Title ?? "",
        TitleZh = b.TitleZh ?? "",
        Rating = b.Rating is int rating && rating >= 0 && rating <= 10 ? rating : null,
        SeriesName = b.Series ?? "",
        PublisherName = b.Publisher ?? "",
        ReleaseDate = b.ReleaseDate ?? "",
        Magnet = b.Magnet ?? "",
        SubtitleMode = b.SubtitleMode ?? LibraryStore.SubtitleModeAuto,
        SubtitleAutoDetected = b.SubtitleAutoDetected,
        Watched = b.Watched,
        LastWatchedAt = b.LastWatchedAt ?? "",
        WatchCount = b.WatchCount,
        Favorite = b.Favorite,
        Notes = b.Notes ?? "",
        Content = b.Content ?? "",
        WatchProgressSeconds = b.WatchProgressSeconds,
        LastEditedAt = b.LastEditedAt ?? "",
        AudioLanguage = b.AudioLanguage ?? "",
        SubtitleLanguages = b.SubtitleLanguages ?? "",
        PathHistory = (b.PathHistory ?? new List<string>()).ToList(),
        ImportKey = string.IsNullOrWhiteSpace(b.EntryKey)
            ? (!string.IsNullOrWhiteSpace(b.Code) ? b.Code : b.Fingerprint ?? "")
            : b.EntryKey,
        Images = (b.Images ?? new List<string>()).ToList(),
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
