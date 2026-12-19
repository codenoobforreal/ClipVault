using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>无损导出选项、命名模板与剔除模式补集规划。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class ExportOptionsTests
{
    [TestMethod]
    public void OptionsNormalizeFallsBackAndMapsContainers()
    {
        var opts = new ExportOptions
        {
            Container = "avi",
            CutMode = "bad",
            Overwrite = "bad",
            FileNameTemplate = "  ",
            OutputDirectory = "  D:\\exports  ",
        }.Normalize();
        Assert.AreEqual(("mp4", "keep", "ask"), (opts.Container, opts.CutMode, opts.Overwrite));
        Assert.AreEqual(AppConfigDefaults.Template, opts.FileNameTemplate);
        Assert.AreEqual(@"D:\exports", opts.OutputDirectory);
        Assert.AreEqual((".mp4", "mp4"), (opts.Extension, opts.MuxerName));
        Assert.AreEqual((".mov", "mov"), (new ExportOptions { Container = "mov" }.Extension, new ExportOptions { Container = "mov" }.MuxerName));
        Assert.AreEqual((".mkv", "matroska"), (new ExportOptions { Container = "mkv" }.Extension, new ExportOptions { Container = "mkv" }.MuxerName));
        Assert.AreEqual((".ts", "mpegts"), (new ExportOptions { Container = "ts" }.Extension, new ExportOptions { Container = "ts" }.MuxerName));
    }

    [TestMethod]
    public void NamingTemplateReplacesTokensAndSanitizes()
    {
        var now = new DateTime(2026, 12, 19, 16, 30, 5);
        Assert.AreEqual("movie_cut_20261219-163005", ExportNaming.SuggestBaseName("{name}_{mode}_{timestamp}", @"C:\v\movie.mp4", "keep", 1, now));
        Assert.AreEqual("movie_merged_2", ExportNaming.SuggestBaseName("{name}_{mode}_{count}", "/v/movie.mkv", "keep", 2, now));
        Assert.AreEqual("movie_removed_20261219-163005", ExportNaming.SuggestBaseName("", @"C://v//movie.mp4", "remove", 3, now));
        Assert.AreEqual("a_b_c", ExportNaming.SuggestBaseName("a:b|c", @"C:\v\movie.mp4", "keep", 1, now));
        Assert.AreEqual("movie_cut", ExportNaming.SuggestBaseName("...", @"C:\v\movie.mp4", "keep", 1, now));
    }

    [TestMethod]
    public void KeepModePreservesOrderAndRenumbers()
    {
        ClipSegment[] selected =
        [
            new ClipSegment { SourcePath = "a.mp4", StartSeconds = 8, EndSeconds = 10, GenerationIndex = 5, Index = 9 },
            new ClipSegment { SourcePath = "a.mp4", StartSeconds = 2, EndSeconds = 4, GenerationIndex = 2, Index = 7 },
        ];
        var result = ExportPlanner.BuildEffectiveSegments(selected, 12, "keep");
        Assert.AreEqual(2, result.Count);
        Assert.AreEqual((8.0, 10.0, 1, 5), (result[0].StartSeconds, result[0].EndSeconds, result[0].Index, result[0].GenerationIndex));
        Assert.AreEqual((2.0, 4.0, 2, 2), (result[1].StartSeconds, result[1].EndSeconds, result[1].Index, result[1].GenerationIndex));
    }

    [TestMethod]
    public void RemoveModeBuildsMergedComplementWithinDuration()
    {
        ClipSegment[] selected =
        [
            new ClipSegment { SourcePath = "a.mp4", StartSeconds = 8, EndSeconds = 58 },
            new ClipSegment { SourcePath = "a.mp4", StartSeconds = 2, EndSeconds = 6 },
            new ClipSegment { SourcePath = "a.mp4", StartSeconds = 5, EndSeconds = 7 },
        ];
        var result = ExportPlanner.BuildEffectiveSegments(selected, 60, "remove");
        Assert.AreEqual(3, result.Count);
        Assert.AreEqual((0.0, 2.0), (result[0].StartSeconds, result[0].EndSeconds));
        Assert.AreEqual((7.0, 8.0), (result[1].StartSeconds, result[1].EndSeconds));
        Assert.AreEqual((58.0, 60.0), (result[2].StartSeconds, result[2].EndSeconds));
        Assert.AreEqual((1, 2, 3), (result[0].Index, result[1].Index, result[2].Index));
        var full = ExportPlanner.BuildEffectiveSegments([new ClipSegment { SourcePath = "a.mp4", StartSeconds = 0, EndSeconds = 60 }], 60, "remove");
        Assert.AreEqual(0, full.Count);
        var none = ExportPlanner.BuildEffectiveSegments(Array.Empty<ClipSegment>(), 60, "remove");
        Assert.AreEqual(0, none.Count);
    }

    [TestMethod]
    public void ConfigMappingRoundTripsExportOptions()
    {
        var cfg = new ClipVault.Config.AppConfig
        {
            ExportContainer = "ts",
            ExportCutMode = "remove",
            ExportKeepAudio = false,
            ExportKeepSubtitles = true,
            ExportFastStart = false,
            ExportKeepMetadata = true,
            ExportKeepChapters = true,
            ExportOverwrite = "rename",
            ExportFileNameTemplate = "{name}",
            ExportDirectory = @"E:\out",
            ExportRevealAfter = true,
            ExportAutoIngest = false,
        };
        var opts = ExportOptions.FromConfig(cfg);
        Assert.AreEqual(("ts", "remove", false, true, false, true, true, "rename", "{name}", @"E:\out", true, false),
            (opts.Container, opts.CutMode, opts.KeepAudio, opts.KeepSubtitles, opts.FastStart, opts.KeepMetadata, opts.KeepChapters,
                opts.Overwrite, opts.FileNameTemplate, opts.OutputDirectory, opts.RevealAfter, opts.AutoIngest));
        var target = new ClipVault.Config.AppConfig();
        opts.ApplyToConfig(target);
        Assert.AreEqual(("ts", "remove", false, true, false, true, true, "rename", "{name}", @"E:\out", true, false),
            (target.ExportContainer, target.ExportCutMode, target.ExportKeepAudio, target.ExportKeepSubtitles, target.ExportFastStart,
                target.ExportKeepMetadata, target.ExportKeepChapters, target.ExportOverwrite, target.ExportFileNameTemplate,
                target.ExportDirectory, target.ExportRevealAfter, target.ExportAutoIngest));
    }

    private static class AppConfigDefaults
    {
        public const string Template = ClipVault.Config.AppConfig.DefaultExportFileNameTemplate;
    }
}
