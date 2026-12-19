using System.Globalization;
using System.Text;

namespace ClipVault.Media;

/// <summary>时间轴声波图结果：是否有音轨、时长、每秒峰数与 0..255 的振幅峰值序列。</summary>
public sealed class WaveformData
{
    public bool HasAudio { get; init; }
    public double DurationSeconds { get; init; }
    public int PeaksPerSecond { get; init; }
    public byte[] Peaks { get; init; } = Array.Empty<byte>();
    public bool HasPeaks => Peaks.Length > 0;
}

/// <summary>
/// 时间轴声波图：FFmpeg 通过 <see cref="IMediaProcess"/> seam 解码为 8000 Hz 单声道 s16le，
/// 按桶取绝对振幅峰值并缓存到 thumbs/&lt;内容指纹&gt;_wave.bin；缓存命中直接复用。
/// 有可用代理时优先读代理；超长视频自动降低每秒峰数，保证缓存峰值总数不超过 <see cref="MaxPeaks"/>。
/// </summary>
public static class WaveformService
{
    public const int PeaksPerSecond = 200;
    public const int SampleRate = 8000;
    public const int MaxPeaks = 2_000_000;

    private const string CacheMagic = "CVWV";
    private const byte CacheVersion = 1;
    private const int HeaderSize = 4 + 1 + 8 + 4 + 4;
    private const int ErrorTailLength = 300;
    private static readonly byte[] CacheMagicBytes = Encoding.ASCII.GetBytes(CacheMagic);

    /// <summary>波形容器缓存路径：thumbs/&lt;内容指纹&gt;_wave.bin。</summary>
    public static string WaveformPath(string fingerprint)
        => Path.Combine(AppPaths.ThumbsDir, $"{fingerprint}_wave.bin");

    /// <summary>
    /// 确保指定指纹的波形缓存存在：命中直接返回；否则经 <paramref name="process"/>（默认真实 ffmpeg，BelowNormal 优先级）
    /// 解码为 s16le PCM，换算峰值后原子写入缓存并返回。无音轨时缓存空峰值结果（HasAudio=false）。
    /// </summary>
    public static async Task<WaveformData> EnsureWaveformAsync(
        string ffmpegPath,
        string sourcePath,
        string fingerprint,
        double durationSeconds,
        IMediaProcess? process = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(fingerprint))
            throw new InvalidOperationException("缺少内容指纹，无法生成声波图");
        if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new InvalidOperationException("未找到 ffmpeg.exe，无法生成声波图");

        string outPath = WaveformPath(fingerprint);
        var cached = TryReadCache(outPath);
        if (cached != null)
        {
            File.SetLastAccessTimeUtc(outPath, DateTime.UtcNow);
            return cached;
        }

        string actualSource = ThumbnailService.PickSource(sourcePath, fingerprint);
        if (!File.Exists(actualSource))
            throw new FileNotFoundException("声波图来源文件不存在", actualSource);

        double duration = durationSeconds > 0 && double.IsFinite(durationSeconds) ? durationSeconds : 0;
        int samplesPerPeak = ResolveSamplesPerPeak(duration);
        int storedRate = SampleRate / samplesPerPeak;

