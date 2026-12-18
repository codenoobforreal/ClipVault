using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>缩略图条生成：经假 adapter 验证 tile / -frames:v / 临时文件提交与缓存命中。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class ThumbnailServiceTests
{
    [TestMethod]
    public async Task ThumbnailServiceFakeAdapterCommitsAndCaches()
    {
        string dir = TestPaths.NewDirectory("thumbs");
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string fp = "stthumb" + Guid.NewGuid().ToString("N");
        string? stripOut = null;
        try
        {
            var fake = new FakeMediaProcess
            {
                Handler = (call, _, _) =>
                {
                    File.WriteAllBytes(call.LastArg, new byte[800]);
                    return Task.FromResult(new MediaProcessResult { ToolName = "ffmpeg", ExitCode = 0 });
                },
            };
            stripOut = await ThumbnailService.EnsureStripAsync(ffmpeg, video, fp, 12.0, fake);
            var call = fake.Calls[0];
            Assert.IsTrue(call.Args.Any(a => a.Contains("tile=10x1", StringComparison.Ordinal)));
            CollectionAssert.Contains(call.Args, "-frames:v");
            StringAssert.Contains(call.LastArg, ".part-");
            StringAssert.EndsWith(call.LastArg, ".jpg");
            Assert.AreNotEqual(stripOut, call.LastArg);
            Assert.AreEqual(ThumbnailService.StripPath(fp), stripOut);
            Assert.AreEqual(800, new FileInfo(stripOut).Length);

            int callsBeforeCache = fake.Calls.Count;
            Assert.AreEqual(stripOut, await ThumbnailService.EnsureStripAsync(ffmpeg, video, fp, 12.0, fake));
            Assert.AreEqual(callsBeforeCache, fake.Calls.Count);
        }
        finally
        {
            if (stripOut != null) MediaFiles.TryDelete(stripOut);
            MediaFiles.TryDelete(ThumbnailService.StripPath(fp));
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
