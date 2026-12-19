using System.Buffers.Binary;
using System.IO.Hashing;

namespace ClipVault.Media;

/// <summary>快速内容指纹：文件大小 + 首 1MB + 尾 1MB 的 XxHash64（小文件整体哈希），毫秒级完成，用于代理命名与文件重定位候选比对。</summary>
public static class Fingerprint
{
    public const int ChunkSize = 1024 * 1024;

    public static string ComputeQuick(string path, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        long len = fs.Length;
        var hasher = new XxHash64(0);
        Span<byte> sizeBuf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(sizeBuf, len);
        hasher.Append(sizeBuf);
        var buf = new byte[ChunkSize];
        int head = (int)Math.Min(ChunkSize, len);
        fs.ReadExactly(buf, 0, head);
        hasher.Append(buf.AsSpan(0, head));
        if (len > ChunkSize)
        {
            int tail = (int)Math.Min(ChunkSize, len - ChunkSize);
            fs.Seek(len - tail, SeekOrigin.Begin);
            fs.ReadExactly(buf, 0, tail);
            hasher.Append(buf.AsSpan(0, tail));
        }
        return $"{len:x}-{hasher.GetCurrentHashAsUInt64():x16}";
    }
}
