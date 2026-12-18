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
}
