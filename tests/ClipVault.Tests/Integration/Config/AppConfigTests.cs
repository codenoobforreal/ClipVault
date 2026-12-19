using ClipVault.Config;

namespace ClipVault.Tests;

/// <summary>config.json：缺失时落默认值、camelCase 可读、坏文件回退默认。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class AppConfigTests
{
    private static void WithConfig(string prefix, Action<string> body) =>
        TestPaths.WithDir(prefix, dir => body(Path.Combine(dir, "config.json")));

    private static AppConfig Load(string path) => new SettingsModule(path).Current;

    [TestMethod]
    public void LoadOrCreateWritesDefaultsWhenMissing() => WithConfig("cfg", path =>
    {
        var config = Load(path);
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual("source", config.DefaultQuality);
        Assert.IsNull(config.FfmpegPath);
    });

    [TestMethod]
    public void LoadOrCreateReadsCamelCaseFields() => WithConfig("cfg", path =>
    {
        File.WriteAllText(path, "{\"defaultQuality\":\"720p\",\"ffmpegPath\":\"C:/tools/ffmpeg.exe\"}");
        var config = Load(path);
        Assert.AreEqual("720p", config.DefaultQuality);
        Assert.AreEqual("C:/tools/ffmpeg.exe", config.FfmpegPath);
    });

    [TestMethod]
    [DataRow("{ this is not json")]
    [DataRow("  \r\n\t ")]
    public void LoadOrCreateFallsBackOnCorruptOrWhitespaceFile(string content) => WithConfig("cfg", path =>
    {
        File.WriteAllText(path, content);
        var config = Load(path);
        Assert.AreEqual("source", config.DefaultQuality);
        Assert.IsNull(config.FfmpegPath);
    });

    [TestMethod]
    public void LoadOrCreateAcceptsCommentsTrailingCommasAndUnknownFields() => WithConfig("cfg", path =>
    {
        File.WriteAllText(path, "{\n  // 自定义工具路径\n  \"ffmpegPath\": \"C:/tools/ffmpeg.exe\",\n  \"unknownField\": 42,\n}");
        var config = Load(path);
        Assert.AreEqual("C:/tools/ffmpeg.exe", config.FfmpegPath);
        Assert.AreEqual("source", config.DefaultQuality);
    });

    [TestMethod]
    public void DefaultsCoverKeyframeCacheAndSeekSettings()
    {
        var cfg = new AppConfig();
        Assert.AreEqual(AppConfig.DefaultKeyframeWindowSeconds, cfg.KeyframeWindowSeconds);
        Assert.AreEqual(AppConfig.DefaultKeyframeThreads, cfg.KeyframeThreads);
        Assert.AreEqual(AppConfig.DefaultKeyframeCacheCapacity, cfg.KeyframeCacheCapacity);
        Assert.AreEqual(AppConfig.DefaultKeyframeCacheTtlDays, cfg.KeyframeCacheTtlDays);
        Assert.AreEqual(AppConfig.DefaultSeekStepSeconds, cfg.SeekStepSeconds);
        Assert.AreEqual(AppConfig.DefaultVolumePercent, cfg.VolumePercent);
        Assert.IsFalse(cfg.Muted);
        Assert.IsTrue(cfg.ShowThumbnails);
        Assert.IsTrue(cfg.ShowWaveform);
        // 媒体层默认参数必须与 AppConfig（唯一来源）一致
        Assert.AreEqual(ClipVault.Media.KeyframeSession.WindowRadiusSeconds, (double)cfg.KeyframeWindowSeconds);
    }

    [TestMethod]
    public void VolumeSettingsNormalizeAndRoundTripInCamelCase() => WithConfig("cfgvol", path =>
    {
        File.WriteAllText(path, "{\"volumePercent\":150,\"muted\":true}");
        var high = Load(path);
        Assert.AreEqual(AppConfig.MaxVolumePercent, high.VolumePercent);
        Assert.IsTrue(high.Muted);
        File.WriteAllText(path, "{\"volumePercent\":-5}");
        var low = Load(path);
        Assert.AreEqual(AppConfig.MinVolumePercent, low.VolumePercent);
        Assert.IsFalse(low.Muted);
        var module = new SettingsModule(path);
        Assert.IsTrue(module.SetPlaybackVolume(55, true));
        string json = File.ReadAllText(path);
        StringAssert.Contains(json, "\"volumePercent\": 55");
        StringAssert.Contains(json, "\"muted\": true");
        var loaded = Load(path);
        Assert.AreEqual(55, loaded.VolumePercent);
        Assert.IsTrue(loaded.Muted);
        Assert.IsTrue(module.SetPlaybackVolume(999, true));
        Assert.AreEqual(AppConfig.MaxVolumePercent, module.Current.VolumePercent);
        Assert.AreEqual(AppConfig.MaxVolumePercent, Load(path).VolumePercent);
        var clone = module.Current.Clone();
        Assert.AreEqual(module.Current.VolumePercent, clone.VolumePercent);
        Assert.AreEqual(module.Current.Muted, clone.Muted);
        // 剪辑台显示开关：camelCase 往返、旧配置缺字段默认开启、Clone 复制
        Assert.IsTrue(module.SaveEditDisplayFlags(false, false));
        string toggleJson = File.ReadAllText(path);
        StringAssert.Contains(toggleJson, "\"showThumbnails\": false");
        StringAssert.Contains(toggleJson, "\"showWaveform\": false");
        var toggleLoaded = Load(path);
        Assert.IsFalse(toggleLoaded.ShowThumbnails);
        Assert.IsFalse(toggleLoaded.ShowWaveform);
        var toggleClone = toggleLoaded.Clone();
        Assert.IsFalse(toggleClone.ShowThumbnails);
        Assert.IsFalse(toggleClone.ShowWaveform);
        File.WriteAllText(path, "{\"defaultQuality\":\"source\"}");
        var legacy = Load(path);
        Assert.IsTrue(legacy.ShowThumbnails);
        Assert.IsTrue(legacy.ShowWaveform);
    });

    [TestMethod]
    public void NormalizeClampsOutOfRangeValuesAndInvalidQuality() => WithConfig("cfgnorm", path =>
    {
        File.WriteAllText(path,
            "{\"defaultQuality\":\"4k\",\"ffmpegPath\":\"  C:/tools/ffmpeg.exe  \",\"libmpvPath\":\"   \"," +
            "\"keyframeWindowSeconds\":999,\"keyframeThreads\":0,\"keyframeCacheCapacity\":-5," +
            "\"keyframeCacheTtlDays\":500,\"seekStepSeconds\":0}");
        var cfg = Load(path);
        Assert.AreEqual("source", cfg.DefaultQuality);
        Assert.AreEqual("C:/tools/ffmpeg.exe", cfg.FfmpegPath);
        Assert.IsNull(cfg.LibmpvPath);
        Assert.AreEqual(AppConfig.MaxKeyframeWindowSeconds, cfg.KeyframeWindowSeconds);
        Assert.AreEqual(AppConfig.MinKeyframeThreads, cfg.KeyframeThreads);
        Assert.AreEqual(AppConfig.MinKeyframeCacheCapacity, cfg.KeyframeCacheCapacity);
        Assert.AreEqual(AppConfig.MaxKeyframeCacheTtlDays, cfg.KeyframeCacheTtlDays);
        Assert.AreEqual(AppConfig.MinSeekStepSeconds, cfg.SeekStepSeconds);
    });

    [TestMethod]
    public void TrySaveRoundTripsNewSettingsInCamelCase() => WithConfig("cfgsave", path =>
    {
        var module = new SettingsModule(path);
        var draft = module.CreateDraft();
        draft.DefaultQuality = "720p";
        draft.FfprobePath = "C:/tools/ffprobe.exe";
        draft.KeyframeWindowSeconds = 30;
        draft.KeyframeThreads = 3;
        draft.KeyframeCacheCapacity = 50;
        draft.KeyframeCacheTtlDays = 14;
        draft.SeekStepSeconds = 10;
        Assert.IsTrue(module.Commit(draft));
        string json = File.ReadAllText(path);
        StringAssert.Contains(json, "\"keyframeWindowSeconds\": 30");
        StringAssert.Contains(json, "\"keyframeCacheTtlDays\": 14");
        StringAssert.Contains(json, "\"seekStepSeconds\": 10");
        var loaded = Load(path);
        Assert.AreEqual("720p", loaded.DefaultQuality);
        Assert.AreEqual("C:/tools/ffprobe.exe", loaded.FfprobePath);
        Assert.AreEqual(30, loaded.KeyframeWindowSeconds);
        Assert.AreEqual(3, loaded.KeyframeThreads);
        Assert.AreEqual(50, loaded.KeyframeCacheCapacity);
        Assert.AreEqual(14, loaded.KeyframeCacheTtlDays);
        Assert.AreEqual(10, loaded.SeekStepSeconds);
        // 保存前越界字段被收敛
        var over = module.CreateDraft();
        over.KeyframeCacheTtlDays = 0;
        over.KeyframeThreads = 99;
        Assert.IsTrue(module.Commit(over));
        var again = Load(path);
        Assert.AreEqual(AppConfig.MinKeyframeCacheTtlDays, again.KeyframeCacheTtlDays);
        Assert.AreEqual(AppConfig.MaxKeyframeThreads, again.KeyframeThreads);
    });
}
