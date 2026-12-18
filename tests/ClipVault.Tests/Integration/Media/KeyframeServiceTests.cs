using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>关键帧命令经假 adapter 验证参数与失败降级；packet 标志解析为纯函数。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class KeyframeServiceTests
{
    [TestMethod]
    public async Task KeyframeServiceFakeAdapterAndPureParse()
    {
        string dir = TestPaths.NewDirectory("keyframes");
        try
        {
            string ffprobe = TestPaths.NewFile(dir, "ffprobe.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var fake = new FakeMediaProcess
            {
                Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
                {
                    ToolName = "ffprobe",
                    ExitCode = 0,
                    Stdout = "0.000000,K__\n\n2.000000,K__\n1.000000,___\nN/A,K__\n2.000000,K__\n4.000000,K__\n-1.000000,K__\n",
                }),
            };
            var keys = await KeyframeService.GetKeyframesAsync(ffprobe, video, fake);
            Assert.AreEqual(1, fake.Calls.Count);
            CollectionAssert.Contains(fake.Calls[0].Args, "-show_entries");
            CollectionAssert.Contains(fake.Calls[0].Args, KeyframeService.PacketFields);
            CollectionAssert.Contains(fake.Calls[0].Args, "-threads");
            Assert.AreEqual(3, keys.Count);
            Assert.AreEqual(0.0, keys[0], 1e-6);
            Assert.AreEqual(2.0, keys[1], 1e-6);
            Assert.AreEqual(4.0, keys[2], 1e-6);

            // 单列旧格式兼容 + 去重 + 乱序排序
            var pure = KeyframeService.Parse("1.5\n0.5\n1.5000001\n");
            Assert.AreEqual(2, pure.Count);
            Assert.AreEqual(0.5, pure[0], 1e-6);
            Assert.AreEqual(1.5, pure[1], 1e-6);

            var packet = KeyframeService.Parse("6.000000,K__\n5.000000,___\n4.000000,K__\n6.000000,K__\n");
            Assert.AreEqual(2, packet.Count);
            Assert.AreEqual(4.0, packet[0], 1e-6);
            Assert.AreEqual(6.0, packet[1], 1e-6);

            Assert.IsNull(KeyframeService.TryParsePacketLine("5.000000,___"));
            Assert.IsNull(KeyframeService.TryParsePacketLine("N/A,K__"));
            Assert.AreEqual(5.0, KeyframeService.TryParsePacketLine("5.000000,K__")!.Value, 1e-9);

            fake.Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 1,
                Stderr = "keyframes-failed",
            });
            Assert.AreEqual(0, (await KeyframeService.GetKeyframesAsync(ffprobe, video, fake)).Count);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void WindowArgsCarryReadIntervalAndPacketFields()
    {
        var args = KeyframeService.BuildWindowArgs("C:/v.mp4", 4.5, 40);
        Assert.IsTrue(args.Contains("-read_intervals"));
        Assert.IsTrue(args.Contains("4.5%+40"));
        Assert.IsTrue(args.Contains(KeyframeService.PacketFields));
        Assert.IsTrue(args.Contains("-threads"));
        Assert.AreEqual("1", args[args.ToList().IndexOf("-threads") + 1]);
        Assert.AreEqual("C:/v.mp4", args[^1]);

        var custom = KeyframeService.BuildFullScanArgs("C:/v.mp4", 3);
        Assert.IsTrue(custom.Contains("-threads"));
        Assert.AreEqual("3", custom[custom.ToList().IndexOf("-threads") + 1]);

        var decode = KeyframeService.BuildDecodeScanArgs("C:/v.mp4", 2);
        Assert.IsTrue(decode.Contains("-skip_frame"));
        Assert.IsTrue(decode.Contains("nokey"));
        Assert.IsTrue(decode.Contains("frame=pts_time"));
        Assert.AreEqual("2", decode[decode.ToList().IndexOf("-threads") + 1]);

        var decodeWindow = KeyframeService.BuildDecodeWindowArgs("C:/v.mp4", 4.5, 40, 4);
        Assert.IsTrue(decodeWindow.Contains("-read_intervals"));
        Assert.IsTrue(decodeWindow.Contains("4.5%+40"));
        Assert.IsTrue(decodeWindow.Contains("-skip_frame"));
        Assert.IsTrue(decodeWindow.Contains("nokey"));
        Assert.AreEqual("4", decodeWindow[decodeWindow.ToList().IndexOf("-threads") + 1]);

        Assert.IsTrue(KeyframeService.IsKeyframeLineWithInvalidTime("N/A,K__"));
        Assert.IsTrue(KeyframeService.IsKeyframeLineWithInvalidTime("-0.040000,K__"));
        Assert.IsFalse(KeyframeService.IsKeyframeLineWithInvalidTime("0.000000,K__"));
        Assert.IsFalse(KeyframeService.IsKeyframeLineWithInvalidTime("1.000000,___"));
    }
}
