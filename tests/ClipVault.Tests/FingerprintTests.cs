using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>快速内容指纹：大小 + 首尾各 1MB 的 XxHash64；同内容稳定，长度或内容变则指纹变。</summary>
[TestClass]
public sealed class FingerprintTests
{
    [TestMethod]
    public void SameContentProducesSameFingerprint()
    {
        string a = WriteTempFile(8192, 251);
        string b = WriteTempFile(8192, 251);
        try
        {
            Assert.AreEqual(Fingerprint.ComputeQuick(a), Fingerprint.ComputeQuick(b));
        }
        finally
        {
            DeleteQuietly(a);
            DeleteQuietly(b);
        }
    }

    [TestMethod]
    public void DifferentContentChangesFingerprint()
    {
        string a = WriteTempFile(8192, 251);
        string b = WriteTempFile(8192, 241);
        try
        {
            Assert.AreNotEqual(Fingerprint.ComputeQuick(a), Fingerprint.ComputeQuick(b));
        }
        finally
        {
            DeleteQuietly(a);
            DeleteQuietly(b);
        }
    }

    [TestMethod]
    public void FingerprintStartsSizePrefix()
    {
        string path = WriteTempFile(4096, 7);
        try
        {
            string fingerprint = Fingerprint.ComputeQuick(path);
            Assert.IsTrue(fingerprint.StartsWith("1000-", StringComparison.Ordinal), fingerprint);
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    [TestMethod]
    public void MiddleOfLargeFileIsOutsideTheSampledWindow()
    {
        // 只采样首尾各 1MB 是有意取舍：大文件中间变化不改变指纹，锁定该行为防止口径漂移
        string a = WriteLargeTempFile(3 * Fingerprint.ChunkSize, middleByte: 0x11);
        string b = WriteLargeTempFile(3 * Fingerprint.ChunkSize, middleByte: 0x22);
        try
        {
            Assert.AreEqual(Fingerprint.ComputeQuick(a), Fingerprint.ComputeQuick(b));
        }
        finally
        {
            DeleteQuietly(a);
            DeleteQuietly(b);
        }
    }

    private static string WriteTempFile(int length, int seed)
    {
        string path = Path.Combine(Path.GetTempPath(), $"clipvault-fp-{Guid.NewGuid():N}.bin");
        var bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)((i * seed) % 251);
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string WriteLargeTempFile(int length, byte middleByte)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)0x5A);
        // 只改中间 1 字节区间（首尾采样窗口之外）
        int middle = length / 2;
        bytes[middle] = middleByte;
        string path = Path.Combine(Path.GetTempPath(), $"clipvault-fp-{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 临时文件清理失败不影响断言
        }
    }
}
