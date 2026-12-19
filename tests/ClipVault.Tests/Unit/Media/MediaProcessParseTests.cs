using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>ffmpeg -progress 输出解析：out_time_us / out_time_ms 都按微秒，speed 按倍速。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class MediaProcessParseTests
{
    [TestMethod]
    [DataRow("out_time_us=1500000", 1_500_000L)]
    [DataRow("out_time_ms=250000", 250_000L)]
    public void ParsesOutTimeAsMicroseconds(string line, long expected)
    {
        // ffmpeg 的 out_time_ms 列实际也按微秒输出，两列同单位解析
        Assert.IsTrue(SystemMediaProcess.TryParseOutTimeUs(line, out long microseconds));
        Assert.AreEqual(expected, microseconds);
    }

    [TestMethod]
    [DataRow("frame=123")]
    [DataRow("out_time_us=")]
    public void RejectsNonProgressLines(string line)
    {
        Assert.IsFalse(SystemMediaProcess.TryParseOutTimeUs(line, out long microseconds));
        Assert.AreEqual(0L, microseconds);
    }

    [TestMethod]
    [DataRow("speed=1.25x", true, 1.25)]
    [DataRow("speed=N/A", false, 0.0)]
    public void ParsesSpeedWithSuffixOrRejectsUnknown(string line, bool parsed, double expected)
    {
        Assert.AreEqual(parsed, SystemMediaProcess.TryParseSpeed(line, out double speed));
        Assert.AreEqual(expected, speed, 1e-9);
    }
}
