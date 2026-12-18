using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>媒体临时文件原子提交：写 .part 成功后改名覆盖目标，异常/取消时清理临时文件。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class MediaAtomicFileTests
{
    [TestMethod]
    public void MediaTempFileCommitsAtomicallyAndCleansAborted()
    {
        string dir = TestPaths.NewDirectory("media-tempfile");
        try
        {
            string target = Path.Combine(dir, "atomic.bin");
            byte[] bytes = SelfTestSupport.MakeBytes(1500, 41);
            string tempName = "";
            bool seen = false;
            using (var tmp = MediaTempFile.Beside(target))
            {
                tempName = Path.GetFileName(tmp.TempPath);
                seen = tmp.TempPath != target && tempName.StartsWith("atomic.part-", StringComparison.Ordinal);
                File.WriteAllBytes(tmp.TempPath, bytes);
                tmp.Commit();
            }
            Assert.IsTrue(seen);
            Assert.AreSequenceEqual(bytes, File.ReadAllBytes(target));
            Assert.IsFalse(Directory.EnumerateFiles(dir, "atomic.part-*").Any());

            string aborted = Path.Combine(dir, "aborted.bin");
            string abortedTemp;
            using (var tmp = MediaTempFile.Beside(aborted))
            {
                abortedTemp = tmp.TempPath;
                File.WriteAllBytes(tmp.TempPath, bytes);
            }
            Assert.IsFalse(File.Exists(aborted));
            Assert.IsFalse(File.Exists(abortedTemp));

            string usable = Path.Combine(dir, "usable.bin");
            File.WriteAllBytes(usable, new byte[600]);
            Assert.IsTrue(MediaFiles.IsUsable(usable, 500));
            Assert.IsFalse(MediaFiles.IsUsable(usable, 1024));
            Assert.IsFalse(MediaFiles.IsUsable(Path.Combine(dir, "nope.bin"), 500));
            MediaFiles.TryDelete(usable);
            Assert.IsFalse(File.Exists(usable));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
