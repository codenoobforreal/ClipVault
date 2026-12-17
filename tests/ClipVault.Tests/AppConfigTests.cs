using ClipVault.Config;

namespace ClipVault.Tests;

/// <summary>config.json：缺失时落默认值、camelCase 可读、坏文件回退默认。</summary>
[TestClass]
public sealed class AppConfigTests
{
    [TestMethod]
    public void LoadOrCreateWritesDefaultsWhenMissing()
    {
        string dir = NewTempDir();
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
            DeleteQuietly(dir);
        }
    }

    [TestMethod]
    public void LoadOrCreateReadsCamelCaseFields()
    {
        string dir = NewTempDir();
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
            DeleteQuietly(dir);
        }
    }

    [TestMethod]
    public void LoadOrCreateFallsBackOnCorruptJson()
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, "config.json");
        try
        {
            File.WriteAllText(path, "{ this is not json");
            var config = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("source", config.DefaultQuality);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [TestMethod]
    public void LoadOrCreateFallsBackOnEmptyOrWhitespaceFile()
    {
        string dir = NewTempDir();
        string path = Path.Combine(dir, "config.json");
        try
        {
            File.WriteAllText(path, "  \r\n\t ");
            var config = AppConfig.LoadOrCreate(path);
            Assert.AreEqual("source", config.DefaultQuality);
            Assert.IsNull(config.FfmpegPath);
        }
        finally
        {
            DeleteQuietly(dir);
        }
    }

    [TestMethod]
    public void LoadOrCreateAcceptsCommentsTrailingCommasAndUnknownFields()
    {
        string dir = NewTempDir();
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
            DeleteQuietly(dir);
        }
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"clipvault-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteQuietly(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言
        }
    }
}
