using ClipVault.Editing;
using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>剪辑台可视化会话：渐进帧、整片/区间条、防抖失效、开关启停、回退与高度公式（fake source + fake host）。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class TimelineVisualSessionTests
{
    private static readonly TimelineVisualInput Input = new("C:/videos/a.mp4", "fp-a", 12.0);

    [TestMethod]
    public void BeginLoadsProgressiveFramesThenShowsWholeStrip()
    {
        var source = new FakeSource
        {
            OnStrip = async (_, _, _, onFrame, _) =>
            {
                for (int k = 0; k < ThumbnailService.StripFrames; k++)
                    await onFrame(k, $"frame_{k}.jpg");
                return "base.jpg";
            },
        };
        var host = new FakeHost();
        var session = new TimelineVisualSession(source, host, TimeSpan.Zero);
        session.Begin(Input);
        var snap = session.Snapshot;
        Assert.AreEqual(TimelineVisualStripPhase.Ready, snap.StripPhase);
        Assert.AreEqual(ThumbnailService.StripFrames, snap.StripFramesShown);
        Assert.AreEqual(0, snap.StripFramesReady);
        Assert.AreEqual(1, snap.StripLoadCount);
        Assert.AreEqual(ThumbnailService.StripFrames, host.Frames.Count);
        CollectionAssert.AreEqual(Enumerable.Range(0, ThumbnailService.StripFrames).ToList(), host.Frames);
        Assert.AreEqual(("base.jpg", 0.0, 12.0), host.Strips[^1]);
        Assert.IsTrue(host.LastState!.ThumbReady);
    }

    [TestMethod]
    public async Task BeginSameInputDoesNotRestartAndEndIsIdempotent()
    {
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeSource
        {
            OnStrip = (_, _, _, _, ct) => WaitCancelledAsync(cancelled, ct),
            OnWave = (_, _, _, ct) => WaitCancelledWaveAsync(ct),
        };
        var host = new FakeHost();
        var session = new TimelineVisualSession(source, host, TimeSpan.Zero);
        session.Begin(Input);
        Assert.AreEqual(1, source.StripCalls);
        Assert.AreEqual(1, source.WaveCalls);
        Assert.AreEqual(TimelineVisualStripPhase.Loading, session.Snapshot.StripPhase);
        session.Begin(Input);
        Assert.AreEqual(1, source.StripCalls);
        Assert.AreEqual(1, source.WaveCalls);
        session.End();
        session.End();
        Assert.IsTrue(await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2)), "结束会话应取消旧工作");
        var snap = session.Snapshot;
        Assert.AreEqual(TimelineVisualStripPhase.Idle, snap.StripPhase);
        Assert.AreEqual(TimelineVisualWavePhase.Idle, snap.WavePhase);
        Assert.IsTrue(host.ClearStripCalls >= 2);
        Assert.IsTrue(host.ClearWaveCalls >= 2);
    }

    [TestMethod]
    public async Task BeginNewInputInvalidatesOldSession()
    {
        var firstCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        var source = new FakeSource
        {
            OnStrip = (_, _, _, onFrame, ct) =>
            {
                call++;
                if (call == 1) return WaitCancelledAsync(firstCancelled, ct);
                return Task.FromResult("base-b.jpg");
            },
            OnWave = (_, _, _, _) => Task.FromResult(new WaveformData { HasAudio = true, Peaks = [1, 2, 3], PeaksPerSecond = 10 }),
        };
        var host = new FakeHost();
        var session = new TimelineVisualSession(source, host, TimeSpan.Zero);
        session.Begin(Input);
        session.Begin(Input with { Fingerprint = "fp-b" });
        Assert.IsTrue(await firstCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(2, source.StripCalls);
        Assert.AreEqual(TimelineVisualStripPhase.Ready, session.Snapshot.StripPhase);
        Assert.AreEqual(("base-b.jpg", 0.0, 12.0), host.Strips[^1]);
    }

    [TestMethod]
    public void SetEnabledStopsWorkWhenOffAndRestartsWhenOn()
    {
        int stripCall = 0;
        var source = new FakeSource
        {
            OnStrip = (_, _, _, _, ct) =>
            {
                stripCall++;
                if (stripCall == 1) return WaitCancelledAsync(null, ct);
                return Task.FromResult("restarted.jpg");
            },
            OnWave = (_, _, _, _) => Task.FromResult(new WaveformData { HasAudio = false, Peaks = [] }),
        };
        var host = new FakeHost();
        var session = new TimelineVisualSession(source, host, TimeSpan.Zero);
        session.Begin(Input);
        Assert.AreEqual(TimelineVisualStripPhase.Loading, session.Snapshot.StripPhase);

        session.SetEnabled(showThumbnails: false, showWaveform: true);
        var off = session.Snapshot;
        Assert.IsFalse(off.ShowThumbnails);
        Assert.AreEqual(TimelineVisualStripPhase.Disabled, off.StripPhase);
        Assert.IsTrue(host.ClearStripCalls >= 1);

        session.SetEnabled(showThumbnails: true, showWaveform: true);
        var on = session.Snapshot;
        Assert.AreEqual(TimelineVisualStripPhase.Ready, on.StripPhase);
        Assert.AreEqual(2, on.StripLoadCount);
        Assert.AreEqual(("restarted.jpg", 0.0, 12.0), host.Strips[^1]);
        Assert.AreEqual(TimelineVisualWavePhase.NoAudio, on.WavePhase);
    }

    [TestMethod]
    public void WaveformReportsNoAudioAndFailureStates()
    {
        var noAudioSource = new FakeSource
        {
            OnStrip = (_, _, _, _, _) => Task.FromResult("base.jpg"),
            OnWave = (_, _, _, _) => Task.FromResult(new WaveformData { HasAudio = false, Peaks = [] }),
        };
        var noAudioHost = new FakeHost();
        var noAudio = new TimelineVisualSession(noAudioSource, noAudioHost, TimeSpan.Zero);
        noAudio.Begin(Input);
        var snap = noAudio.Snapshot;
        Assert.AreEqual(TimelineVisualWavePhase.NoAudio, snap.WavePhase);
        Assert.IsTrue(snap.WaveReady);
        Assert.IsFalse(snap.WaveHasAudio);
        Assert.IsNull(noAudioHost.Waveform);

        var failedSource = new FakeSource
        {
            OnStrip = (_, _, _, _, _) => Task.FromResult("base.jpg"),
            OnWave = (_, _, _, _) => Task.FromException<WaveformData>(new InvalidOperationException("boom")),
        };
        var failedHost = new FakeHost();
        var failed = new TimelineVisualSession(failedSource, failedHost, TimeSpan.Zero);
        failed.Begin(Input);
        var failedSnap = failed.Snapshot;
        Assert.AreEqual(TimelineVisualWavePhase.Failed, failedSnap.WavePhase);
        Assert.IsTrue(failedSnap.WaveFailed);
        Assert.AreEqual("boom", failedSnap.WaveError);
        Assert.IsTrue(failedHost.ClearWaveCalls >= 2);
        Assert.AreEqual(TimelineVisualStripPhase.Ready, failedSnap.StripPhase);
    }

    [TestMethod]
    public async Task ViewportRangeStripRestoreBaseStripAndFallback()
    {
        var source = new FakeSource
        {
            OnStrip = (_, _, _, _, _) => Task.FromResult("base.jpg"),
            OnRange = (_, _, _, start, end, _) => Task.FromResult($"range_{start}_{end}.jpg"),
        };
        var host = new FakeHost();
        var session = new TimelineVisualSession(source, host, TimeSpan.Zero);
        session.Begin(Input);
        Assert.AreEqual(("base.jpg", 0.0, 12.0), host.Strips[^1]);

        await session.NotifyViewportChangedAsync(2.0, 4.0, zoomed: true);
        Assert.AreEqual((2.0, 4.0), source.RangeCalls[^1]);
        Assert.AreEqual(("range_2_4.jpg", 2.0, 4.0), host.Strips[^1]);

        await session.NotifyViewportChangedAsync(0.0, 12.0, zoomed: false);
        Assert.AreEqual(("base.jpg", 0.0, 12.0), host.Strips[^1]);

        source.OnRange = (_, _, _, _, _, _) => Task.FromException<string>(new InvalidOperationException("range failed"));
        await session.NotifyViewportChangedAsync(3.0, 6.0, zoomed: true);
        Assert.AreEqual(("base.jpg", 0.0, 12.0), host.Strips[^1]);
        Assert.AreEqual(TimelineVisualStripPhase.Ready, session.Snapshot.StripPhase);
    }

    [TestMethod]
    public async Task ViewportDebounceCancelsSupersededRequest()
    {
        var source = new FakeSource
        {
            OnStrip = (_, _, _, _, _) => Task.FromResult("base.jpg"),
            OnRange = (_, _, _, start, end, _) => Task.FromResult($"range_{start}_{end}.jpg"),
        };
        var host = new FakeHost();
        var session = new TimelineVisualSession(source, host, TimeSpan.FromMilliseconds(120));
        session.Begin(Input);
        Task first = session.NotifyViewportChangedAsync(1.0, 2.0, zoomed: true);
        Task second = session.NotifyViewportChangedAsync(2.0, 3.0, zoomed: true);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(1, source.RangeCalls.Count);
        Assert.AreEqual((2.0, 3.0), source.RangeCalls[0]);
        Assert.AreEqual(("range_2_3.jpg", 2.0, 3.0), host.Strips[^1]);
    }

    [TestMethod]
    public void ComputeTimelineHeightMatchesBandFormula()
    {
        Assert.AreEqual(48.0, TimelineVisualSession.ComputeTimelineHeight(false, false, 40));
        Assert.AreEqual(68.0, TimelineVisualSession.ComputeTimelineHeight(true, false, 40));
        Assert.AreEqual(68.0, TimelineVisualSession.ComputeTimelineHeight(false, true, 40));
        Assert.AreEqual(110.0, TimelineVisualSession.ComputeTimelineHeight(true, true, 40));
        Assert.AreEqual(150.0, TimelineVisualSession.ComputeTimelineHeight(true, true, 200));
        Assert.AreEqual(68.0, TimelineVisualSession.ComputeTimelineHeight(false, true, 5));
        Assert.AreEqual(94.0, TimelineVisualSession.ComputeTimelineHeight(true, true, 12));
    }

    private static async Task<string> WaitCancelledAsync(TaskCompletionSource<bool>? cancelled, CancellationToken ct)
    {
        using var registration = ct.Register(() => cancelled?.TrySetResult(true));
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }
        catch (OperationCanceledException)
        {
            cancelled?.TrySetResult(true);
            throw;
        }
        return "";
    }

    private static async Task<WaveformData> WaitCancelledWaveAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        return new WaveformData();
    }

    private sealed class FakeSource : ITimelineVisualSource
    {
        public Func<string, string, double, Func<int, string, Task>, CancellationToken, Task<string>>? OnStrip { get; set; }
        public Func<string, string, double, double, double, CancellationToken, Task<string>>? OnRange { get; set; }
        public Func<string, string, double, CancellationToken, Task<WaveformData>>? OnWave { get; set; }
        public List<(double Start, double End)> RangeCalls { get; } = new();
        public int StripCalls { get; private set; }
        public int WaveCalls { get; private set; }

        public Task<string> EnsureStripProgressiveAsync(string sourcePath, string fingerprint, double durationSeconds,
            Func<int, string, Task> onFrameReady, CancellationToken ct)
        {
            StripCalls++;
            return OnStrip != null ? OnStrip(sourcePath, fingerprint, durationSeconds, onFrameReady, ct) : Task.FromResult("base.jpg");
        }

        public Task<string> EnsureRangeStripAsync(string sourcePath, string fingerprint, double durationSeconds,
            double rangeStart, double rangeEnd, CancellationToken ct)
        {
            RangeCalls.Add((rangeStart, rangeEnd));
            return OnRange != null
                ? OnRange(sourcePath, fingerprint, durationSeconds, rangeStart, rangeEnd, ct)
                : Task.FromResult($"range_{rangeStart}_{rangeEnd}.jpg");
        }

        public Task<WaveformData> EnsureWaveformAsync(string sourcePath, string fingerprint, double durationSeconds, CancellationToken ct)
        {
            WaveCalls++;
            return OnWave != null ? OnWave(sourcePath, fingerprint, durationSeconds, ct) : Task.FromResult(new WaveformData());
        }
    }

    private sealed class FakeHost : ITimelineVisualHost
    {
        public List<int> Frames { get; } = new();
        public List<(string Path, double Start, double End)> Strips { get; } = new();
        public WaveformData? Waveform { get; private set; }
        public TimelineVisualSnapshot? LastState { get; private set; }
        public int ClearStripCalls { get; private set; }
        public int ClearWaveCalls { get; private set; }

        public Task<bool> LoadStripAsync(string path, double stripStart, double stripEnd)
        {
            Strips.Add((path, stripStart, stripEnd));
            return Task.FromResult(true);
        }

        public Task<bool> LoadStripFrameAsync(int index, int totalFrames, string path, double stripStart, double stripEnd)
        {
            Frames.Add(index);
            return Task.FromResult(true);
        }

        public void ClearStrip() => ClearStripCalls++;

        public Task SetWaveformAsync(WaveformData? waveform)
        {
            Waveform = waveform;
            return Task.CompletedTask;
        }

        public void ClearWaveform()
        {
            Waveform = null;
            ClearWaveCalls++;
        }

        public void ApplyState(TimelineVisualSnapshot state) => LastState = state;
    }
}
