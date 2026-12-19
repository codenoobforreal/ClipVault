using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>导出目标解析：空输出目录回退源视频目录、显式目录优先、覆盖策略（询问/覆盖/自动改名）与目录缺失报错。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class ExportTargetTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 16, 30, 5);
    private static readonly string SourceDir = Path.Combine("C:" + Path.DirectorySeparatorChar, "videos");
    private static readonly string Source = Path.Combine(SourceDir, "clip.mp4");
    private static readonly string ExportDir = Path.Combine("D:" + Path.DirectorySeparatorChar, "exports");
    private static readonly string DefaultPath = Path.Combine(SourceDir, "clip_cut_20261219-163005.mp4");

    [TestMethod]
    public void BlankOutputDirectoryExportsNextToSourceVideo()
    {
        var options = new ExportOptions().Normalize();
        var result = ExportTarget.Resolve(Source, options, 1, Now, _ => false);
        Assert.AreEqual(SourceDir, result.Directory);
        Assert.AreEqual(DefaultPath, result.Path);
        Assert.IsFalse(result.NeedsOverwriteConfirm);
    }

    [TestMethod]
    public void ExplicitDirectoryTemplateAndContainerOverrideSourceDirectory()
    {
        var options = new ExportOptions
        {
            OutputDirectory = ExportDir,
            Container = "mkv",
            CutMode = "remove",
            FileNameTemplate = "{name}-{mode}-{count}",
        }.Normalize();
        var result = ExportTarget.Resolve(Source, options, 2, Now, _ => false);
        Assert.AreEqual(ExportDir, result.Directory);
        Assert.AreEqual(Path.Combine(ExportDir, "clip-removed-2.mkv"), result.Path);
        Assert.IsFalse(result.NeedsOverwriteConfirm);
    }

    [TestMethod]
    public void ExistingFileHonorsOverwritePolicy()
    {
        string firstRenamed = Path.Combine(SourceDir, "clip_cut_20261219-163005_1.mp4");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DefaultPath, firstRenamed };
        bool Exists(string path) => existing.Contains(path);
        var ask = ExportTarget.Resolve(Source, new ExportOptions { Overwrite = "ask" }.Normalize(), 1, Now, Exists);
        Assert.AreEqual((DefaultPath, true), (ask.Path, ask.NeedsOverwriteConfirm));
        var overwrite = ExportTarget.Resolve(Source, new ExportOptions { Overwrite = "overwrite" }.Normalize(), 1, Now, Exists);
        Assert.AreEqual((DefaultPath, false), (overwrite.Path, overwrite.NeedsOverwriteConfirm));
        var rename = ExportTarget.Resolve(Source, new ExportOptions { Overwrite = "rename" }.Normalize(), 1, Now, Exists);
        Assert.AreEqual((Path.Combine(SourceDir, "clip_cut_20261219-163005_2.mp4"), false), (rename.Path, rename.NeedsOverwriteConfirm));
    }

    [TestMethod]
    public void UnresolvableDirectoryWithoutSourceIsRejected()
    {
        var options = new ExportOptions().Normalize();
        var ex = Assert.Throws<InvalidOperationException>(() => ExportTarget.Resolve("", options, 1, Now, _ => false));
        StringAssert.Contains(ex.Message, "导出目录");
    }
}
