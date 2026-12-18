using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>关键帧命令经假 adapter 验证参数与失败降级，时间戳解析为纯函数。</summary>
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
                    Stdout = "0.000000\n\n2.000000,\nN/A\n2.000000\n4.000000\n1.000000\n",
                }),
            };
            var keys = await KeyframeService.GetKeyframesAsync(ffprobe, video, fake);
            Assert.AreEqual(1, fake.Calls.Count);
            CollectionAssert.Contains(fake.Calls[0].Args, "-skip_frame");
            CollectionAssert.Contains(fake.Calls[0].Args, "nokey");
            Assert.AreEqual(3, keys.Count);
            Assert.AreEqual(0.0, keys[0], 1e-6);
            Assert.AreEqual(2.0, keys[1], 1e-6);
            Assert.AreEqual(4.0, keys[2], 1e-6);

            var pure = KeyframeService.Parse("0.5\n1.5\n1.5000001\n");
            Assert.AreEqual(2, pure.Count);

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
}
