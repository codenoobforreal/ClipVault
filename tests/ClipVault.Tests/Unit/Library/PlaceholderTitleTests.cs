using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>原片标题质量判定：只把乱码/替换符/扩展名损坏之类明显异常的文件名视为需要占位标题。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class PlaceholderTitleTests
{
    [TestMethod]
    [DataRow("clip_4k_h264.mp4", false)]
    [DataRow("电影 2024 高清.mp4", false)]
    [DataRow("Movie.Name.1080p.mp4", false)]
    [DataRow("中文\u00e5\u00bd\u00b1.mp4", false)]
    [DataRow("坏\uFFFD名.mp4", true)]
    [DataRow("\u00e5\u00bd\u00b1\u00e5\u00bd\u00a2.mp4", true)]
    public void TitleQualityDetectsOnlyLikelyGarbledFileNames(string name, bool expected)
    {
        Assert.AreEqual(expected, TitleQuality.LooksGarbled(name));
    }
}
