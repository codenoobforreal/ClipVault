using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>快速内容指纹：大小 + 首尾各 1MB 的 XxHash64；同内容稳定，长度或内容变则指纹变。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class FingerprintTests
{
    [TestMethod]
    public void SameContentProducesSameFingerprint() => TestPaths.WithDir("fp", dir =>
        Assert.AreEqual(
            Fingerprint.ComputeQuick(WriteFile(dir, "same-a.bin", 8192, 251)),
            Fingerprint.ComputeQuick(WriteFile(dir, "same-b.bin", 8192, 251))));

    [TestMethod]
    public void DifferentContentChangesFingerprint() => TestPaths.WithDir("fp", dir =>
        Assert.AreNotEqual(
            Fingerprint.ComputeQuick(WriteFile(dir, "diff-a.bin", 8192, 251)),
            Fingerprint.ComputeQuick(WriteFile(dir, "diff-b.bin", 8192, 241))));

    [TestMethod]
    public void FingerprintStartsSizePrefix() => TestPaths.WithDir("fp", dir =>
        StringAssert.StartsWith(Fingerprint.ComputeQuick(WriteFile(dir, "prefix.bin", 4096, 7)), "1000-"));

    [TestMethod]
    public void MiddleOfLargeFileIsOutsideTheSampledWindow()
    {
        // 只采样首尾各 1MB 是有意取舍：大文件中间变化不改变指纹，锁定该行为防止口径漂移
        TestPaths.WithDir("fp", dir =>
        {
            string a = WriteLargeFile(dir, "large-a.bin", 3 * Fingerprint.ChunkSize, 0x11);
            string b = WriteLargeFile(dir, "large-b.bin", 3 * Fingerprint.ChunkSize, 0x22);
            Assert.AreEqual(Fingerprint.ComputeQuick(a), Fingerprint.ComputeQuick(b));
        });
    }

    private static string WriteFile(string dir, string name, int length, int seed)
    {
        var bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((i * seed) % 251);
        }
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string WriteLargeFile(string dir, string name, int length, byte middleByte)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)0x5A);
        // 只改中间 1 字节区间（首尾采样窗口之外）
        bytes[length / 2] = middleByte;
        string path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