        string? outDir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        using var pcmFile = MediaTempFile.Beside(outPath);
        var args = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-i", actualSource,
            "-vn", "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le",
            pcmFile.TempPath,
        };

        var res = await RunWaveformProcessAsync(process, ffmpegPath, args, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (res.ExitCode != 0 && !IsNoAudioFailure(res.Stderr))
            throw new InvalidOperationException(BuildFailureMessage(res.ExitCode, res.Stderr));

        bool hasPcm = res.ExitCode == 0
            && File.Exists(pcmFile.TempPath)
            && new FileInfo(pcmFile.TempPath).Length > 0;
        WaveformData data;
        if (!hasPcm)
        {
            data = new WaveformData
            {
                HasAudio = false,
                DurationSeconds = duration,
                PeaksPerSecond = storedRate,
                Peaks = Array.Empty<byte>(),
            };
        }
        else
        {
            byte[] peaks = ConvertPcmToPeaks(pcmFile.TempPath, samplesPerPeak, ct);
            data = new WaveformData
            {
                HasAudio = peaks.Length > 0,
                DurationSeconds = duration,
                PeaksPerSecond = storedRate,
                Peaks = peaks,
            };
        }

        WriteCache(outPath, data);
        return data;
    }

    /// <summary>超长视频降低每秒峰数：duration * 200 超过 <see cref="MaxPeaks"/> 时按容量反推，保证每桶采样数为整数。</summary>
    private static int ResolveSamplesPerPeak(double durationSeconds)
    {
        int nominal = SampleRate / PeaksPerSecond;
        if (durationSeconds <= 0 || durationSeconds * PeaksPerSecond <= MaxPeaks)
            return Math.Max(1, nominal);
        int wholeSeconds = durationSeconds >= int.MaxValue ? int.MaxValue : (int)durationSeconds;
        int boundedRate = Math.Max(1, MaxPeaks / Math.Max(1, wholeSeconds));
        return Math.Max(1, SampleRate / boundedRate);
    }

    /// <summary>缓存读取：魔数、版本、长度、字段范围任一不符即视为无效（返回 null 触发重生成）。</summary>
    private static WaveformData? TryReadCache(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            if (raw.Length < HeaderSize) return null;
            using var stream = new MemoryStream(raw, writable: false);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            byte[] magic = reader.ReadBytes(CacheMagicBytes.Length);
            if (!magic.AsSpan().SequenceEqual(CacheMagicBytes)) return null;
            if (reader.ReadByte() != CacheVersion) return null;
            double duration = reader.ReadDouble();
            int rate = reader.ReadInt32();
            int count = reader.ReadInt32();
            if (!double.IsFinite(duration) || duration < 0) return null;
            if (rate <= 0) return null;
            if (count < 0 || count > MaxPeaks) return null;
            if (raw.Length != HeaderSize + count) return null;
            byte[] peaks = reader.ReadBytes(count);
            if (peaks.Length != count) return null;
            return new WaveformData
            {
                HasAudio = count > 0,
                DurationSeconds = duration,
                PeaksPerSecond = rate,
                Peaks = peaks,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>二进制缓存格式：魔数 "CVWV"、版本 1、时长 double、每秒峰数 int32、峰数 int32、峰字节序列；经临时文件原子提交。</summary>
    private static void WriteCache(string cachePath, WaveformData data)
    {
        string? dir = Path.GetDirectoryName(cachePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var pending = MediaTempFile.Beside(cachePath);
        using (var stream = new FileStream(pending.TempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(CacheMagicBytes);
            writer.Write(CacheVersion);
            writer.Write(data.DurationSeconds);
            writer.Write(data.PeaksPerSecond);
            writer.Write(data.Peaks.Length);
            writer.Write(data.Peaks);
        }
        pending.Commit();
    }

    /// <summary>ffmpeg 无音轨通常以非零退出且无输出呈现，stderr 多含 stream / no audio / output file；其余非零退出视为真实失败。</summary>
    private static bool IsNoAudioFailure(string? stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr)) return true;
        return stderr.Contains("stream", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("no audio", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("output file", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildFailureMessage(int exitCode, string? stderr)
    {
        string tail = (stderr ?? "").Trim();
        if (tail.Length > ErrorTailLength) tail = tail[^ErrorTailLength..];
        return $"声波图生成失败：退出码 {exitCode}：{tail}";
    }

    /// <summary>真实进程降为 BelowNormal 优先级，假 adapter 保持同一 seam。</summary>
    private static async Task<MediaProcessResult> RunWaveformProcessAsync(
        IMediaProcess? process,
        string ffmpegPath,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        if (process is null or SystemMediaProcess)
        {
            return await SystemMediaProcess.RunPrioritizedAsync(
                ffmpegPath, args, MediaProcessPriority.BelowNormal, ct: ct).ConfigureAwait(false);
        }
        return await process.RunAsync(ffmpegPath, args, ct: ct).ConfigureAwait(false);
    }

    /// <summary>s16le 单声道 PCM 分桶取峰：每桶取最大绝对振幅并缩放到 0..255，忽略末尾奇数字节，峰值总数封顶 <see cref="MaxPeaks"/>。</summary>
    private static byte[] ConvertPcmToPeaks(string pcmPath, int samplesPerPeak, CancellationToken ct)
    {
        long totalBytes = new FileInfo(pcmPath).Length;
        long usableBytes = totalBytes & ~1L;
        if (usableBytes <= 0) return Array.Empty<byte>();

        long sampleCount = usableBytes / 2;
        long bucketCount = (sampleCount + samplesPerPeak - 1) / samplesPerPeak;
        int peakCount = bucketCount > MaxPeaks ? MaxPeaks : (int)bucketCount;
        byte[] peaks = new byte[peakCount];

        int bufferSize = Math.Max(4096, samplesPerPeak * 2 * 64);
        byte[] buffer = new byte[bufferSize];
        long remaining = Math.Min(usableBytes, (long)peakCount * samplesPerPeak * 2);
        int bucketIndex = 0;
        int samplesInBucket = 0;
        int maxAbs = 0;
        int carry = 0;

        using var stream = new FileStream(pcmPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        while (remaining > 0 && bucketIndex < peakCount)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(bufferSize - carry, remaining);
            int read = stream.Read(buffer, carry, want);
            if (read <= 0) break;
            remaining -= read;
            int available = carry + read;
            int pairBytes = available & ~1;
            carry = available - pairBytes;
            for (int i = 0; i < pairBytes; i += 2)
            {
                short sample = (short)(buffer[i] | (buffer[i + 1] << 8));
                int magnitude = Math.Abs((int)sample);
                if (magnitude > maxAbs) maxAbs = magnitude;
                if (++samplesInBucket == samplesPerPeak)
                {
                    peaks[bucketIndex++] = ScalePeak(maxAbs);
                    maxAbs = 0;
                    samplesInBucket = 0;
                    if (bucketIndex >= peakCount) break;
                    if ((bucketIndex & 0xFF) == 0) ct.ThrowIfCancellationRequested();
                }
            }
            if (carry == 1) buffer[0] = buffer[available - 1];
        }

        if (bucketIndex < peakCount && samplesInBucket > 0)
            peaks[bucketIndex++] = ScalePeak(maxAbs);
        ct.ThrowIfCancellationRequested();
        if (bucketIndex == peakCount) return peaks;
        byte[] trimmed = new byte[bucketIndex];
        Array.Copy(peaks, trimmed, bucketIndex);
        return trimmed;
    }

    private static byte ScalePeak(int maxAbs)
    {
        int scaled = (int)Math.Round(maxAbs / 32768.0 * 255.0);
        return (byte)Math.Clamp(scaled, 0, 255);
    }
}
