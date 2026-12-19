using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace ClipVault.Media;

public sealed class WaveformData
{
    public bool HasAudio { get; init; }
    public double DurationSeconds { get; init; }
    public int PeaksPerSecond { get; init; }
    public byte[] Peaks { get; init; } = Array.Empty<byte>();
    public bool HasPeaks => Peaks.Length > 0;
}

// 时间轴声波图：FFmpeg 经 IMediaProcess seam 解码为 8000 Hz 单声道 s16le，按桶取绝对振幅峰值缓存到 thumbs/<指纹>_wave.bin；优先读代理；超长视频降低每秒峰数保证峰值总数不超过 MaxPeaks。
public static class WaveformService
{
    public const int PeaksPerSecond = 200, SampleRate = 8000, MaxPeaks = 2_000_000;
    private const string CacheMagic = "CVWV";
    private const byte CacheVersion = 1;
    private const int HeaderSize = 4 + 1 + 8 + 4 + 4, ErrorTailLength = 300;
    private static readonly byte[] CacheMagicBytes = Encoding.ASCII.GetBytes(CacheMagic);

    public static string WaveformPath(string fingerprint, string? directory = null) => Path.Combine(directory ?? MediaCache.ThumbsDirectory, $"{fingerprint}_wave.bin");

    public static async Task<WaveformData> EnsureWaveformAsync(string ffmpegPath, string sourcePath, string fingerprint, double durationSeconds,
        IMediaProcess? process = null, string? directory = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(fingerprint)) throw new InvalidOperationException("缺少内容指纹，无法生成声波图");
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath)) throw new InvalidOperationException("未找到 ffmpeg.exe，无法生成声波图");
        string outPath = WaveformPath(fingerprint, directory);
        var cached = TryReadCache(outPath);
        if (cached != null)
        {
            File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
            return cached;
        }
        string actualSource = ThumbnailService.PickSource(sourcePath, fingerprint);
        if (!File.Exists(actualSource)) throw new FileNotFoundException("声波图来源文件不存在", actualSource);
        double duration = durationSeconds > 0 && double.IsFinite(durationSeconds) ? durationSeconds : 0;
        int samplesPerPeak = ResolveSamplesPerPeak(duration), storedRate = SampleRate / samplesPerPeak;
        using var pcmFile = MediaTempFile.Beside(outPath);
        IReadOnlyList<string> args = ["-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-i", actualSource,
            "-vn", "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", pcmFile.TempPath];
        var res = await SystemMediaProcess.RunWithProcessAsync(process, ffmpegPath, args, ct: ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (res.ExitCode != 0 && !IsNoAudioFailure(res.Stderr))
            throw new InvalidOperationException(BuildFailureMessage(res.ExitCode, res.Stderr));
        bool hasPcm = res.ExitCode == 0 && File.Exists(pcmFile.TempPath) && new FileInfo(pcmFile.TempPath).Length > 0;
        byte[] peaks = hasPcm ? ConvertPcmToPeaks(pcmFile.TempPath, samplesPerPeak, ct) : Array.Empty<byte>();
        var data = new WaveformData
        {
            HasAudio = peaks.Length > 0,
            DurationSeconds = duration,
            PeaksPerSecond = storedRate,
            Peaks = peaks,
        };
        WriteCache(outPath, data);
        return data;
    }

    private static int ResolveSamplesPerPeak(double durationSeconds) =>
        durationSeconds <= 0 || durationSeconds * PeaksPerSecond <= MaxPeaks ? Math.Max(1, SampleRate / PeaksPerSecond)
        : Math.Max(1, SampleRate / Math.Max(1, MaxPeaks / Math.Max(1, durationSeconds >= int.MaxValue ? int.MaxValue : (int)durationSeconds)));

    // 缓存读取：魔数、版本、长度、字段范围任一不符即视为无效（返回 null 触发重生成）。
    private static WaveformData? TryReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < HeaderSize || raw[4] != CacheVersion || !raw.AsSpan(0, 4).SequenceEqual(CacheMagicBytes)) return null;
            double duration = BinaryPrimitives.ReadDoubleLittleEndian(raw.AsSpan(5));
            int rate = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(13));
            int count = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(17));
            if (!double.IsFinite(duration)
                || duration < 0
                || rate <= 0
                || count < 0
                || count > MaxPeaks
                || raw.Length != HeaderSize + count)
                return null;
            return new WaveformData
            {
                HasAudio = count > 0,
                DurationSeconds = duration,
                PeaksPerSecond = rate,
                Peaks = raw[HeaderSize..],
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // 缓存格式：魔数 "CVWV"、版本 1、时长 double、每秒峰数 int32、峰数 int32、峰字节序列；经临时文件原子提交。
    private static void WriteCache(string cachePath, WaveformData data)
    {
        using var pending = MediaTempFile.Beside(cachePath);
        byte[] raw = new byte[HeaderSize + data.Peaks.Length];
        CacheMagicBytes.CopyTo(raw, 0);
        raw[4] = CacheVersion;
        BinaryPrimitives.WriteDoubleLittleEndian(raw.AsSpan(5), data.DurationSeconds);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(13), data.PeaksPerSecond);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(17), data.Peaks.Length);
        data.Peaks.CopyTo(raw, HeaderSize);
        File.WriteAllBytes(pending.TempPath, raw);
        pending.Commit();
    }

    // ffmpeg 无音轨通常非零退出且 stderr 含 stream / no audio / output file；其余非零退出视为真实失败。
    private static bool IsNoAudioFailure(string? stderr) =>
        string.IsNullOrWhiteSpace(stderr) || stderr.Contains("stream", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("no audio", StringComparison.OrdinalIgnoreCase) || stderr.Contains("output file", StringComparison.OrdinalIgnoreCase);

    private static string BuildFailureMessage(int exitCode, string? stderr)
    {
        string tail = (stderr ?? "").Trim();
        return $"声波图生成失败：退出码 {exitCode}：{(tail.Length > ErrorTailLength ? tail[^ErrorTailLength..] : tail)}";
    }

    // s16le 单声道 PCM 分桶取峰：每桶最大绝对振幅缩放到 0..255，忽略末尾奇数字节，峰值总数封顶 MaxPeaks。
    private static byte[] ConvertPcmToPeaks(string pcmPath, int samplesPerPeak, CancellationToken ct)
    {
        long usableBytes = new FileInfo(pcmPath).Length & ~1L;
        if (usableBytes <= 0) return Array.Empty<byte>();
        long bucketCount = (usableBytes / 2 + samplesPerPeak - 1) / samplesPerPeak;
        int peakCount = bucketCount > MaxPeaks ? MaxPeaks : (int)bucketCount;
        byte[] peaks = new byte[peakCount];
        byte[] buffer = new byte[Math.Max(4096, samplesPerPeak * 2 * 64)];
        long remaining = Math.Min(usableBytes, (long)peakCount * samplesPerPeak * 2);
        int bucketIndex = 0, samplesInBucket = 0, maxAbs = 0, carry = 0;
        using var stream = new FileStream(pcmPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        while (remaining > 0 && bucketIndex < peakCount)
        {
            ct.ThrowIfCancellationRequested();
            int read = stream.Read(buffer, carry, (int)Math.Min(buffer.Length - carry, remaining));
            if (read <= 0) break;
            remaining -= read;
            int available = carry + read, pairBytes = available & ~1;
            carry = available - pairBytes;
            for (int i = 0; i < pairBytes; i += 2)
            {
                int magnitude = Math.Abs((int)(short)(buffer[i] | (buffer[i + 1] << 8)));
                if (magnitude > maxAbs) maxAbs = magnitude;
                if (++samplesInBucket != samplesPerPeak) continue;
                peaks[bucketIndex++] = ScalePeak(maxAbs);
                maxAbs = 0;
                samplesInBucket = 0;
                if (bucketIndex >= peakCount) break;
                if ((bucketIndex & 0xFF) == 0) ct.ThrowIfCancellationRequested();
            }
            if (carry == 1) buffer[0] = buffer[available - 1];
        }
        if (bucketIndex < peakCount && samplesInBucket > 0) peaks[bucketIndex++] = ScalePeak(maxAbs);
        ct.ThrowIfCancellationRequested();
        return bucketIndex == peakCount ? peaks : peaks[..bucketIndex];
    }

    private static byte ScalePeak(int maxAbs) => (byte)Math.Clamp((int)Math.Round(maxAbs / 32768.0 * 255.0), 0, 255);
}
