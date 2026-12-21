using ClipVault.Config;

namespace ClipVault.Tests;

/// <summary>设置即时生效分类表：DiffImmediate 逐项比较 16 个即时字段，其余字段变化不产生清单（ADR-0009）。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class ImmediateSettingsPatchTests
{
    private static AppConfig Base() => new();

    [TestMethod]
    public void SameSnapshotProducesEmptyPatch()
    {
        var patch = SettingsModule.DiffImmediate(Base(), Base().Clone());
        Assert.IsTrue(patch.IsEmpty);
        Assert.IsFalse(patch.ThemeMode);
        Assert.IsFalse(patch.KeyframeCacheTtlDays);
    }

    [TestMethod]
    public void AllImmediateFieldsChangedSetsEveryFlag()
    {
        var current = Base();
        current.ThemeMode = "light";
        current.WaveformHeight = 64;
        current.ShowKeyframeDensity = false;
        current.WheelSensitivity = 75;
        current.WheelInvert = true;
        current.WheelZoomModifierKey = "alt";
        current.WheelFrameModifierKey = "shift";
        current.WheelKeyframeModifierKey = "ctrl";
        current.SegmentModifierKey = "shift";
        current.ShowThumbnails = false;
        current.ShowWaveform = false;
        current.TimecodeDisplay = "frames";
        current.VideoScaling = "fill";
        current.HardwareDecode = false;
        current.KeyframeCacheCapacity = 500;
        current.KeyframeCacheTtlDays = 30;

        var patch = SettingsModule.DiffImmediate(Base(), current);
        Assert.IsFalse(patch.IsEmpty);
        Assert.IsTrue(patch.ThemeMode);
        Assert.IsTrue(patch.WaveformHeight);
        Assert.IsTrue(patch.ShowKeyframeDensity);
        Assert.IsTrue(patch.WheelSensitivity);
        Assert.IsTrue(patch.WheelInvert);
        Assert.IsTrue(patch.WheelZoomModifierKey);
        Assert.IsTrue(patch.WheelFrameModifierKey);
        Assert.IsTrue(patch.WheelKeyframeModifierKey);
        Assert.IsTrue(patch.SegmentModifierKey);
        Assert.IsTrue(patch.ShowThumbnails);
        Assert.IsTrue(patch.ShowWaveform);
        Assert.IsTrue(patch.TimecodeDisplay);
        Assert.IsTrue(patch.VideoScaling);
        Assert.IsTrue(patch.HardwareDecode);
        Assert.IsTrue(patch.KeyframeCacheCapacity);
        Assert.IsTrue(patch.KeyframeCacheTtlDays);
    }

    [TestMethod]
    public void SingleImmediateFieldChangeSetsOnlyItsFlag()
    {
        var cases = new (Action<AppConfig> Change, Func<ImmediateSettingsPatch, bool> Flag)[]
        {
            (c => c.ThemeMode = "light", p => p.ThemeMode),
            (c => c.VideoScaling = "fill", p => p.VideoScaling),
            (c => c.HardwareDecode = false, p => p.HardwareDecode),
            (c => c.ShowThumbnails = false, p => p.ShowThumbnails),
            (c => c.ShowWaveform = false, p => p.ShowWaveform),
            (c => c.ShowKeyframeDensity = false, p => p.ShowKeyframeDensity),
            (c => c.WaveformHeight = 64, p => p.WaveformHeight),
            (c => c.WheelSensitivity = 75, p => p.WheelSensitivity),
            (c => c.WheelInvert = true, p => p.WheelInvert),
            (c => c.WheelZoomModifierKey = "alt", p => p.WheelZoomModifierKey),
            (c => c.WheelFrameModifierKey = "shift", p => p.WheelFrameModifierKey),
            (c => c.WheelKeyframeModifierKey = "ctrl", p => p.WheelKeyframeModifierKey),
            (c => c.SegmentModifierKey = "shift", p => p.SegmentModifierKey),
            (c => c.TimecodeDisplay = "frames", p => p.TimecodeDisplay),
            (c => c.KeyframeCacheCapacity = 500, p => p.KeyframeCacheCapacity),
            (c => c.KeyframeCacheTtlDays = 30, p => p.KeyframeCacheTtlDays),
        };
        foreach (var (change, flag) in cases)
        {
            var current = Base();
            change(current);
            var patch = SettingsModule.DiffImmediate(Base(), current);
            Assert.IsFalse(patch.IsEmpty, "变更后不应为空清单");
            Assert.IsTrue(flag(patch), "变更字段应置位");
            Assert.AreEqual(1, CountFlags(patch), "仅变更字段应置位");
        }
    }

    [TestMethod]
    public void NextStartFieldsAndVolumeProduceEmptyPatch()
    {
        var current = Base();
        current.FfmpegPath = @"D:\ffmpeg\ffmpeg.exe";
        current.FfprobePath = @"D:\ffmpeg\ffprobe.exe";
        current.LibmpvPath = @"D:\libmpv\mpv.dll";
        current.DefaultQuality = "720p";
        current.KeyframeWindowSeconds = 60;
        current.KeyframeThreads = 4;
        current.SeekStepSeconds = 10;
        current.ConfirmOnClose = false;
        current.AskOnOpenNewFile = false;
        current.ShowExportDialog = false;
        current.ExportContainer = "mkv";
        current.ExportCutMode = "remove";
        current.ExportOverwrite = "rename";
        current.ExportFileNameTemplate = "{name}-{count}";
        current.ExportDirectory = @"D:\exports";
        current.VolumePercent = 40;
        current.Muted = true;

        var patch = SettingsModule.DiffImmediate(Base(), current);
        Assert.IsTrue(patch.IsEmpty, "下次启动生效字段与音量/静音变化不产生即时套用清单");
    }

    private static int CountFlags(ImmediateSettingsPatch patch)
    {
        int count = 0;
        count += patch.ThemeMode ? 1 : 0;
        count += patch.WaveformHeight ? 1 : 0;
        count += patch.ShowKeyframeDensity ? 1 : 0;
        count += patch.WheelSensitivity ? 1 : 0;
        count += patch.WheelInvert ? 1 : 0;
        count += patch.WheelZoomModifierKey ? 1 : 0;
        count += patch.WheelFrameModifierKey ? 1 : 0;
        count += patch.WheelKeyframeModifierKey ? 1 : 0;
        count += patch.SegmentModifierKey ? 1 : 0;
        count += patch.ShowThumbnails ? 1 : 0;
        count += patch.ShowWaveform ? 1 : 0;
        count += patch.TimecodeDisplay ? 1 : 0;
        count += patch.VideoScaling ? 1 : 0;
        count += patch.HardwareDecode ? 1 : 0;
        count += patch.KeyframeCacheCapacity ? 1 : 0;
        count += patch.KeyframeCacheTtlDays ? 1 : 0;
        return count;
    }
}
