using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>ffmpeg -progress 输出解析：out_time_us / out_time_ms 都按微秒，speed 按倍速。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class MediaProcessParseTests
{
    [TestMethod]
    public void ParsesOutTimeUsAsMicroseconds()
    {
        Assert.IsTrue(SystemMediaProcess.TryParseOutTimeUs("out_time_us=1500000", out long microseconds));
        Assert.AreEqual(1_500_000L, microseconds);
    }

    [TestMethod]
    public void ParsesOutTimeMsAsMicroseconds()
    {
        // ffmpeg 的 out_time_ms 列实际也按微秒输出，两列同单位解析
        Assert.IsTrue(SystemMediaProcess.TryParseOutTimeUs("out_time_ms=250000", out long microseconds));
        Assert.AreEqual(250_000L, microseconds);
    }

    [TestMethod]
    public void RejectsNonProgressLines()
    {
        Assert.IsFalse(SystemMediaProcess.TryParseOutTimeUs("frame=123", out long microseconds));
        Assert.AreEqual(0L, microseconds);
        Assert.IsFalse(SystemMediaProcess.TryParseOutTimeUs("out_time_us=", out _));
    }

    [TestMethod]
    public void ParsesSpeedWithSuffix()
    {
        Assert.IsTrue(SystemMediaProcess.TryParseSpeed("speed=1.25x", out double speed));
        Assert.AreEqual(1.25, speed, 1e-9);
    }

    [TestMethod]
    public void RejectsUnknownSpeed()
    {
        Assert.IsFalse(SystemMediaProcess.TryParseSpeed("speed=N/A", out double speed));
        Assert.AreEqual(0.0, speed, 1e-9);
    }
}
