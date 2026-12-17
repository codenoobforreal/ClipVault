using System.Buffers.Binary;
using System.IO.Hashing;

namespace ClipVault.Media;

/// <summary>
/// 快速内容指纹：文件大小 + 首 1MB + 尾 1MB 的 XxHash64（小文件整体哈希）。
/// 毫秒级完成，用于代理命名与文件重定位候选比对。
/// </summary>
public static class Fingerprint
{
    public const int ChunkSize = 1024 * 1024;

    public static string ComputeQuick(string path, CancellationToken ct = default)
    {
        const int chunk = ChunkSize;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        long len = fs.Length;

        var hasher = new XxHash64(0);
        Span<byte> sizeBuf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(sizeBuf, len);
        hasher.Append(sizeBuf);

        var buf = new byte[chunk];
        int head = (int)Math.Min(chunk, len);
        ReadExactly(fs, buf, head);
        hasher.Append(buf.AsSpan(0, head));

        if (len > chunk)
        {
            int tail = (int)Math.Min(chunk, len - chunk);
            fs.Seek(len - tail, SeekOrigin.Begin);
            ReadExactly(fs, buf, tail);
            hasher.Append(buf.AsSpan(0, tail));
        }

        ulong h = hasher.GetCurrentHashAsUInt64();
        return $"{len:x}-{h:x16}";
    }

    private static void ReadExactly(Stream s, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = s.Read(buffer, read, count - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }
}
