using ClipVault.Config;

namespace ClipVault.Tests;

/// <summary>设置导出/导入：schemaVersion 校验、字段往返、未知字段忽略、越界收敛与损坏拒绝。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class SettingsTransferTests
{
    [TestMethod]
    public void ExportThenImportRoundTripsAllNewFieldsAndSchemaVersion() => TestPaths.WithDir("settings-transfer", dir =>
    {
        string path = Path.Combine(dir, "clipvault-settings.json");
        var cfg = new AppConfig
        {
            ThemeMode = "light",
            VideoScaling = "fill",
            TimecodeDisplay = "frames",
            WaveformHeight = 64,
            ShowKeyframeDensity = false,
            HardwareDecode = false,
            ConfirmOnClose = false,
            AskOnOpenNewFile = false,
            ShowExportDialog = false,
            SegmentModifierKey = "alt",
            WheelZoomModifierKey = "shift",
            WheelFrameModifierKey = "ctrl",
            WheelKeyframeModifierKey = "alt",
            WheelSensitivity = 75,
            WheelInvert = true,
            ExportContainer = "mkv",
            ExportCutMode = "remove",
            ExportKeepAudio = false,
            ExportKeepSubtitles = true,
            ExportFastStart = false,
            ExportKeepMetadata = true,
            ExportKeepChapters = true,
            ExportOverwrite = "rename",
            ExportFileNameTemplate = "{name}-{mode}-{count}",
            ExportDirectory = @"D:\exports",
            ExportRevealAfter = true,
            ExportAutoIngest = false,
        };
        Assert.IsTrue(cfg.TryExportToFile(path, out string exportError), exportError);
        string json = File.ReadAllText(path);
        StringAssert.Contains(json, "\"schemaVersion\": 1");
        StringAssert.Contains(json, "\"themeMode\": \"light\"");
        Assert.IsTrue(AppConfig.TryImportFromFile(path, out AppConfig? imported, out string importError), importError);
        Assert.IsNotNull(imported);
        Assert.AreEqual((cfg.ThemeMode, cfg.VideoScaling, cfg.TimecodeDisplay), (imported!.ThemeMode, imported.VideoScaling, imported.TimecodeDisplay));
        Assert.AreEqual((cfg.WaveformHeight, cfg.ShowKeyframeDensity, cfg.HardwareDecode), (imported.WaveformHeight, imported.ShowKeyframeDensity, imported.HardwareDecode));
        Assert.AreEqual((cfg.ConfirmOnClose, cfg.AskOnOpenNewFile, cfg.ShowExportDialog), (imported.ConfirmOnClose, imported.AskOnOpenNewFile, imported.ShowExportDialog));
        Assert.AreEqual((cfg.SegmentModifierKey, cfg.WheelZoomModifierKey, cfg.WheelFrameModifierKey, cfg.WheelKeyframeModifierKey),
            (imported.SegmentModifierKey, imported.WheelZoomModifierKey, imported.WheelFrameModifierKey, imported.WheelKeyframeModifierKey));
        Assert.AreEqual((cfg.WheelSensitivity, cfg.WheelInvert), (imported.WheelSensitivity, imported.WheelInvert));
        Assert.AreEqual((cfg.ExportContainer, cfg.ExportCutMode, cfg.ExportOverwrite), (imported.ExportContainer, imported.ExportCutMode, imported.ExportOverwrite));
        Assert.AreEqual((cfg.ExportKeepAudio, cfg.ExportKeepSubtitles, cfg.ExportFastStart, cfg.ExportKeepMetadata, cfg.ExportKeepChapters),
            (imported.ExportKeepAudio, imported.ExportKeepSubtitles, imported.ExportFastStart, imported.ExportKeepMetadata, imported.ExportKeepChapters));
        Assert.AreEqual((cfg.ExportFileNameTemplate, cfg.ExportDirectory, cfg.ExportRevealAfter, cfg.ExportAutoIngest),
            (imported.ExportFileNameTemplate, imported.ExportDirectory, imported.ExportRevealAfter, imported.ExportAutoIngest));
    });

    [TestMethod]
    public void ImportRejectsHigherSchemaVersionAndLoadIgnoringIt() => TestPaths.WithDir("settings-schema", dir =>
    {
        string path = Path.Combine(dir, "future.json");
        File.WriteAllText(path, "{\"schemaVersion\": 2, \"themeMode\": \"light\"}");
        Assert.IsFalse(AppConfig.TryImportFromFile(path, out AppConfig? imported, out string error));
        Assert.IsNull(imported);
        StringAssert.Contains(error, "schemaVersion");
        var loaded = AppConfig.LoadOrCreate(path);
        Assert.AreEqual(AppConfig.DefaultThemeMode, loaded.ThemeMode);
    });

    [TestMethod]
    public void ImportRejectsMissingEmptyAndCorruptFiles() => TestPaths.WithDir("settings-bad", dir =>
    {
        string missing = Path.Combine(dir, "missing.json");
        Assert.IsFalse(AppConfig.TryImportFromFile(missing, out _, out string missingError));
        StringAssert.Contains(missingError, "不存在");
        string empty = Path.Combine(dir, "empty.json");
        File.WriteAllText(empty, "   ");
        Assert.IsFalse(AppConfig.TryImportFromFile(empty, out _, out string emptyError));
        StringAssert.Contains(emptyError, "为空");
        string corrupt = Path.Combine(dir, "corrupt.json");
        File.WriteAllText(corrupt, "{ not json");
        Assert.IsFalse(AppConfig.TryImportFromFile(corrupt, out _, out string corruptError));
        StringAssert.Contains(corruptError, "无法读取");
    });

    [TestMethod]
    public void ImportClampsInvalidValuesToDefaultsAndBounds() => TestPaths.WithDir("settings-clamp", dir =>
    {
        string path = Path.Combine(dir, "weird.json");
        File.WriteAllText(path,
            "{\"schemaVersion\": 1, \"themeMode\": \"neon\", \"videoScaling\": \"stretch\", \"timecodeDisplay\": \"framesX\"," +
            " \"waveformHeight\": 999, \"wheelSensitivity\": -5, \"segmentModifierKey\": \"meta\"," +
            " \"exportContainer\": \"avi\", \"exportCutMode\": \"keep\", \"exportOverwrite\": \"explode\"," +
            " \"exportFileNameTemplate\": \"   \", \"unknownField\": 42}");
        Assert.IsTrue(AppConfig.TryImportFromFile(path, out AppConfig? imported, out string error), error);
        Assert.IsNotNull(imported);
        Assert.AreEqual(AppConfig.DefaultThemeMode, imported!.ThemeMode);
        Assert.AreEqual(AppConfig.DefaultVideoScaling, imported.VideoScaling);
        Assert.AreEqual(AppConfig.DefaultTimecodeDisplay, imported.TimecodeDisplay);
        Assert.AreEqual(AppConfig.MaxWaveformHeight, imported.WaveformHeight);
        Assert.AreEqual(AppConfig.MinWheelSensitivity, imported.WheelSensitivity);
        Assert.AreEqual(AppConfig.DefaultModifierKey, imported.SegmentModifierKey);
        Assert.AreEqual(AppConfig.DefaultExportContainer, imported.ExportContainer);
        Assert.AreEqual(AppConfig.DefaultExportOverwrite, imported.ExportOverwrite);
        Assert.AreEqual(AppConfig.DefaultExportFileNameTemplate, imported.ExportFileNameTemplate);
    });

    [TestMethod]
    public void CopyFromTransfersEveryFieldAndCloneIsIndependent()
    {
        var source = new AppConfig { ThemeMode = "light", ExportContainer = "mkv", WaveformHeight = 60, WheelInvert = true };
        var target = new AppConfig();
        target.CopyFrom(source);
        Assert.AreEqual(("light", "mkv", 60, true), (target.ThemeMode, target.ExportContainer, target.WaveformHeight, target.WheelInvert));
        target.ThemeMode = "dark";
        Assert.AreEqual("light", source.ThemeMode);
        Assert.AreEqual(AppConfig.CurrentSchemaVersion, new AppConfig().SchemaVersion);
    }
}
