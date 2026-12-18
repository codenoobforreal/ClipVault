using ClipVault.Config;

namespace ClipVault.Tests;

/// <summary>config.json：缺失时落默认值、camelCase 可读、坏文件回退默认。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class AppConfigTests
{
    [TestMethod]
    public void LoadOrCreateWritesDefaultsWhenMissing()
    {
        string dir = TestPaths.NewDirectory("cfg");
        string path = Path.Combine(dir, "config.json");
        try
        {
            var config = AppConfig.LoadOrCreate(path);
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual("source", config.DefaultQuality);
            Assert.IsNull(config.FfmpegPath);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void LoadOrCreateReadsCamelCaseFields()
    {
        string dir = TestPaths.NewDirectory("cfg");
        string path = Path.Combine(dir, "config.json");
        try
        {
            File.WriteAllText(path, "{\"defaultQuality\":\"720p\",\"ffmpegPath\":\"C:/tools/ffmpeg.exe\"}");
            var config = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("720p", config.DefaultQuality);
            Assert.AreEqual("C:/tools/ffmpeg.exe", config.FfmpegPath);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    [DataRow("{ this is not json")]
    [DataRow("  \r\n\t ")]
    public void LoadOrCreateFallsBackOnCorruptOrWhitespaceFile(string content)
    {
        string dir = TestPaths.NewDirectory("cfg");
        string path = Path.Combine(dir, "config.json");
        try
        {
            File.WriteAllText(path, content);
            var config = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("source", config.DefaultQuality);
            Assert.IsNull(config.FfmpegPath);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void LoadOrCreateAcceptsCommentsTrailingCommasAndUnknownFields()
    {
        string dir = TestPaths.NewDirectory("cfg");
        string path = Path.Combine(dir, "config.json");
        try
        {
            File.WriteAllText(path,
                "{\n  // 自定义工具路径\n  \"ffmpegPath\": \"C:/tools/ffmpeg.exe\",\n  \"unknownField\": 42,\n}");
            var config = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("C:/tools/ffmpeg.exe", config.FfmpegPath);
            Assert.AreEqual("source", config.DefaultQuality);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void DefaultsCoverKeyframeCacheAndSeekSettings()
    {
        var cfg = new AppConfig();
        Assert.AreEqual(AppConfig.DefaultKeyframeWindowSeconds, cfg.KeyframeWindowSeconds);
        Assert.AreEqual(AppConfig.DefaultKeyframeThreads, cfg.KeyframeThreads);
        Assert.AreEqual(AppConfig.DefaultKeyframeCacheCapacity, cfg.KeyframeCacheCapacity);
        Assert.AreEqual(AppConfig.DefaultKeyframeCacheTtlDays, cfg.KeyframeCacheTtlDays);
        Assert.AreEqual(AppConfig.DefaultSeekStepSeconds, cfg.SeekStepSeconds);
        // 媒体层默认参数必须与 AppConfig（唯一来源）一致
        var defaults = new AppConfig();
        Assert.AreEqual(ClipVault.Media.KeyframeSession.WindowRadiusSeconds, (double)defaults.KeyframeWindowSeconds);
    }

    [TestMethod]
    public void NormalizeClampsOutOfRangeValuesAndInvalidQuality()
    {
        string dir = TestPaths.NewDirectory("cfgnorm");
        string path = Path.Combine(dir, "config.json");
        try
        {
            File.WriteAllText(path,
                "{\"defaultQuality\":\"4k\",\"ffmpegPath\":\"  C:/tools/ffmpeg.exe  \",\"libmpvPath\":\"   \"," +
                "\"keyframeWindowSeconds\":999,\"keyframeThreads\":0,\"keyframeCacheCapacity\":-5," +
                "\"keyframeCacheTtlDays\":500,\"seekStepSeconds\":0}");
            var cfg = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("source", cfg.DefaultQuality);
            Assert.AreEqual("C:/tools/ffmpeg.exe", cfg.FfmpegPath);
            Assert.IsNull(cfg.LibmpvPath);
            Assert.AreEqual(AppConfig.MaxKeyframeWindowSeconds, cfg.KeyframeWindowSeconds);
            Assert.AreEqual(AppConfig.MinKeyframeThreads, cfg.KeyframeThreads);
            Assert.AreEqual(AppConfig.MinKeyframeCacheCapacity, cfg.KeyframeCacheCapacity);
            Assert.AreEqual(AppConfig.MaxKeyframeCacheTtlDays, cfg.KeyframeCacheTtlDays);
            Assert.AreEqual(AppConfig.MinSeekStepSeconds, cfg.SeekStepSeconds);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void TrySaveRoundTripsNewSettingsInCamelCase()
    {
        string dir = TestPaths.NewDirectory("cfgsave");
        string path = Path.Combine(dir, "config.json");
        try
        {
            var cfg = new AppConfig
            {
                DefaultQuality = "720p",
                FfprobePath = "C:/tools/ffprobe.exe",
                KeyframeWindowSeconds = 30,
                KeyframeThreads = 3,
                KeyframeCacheCapacity = 50,
                KeyframeCacheTtlDays = 14,
                SeekStepSeconds = 10,
            };
            Assert.IsTrue(cfg.TrySave(path));
            string json = File.ReadAllText(path);
            StringAssert.Contains(json, "\"keyframeWindowSeconds\": 30");
            StringAssert.Contains(json, "\"keyframeCacheTtlDays\": 14");
            StringAssert.Contains(json, "\"seekStepSeconds\": 10");
            var loaded = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("720p", loaded.DefaultQuality);
            Assert.AreEqual("C:/tools/ffprobe.exe", loaded.FfprobePath);
            Assert.AreEqual(30, loaded.KeyframeWindowSeconds);
            Assert.AreEqual(3, loaded.KeyframeThreads);
            Assert.AreEqual(50, loaded.KeyframeCacheCapacity);
            Assert.AreEqual(14, loaded.KeyframeCacheTtlDays);
            Assert.AreEqual(10, loaded.SeekStepSeconds);
            // 保存前越界字段被收敛
            cfg.KeyframeCacheTtlDays = 0;
            cfg.KeyframeThreads = 99;
            Assert.IsTrue(cfg.TrySave(path));
            var again = AppConfig.LoadOrCreate(path);
            Assert.AreEqual(AppConfig.MinKeyframeCacheTtlDays, again.KeyframeCacheTtlDays);
            Assert.AreEqual(AppConfig.MaxKeyframeThreads, again.KeyframeThreads);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
