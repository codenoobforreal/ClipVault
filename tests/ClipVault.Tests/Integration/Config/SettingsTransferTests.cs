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
        var module = new SettingsModule(Path.Combine(dir, "config.json"));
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
        Assert.IsTrue(SettingsModule.TryExportDraft(cfg, path, out string exportError), exportError);
        string json = File.ReadAllText(path);
        StringAssert.Contains(json, "\"schemaVersion\": 1");
        StringAssert.Contains(json, "\"themeMode\": \"light\"");
        Assert.IsTrue(SettingsModule.TryImportDraft(path, out AppConfig? imported, out string importError), importError);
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
        Assert.IsFalse(SettingsModule.TryImportDraft(path, out AppConfig? imported, out string error));
        Assert.IsNull(imported);
        StringAssert.Contains(error, "schemaVersion");
        var loaded = new SettingsModule(path).Current;
        Assert.AreEqual(AppConfig.DefaultThemeMode, loaded.ThemeMode);
    });

    [TestMethod]
    public void ImportRejectsMissingEmptyAndCorruptFiles() => TestPaths.WithDir("settings-bad", dir =>
    {
        string missing = Path.Combine(dir, "missing.json");
        Assert.IsFalse(SettingsModule.TryImportDraft(missing, out _, out string missingError));
        StringAssert.Contains(missingError, "不存在");
        string empty = Path.Combine(dir, "empty.json");
        File.WriteAllText(empty, "   ");
        Assert.IsFalse(SettingsModule.TryImportDraft(empty, out _, out string emptyError));
        StringAssert.Contains(emptyError, "为空");
        string corrupt = Path.Combine(dir, "corrupt.json");
        File.WriteAllText(corrupt, "{ not json");
        Assert.IsFalse(SettingsModule.TryImportDraft(corrupt, out _, out string corruptError));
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
        Assert.IsTrue(SettingsModule.TryImportDraft(path, out AppConfig? imported, out string error), error);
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

    [TestMethod]
    public void SettingsModuleOwnsWritesPreservesLiveVolumeAndRaisesChangedSnapshots()
    {
        TestPaths.WithDir("settings-module", dir =>
        {
            string path = Path.Combine(dir, "config.json");
            var module = new SettingsModule(path);
            var changes = new List<(AppConfig Previous, AppConfig Current)>();
            module.Changed += (previous, current) => changes.Add((previous, current));

            Assert.IsTrue(module.SetPlaybackVolume(40, true));
            Assert.AreEqual((40, true), (module.Current.VolumePercent, module.Current.Muted));

            var draft = module.CreateDraft();
            draft.SeekStepSeconds = 15;
            draft.VolumePercent = 99;
            draft.Muted = false;
            Assert.IsTrue(module.Commit(draft));
            Assert.AreEqual((15, 40, true), (module.Current.SeekStepSeconds, module.Current.VolumePercent, module.Current.Muted));
            Assert.AreEqual(2, changes.Count);
            Assert.AreEqual(AppConfig.DefaultVolumePercent, changes[0].Previous.VolumePercent);
            Assert.AreEqual(40, changes[1].Previous.VolumePercent);
            Assert.AreEqual(AppConfig.DefaultSeekStepSeconds, changes[1].Previous.SeekStepSeconds);
            Assert.AreEqual(15, changes[1].Current.SeekStepSeconds);

            var reloaded = new SettingsModule(path).Current;
            Assert.AreEqual((15, 40, true), (reloaded.SeekStepSeconds, reloaded.VolumePercent, reloaded.Muted));

            Assert.IsTrue(module.SaveEditDisplayFlags(false, false));
            var toggles = new SettingsModule(path).Current;
            Assert.AreEqual((false, false), (toggles.ShowThumbnails, toggles.ShowWaveform));

            var options = module.CurrentExportOptions;
            options.Container = "mkv";
            options.AutoIngest = false;
            Assert.IsTrue(module.SaveExportDefaults(options, skipDialog: true));
            var saved = new SettingsModule(path).Current;
            Assert.AreEqual(("mkv", false, false), (saved.ExportContainer, saved.ExportAutoIngest, saved.ShowExportDialog));

            string fileAsDir = Path.Combine(dir, "not-a-dir");
            File.WriteAllText(fileAsDir, "x");
            var failing = new SettingsModule(Path.Combine(fileAsDir, "config.json"));
            int failChanges = 0;
            failing.Changed += (_, _) => failChanges++;
            Assert.IsFalse(failing.SetPlaybackVolume(30, false));
            Assert.AreEqual(30, failing.Current.VolumePercent);
            Assert.AreEqual(1, failChanges);
        });
    }
}
