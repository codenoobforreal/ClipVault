using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>生成侧生产 adapter：把缩略图条与声波生成委托给 ThumbnailService / WaveformService。</summary>
public sealed class TimelineVisualSource : ITimelineVisualSource
{
    private readonly string _ffmpegPath;
    private readonly IMediaProcess? _process;

    public TimelineVisualSource(string ffmpegPath, IMediaProcess? process = null)
    {
        _ffmpegPath = ffmpegPath ?? "";
        _process = process;
    }

    public Task<string> EnsureStripProgressiveAsync(string sourcePath, string fingerprint, double durationSeconds,
        Func<int, string, Task> onFrameReady, CancellationToken ct)
        => ThumbnailService.EnsureStripProgressiveAsync(_ffmpegPath, sourcePath, fingerprint, durationSeconds, onFrameReady, _process, null, ct);

    public Task<string> EnsureRangeStripAsync(string sourcePath, string fingerprint, double durationSeconds,
        double rangeStart, double rangeEnd, CancellationToken ct)
        => ThumbnailService.EnsureRangeStripAsync(_ffmpegPath, sourcePath, fingerprint, durationSeconds, rangeStart, rangeEnd, _process, null, ct);

    public Task<WaveformData> EnsureWaveformAsync(string sourcePath, string fingerprint, double durationSeconds, CancellationToken ct)
        => WaveformService.EnsureWaveformAsync(_ffmpegPath, sourcePath, fingerprint, durationSeconds, _process, null, ct);
}
