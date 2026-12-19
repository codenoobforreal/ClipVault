using System.IO.Compression;
using System.Text;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>常跑备份核心：旧包兼容、坏包校验、合并去重/元数据并集与清空重建（不依赖 ffprobe）。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class BackupServiceTests
{
    private static readonly string[] ExpectedMergedAActors = ["本地演员", "演员甲", "演员乙"];
    private static readonly string[] ExpectedMergedACategories = ["本地类别", "测试", "备份"];
    private static readonly string[] ExpectedMergedBActors = ["本地演员B", "演员乙"];
    private static readonly string[] ExpectedMergedBCategories = ["本地类别B", "备份", "1080p"];

    [TestMethod]
    public void LegacyArchiveWithoutNewFieldsReadsDefaultsAndImportsAsPending()
    {
        string archive = ArchivePath("legacy.mblib");
        string manifest = """
            {"format":"ClipVault.mblib","schemaVersion":1,"appVersion":"0.1.0","exportedAt":"2026-01-01T00:00:00Z","entryCount":1,"peopleCount":0,"categoryCount":0}
            """;
        string library = """
            {"schemaVersion":1,"entries":[{"code":"LEGACY-1","title":"旧条目","filePath":"","fileStatus":"missing"}],"people":[],"categories":[]}
            """;
        WriteZip(archive, manifest, library);

        var parsed = BackupService.ReadArchive(archive);
        var legacy = parsed.Library.Entries.Single();
        Assert.AreEqual("", legacy.OriginalFileName);
        Assert.AreEqual(0L, legacy.PlaceholderNo);
        Assert.IsFalse(legacy.TitleIsPlaceholder);

        var store = TestPaths.NewStore("backup-legacy");
        var import = BackupService.Import(store, archive, ImportMode.Replace);
        Assert.AreEqual(1, import.Created);
        var restored = store.GetAll().Single();
        Assert.AreEqual("LEGACY-1", restored.Code);
        Assert.AreEqual("旧条目", restored.Title);
        Assert.AreEqual(LibraryStore.StatusPending, restored.FileStatus);
    }

    [TestMethod]
    public void ReadArchiveRejectsMalformedPackages()
    {
        string validManifest = """
            {"format":"ClipVault.mblib","schemaVersion":1,"appVersion":"0.1.0","exportedAt":"2026-01-01T00:00:00Z","entryCount":0,"peopleCount":0,"categoryCount":0}
            """;
        string validLibrary = """{"schemaVersion":1,"entries":[],"people":[],"categories":[]}""";

        string missingLibrary = ArchivePath("missing-library.mblib");
        WriteZip(missingLibrary, validManifest, null);
        AssertReadError(missingLibrary, "缺少 library.json");

        string higherSchema = ArchivePath("higher-schema.mblib");
        WriteZip(higherSchema,
            validManifest.Replace("\"schemaVersion\":1", "\"schemaVersion\":2", StringComparison.Ordinal),
            validLibrary);
        AssertReadError(higherSchema, "高于当前支持版本");

        string countMismatch = ArchivePath("count-mismatch.mblib");
        WriteZip(countMismatch,
            validManifest.Replace("\"entryCount\":0", "\"entryCount\":2", StringComparison.Ordinal),
            validLibrary);
        AssertReadError(countMismatch, "清单不一致");

        string corruptManifest = ArchivePath("corrupt-manifest.mblib");
        WriteZip(corruptManifest, "{ this is not json", validLibrary);
        AssertReadError(corruptManifest, "manifest.json 无法解析");

        string notZip = ArchivePath("not-zip.mblib");
        File.WriteAllText(notZip, "not a zip archive");
        AssertReadError(notZip, "备份包损坏");
    }

    [TestMethod]
    public void ReadArchiveRejectsCacheReferencesAndExtraFiles()
    {
        string manifest = """
            {"format":"ClipVault.mblib","schemaVersion":1,"appVersion":"0.4.0","exportedAt":"2026-01-01T00:00:00Z","entryCount":1,"peopleCount":0,"categoryCount":0}
            """;
        string cacheRefLibrary = """
            {"schemaVersion":1,"entries":[{"code":"CACHE-1","title":"缓存引用","filePath":"C:/clipvault/proxies/abc_480p.mp4","fingerprint":"abc","fileStatus":"online"}],"people":[],"categories":[]}
            """;
        string cacheRef = ArchivePath("cache-ref.mblib");
        WriteZip(cacheRef, manifest, cacheRefLibrary);
        AssertReadError(cacheRef, "本地缓存文件");

        string duplicateLibrary = """
            {"schemaVersion":1,"entries":[{"code":"DUP","title":"a"},{"code":"DUP","title":"b"}],"people":[],"categories":[]}
            """;
        string duplicate = ArchivePath("duplicate-code.mblib");
        WriteZip(duplicate, manifest.Replace("\"entryCount\":1", "\"entryCount\":2", StringComparison.Ordinal), duplicateLibrary);
        AssertReadError(duplicate, "编号重复");

        string extra = ArchivePath("extra-file.mblib");
        string emptyLibrary = """{"schemaVersion":1,"entries":[],"people":[],"categories":[]}""";
        WriteZip(extra, manifest.Replace("\"entryCount\":1", "\"entryCount\":0", StringComparison.Ordinal), emptyLibrary);
        using (var zip = System.IO.Compression.ZipFile.Open(extra, System.IO.Compression.ZipArchiveMode.Update))
        {
            using var writer = new StreamWriter(zip.CreateEntry("thumbs/abc_strip.jpg").Open(), new UTF8Encoding(false));
            writer.Write("cache");
        }
        AssertReadError(extra, "数据以外的文件");
    }

    [TestMethod]
    public void MergeImportsByCodeAndFingerprintThenReplaceClearsOldLibrary()
    {
        string tempDir = TestPaths.NewDirectory("backup-merge");
        var source = TestPaths.NewStoreIn(tempDir, "source.db");

        string sourceDir = Path.Combine(tempDir, "source-media");
        Directory.CreateDirectory(sourceDir);
        var (aId, _) = IngestSynthetic(source, Path.Combine(sourceDir, "source-a.mp4"), 12000, 21, 120, 1920, 1080);
        source.UpdateMetadata(aId, "SRC-A", "源标题A",
            LibraryStore.ParseNameList("演员甲、演员乙"),
            LibraryStore.ParseNameList("导演甲"),
            LibraryStore.ParseNameList("测试、备份"));
        var (bId, bPath) = IngestSynthetic(source, Path.Combine(sourceDir, "source-b.mp4"), 24000, 22, 240, 1920, 1080);
        source.UpdateMetadata(bId, "SRC-B", "源标题B",
            LibraryStore.ParseNameList("演员乙"),
            LibraryStore.ParseNameList("导演乙"),
            LibraryStore.ParseNameList("备份、1080p"));

        string archive = Path.Combine(tempDir, "source.mblib");
        var export = BackupService.Export(source, archive);
        Assert.AreEqual(2, export.EntryCount);
        using (var zip = ZipFile.OpenRead(archive))
        {
            Assert.AreEqual(2, zip.Entries.Count);
            Assert.AreEqual(2, zip.Entries.Count, "备份包只允许 manifest.json 与 library.json，不得夹带缓存文件");
            Assert.IsTrue(zip.Entries.Any(e => e.FullName == "manifest.json"));
            Assert.IsTrue(zip.Entries.Any(e => e.FullName == "library.json"));
        }

        var local = TestPaths.NewStoreIn(tempDir, "local.db");
        var localA = local.CreateManual("SRC-A", "本地标题A",
            LibraryStore.ParseNameList("本地演员、演员甲"), [], LibraryStore.ParseNameList("本地类别"));

        string localDir = Path.Combine(tempDir, "local-media");
        Directory.CreateDirectory(localDir);
        string localBPath = Path.Combine(localDir, "local-b.mp4");
        File.Copy(bPath, localBPath);
        var localBInfo = SelfTestSupport.FakeMediaInfo(240, 1920, 1080, "h264", "Main", "yuv420p", "", 0, 0, 4_000_000);
        localBInfo.Size = 24000;
        var localB = local.Ingest(localBPath, localBInfo, Fingerprint.ComputeQuick(localBPath));
        local.UpdateMetadata(localB.EntryId, "", "",
            LibraryStore.ParseNameList("本地演员B"), [], LibraryStore.ParseNameList("本地类别B"));
        var keeper = local.CreateManual("KEEP-1", "保留条目", [], [], []);

        var merge = BackupService.Import(local, archive, ImportMode.Merge);
        Assert.AreEqual(0, merge.Created);
        Assert.AreEqual(2, merge.Merged);
        var mergedA = local.GetById(localA.Id)!;
        Assert.AreEqual("本地标题A", mergedA.Title);
        Assert.AreEqual("SRC-A", mergedA.Code);
        CollectionAssert.AreEqual(ExpectedMergedAActors, mergedA.Actors);
        CollectionAssert.AreEqual(ExpectedMergedACategories, mergedA.Categories);

        var mergedB = local.GetById(localB.EntryId)!;
        Assert.AreEqual("SRC-B", mergedB.Code);
        Assert.AreEqual("源标题B", mergedB.Title);
        CollectionAssert.AreEqual(ExpectedMergedBActors, mergedB.Actors);
        CollectionAssert.AreEqual(ExpectedMergedBCategories, mergedB.Categories);
        Assert.AreEqual("保留条目", local.GetById(keeper.Id)!.Title);

        var replace = BackupService.Import(local, archive, ImportMode.Replace);
        Assert.AreEqual(3, replace.ReplacedCleared);
        Assert.AreEqual(2, replace.Created);
        Assert.AreEqual(2, local.CountEntries());
        Assert.AreEqual(0, local.Search(new EntryQuery { Keyword = "保留条目" }).TotalCount);
        Assert.AreEqual(0, SelfTestSupport.Scalar(local.DbPath, "SELECT COUNT(*) FROM people WHERE name LIKE '本地%'"));
    }

    private static (long EntryId, string Path) IngestSynthetic(
        LibraryStore store, string path, int size, int seed, double duration, int width, int height)
    {
        File.WriteAllBytes(path, SelfTestSupport.MakeBytes(size, seed));
        var info = SelfTestSupport.FakeMediaInfo(duration, width, height, "h264", "Main", "yuv420p", "", 0, 0, 4_000_000);
        info.Size = size;
        var ingest = store.Ingest(path, info, Fingerprint.ComputeQuick(path));
        return (ingest.EntryId, path);
    }

    private static void AssertReadError(string path, string expectedFragment)
    {
        string message = "";
        try
        {
            BackupService.ReadArchive(path);
        }
        catch (InvalidDataException ex)
        {
            message = ex.Message;
        }
        StringAssert.Contains(message, expectedFragment);
    }

    private static void WriteZip(string path, string? manifest, string? library)
    {
        if (File.Exists(path)) File.Delete(path);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        if (manifest != null)
        {
            using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open(), new UTF8Encoding(false));
            writer.Write(manifest);
        }
        if (library != null)
        {
            using var writer = new StreamWriter(zip.CreateEntry("library.json").Open(), new UTF8Encoding(false));
            writer.Write(library);
        }
    }

    private static string ArchivePath(string name)
        => Path.Combine(TestPaths.NewDirectory("archive"), name);
}
