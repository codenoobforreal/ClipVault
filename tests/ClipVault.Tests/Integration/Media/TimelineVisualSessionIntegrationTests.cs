using System.Diagnostics;
using ClipVault.Editing;
using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>可视化会话 + 真实 ThumbnailService/WaveformService + 假媒体进程：整片渐进条、声波、区间条与开关。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class TimelineVisualSessionIntegrationTests
{
    [TestMethod]
    public Task RealVisualServicesWithFakeProcessDriveSessionToReadyAndRangeStrip() =>
        TestPaths.WithMediaDirAsync("visual-session", "vissess", async (dir, fp) =>
        {
            string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
            string video = TestPaths.NewFile(dir, "video.mp4");
            var fake = TestFakes.Run((call, _) =>
            {
                if (call.Args.Contains("-filter_complex") || call.Args.Any(a => a.Contains("tile=", StringComparison.Ordinal)))
                    return TestFakes.Write(call, new byte[900]);
                if (call.Args.Contains("-f") && call.Args.Contains("s16le"))
                    return TestFakes.Write(call, new byte[4000]);
                return TestFakes.Write(call, new byte[800]);
            });
            var source = new TimelineVisualSource(ffmpeg, fake);
            var host = new RecordingHost();
            var session = new TimelineVisualSession(source, host, TimeSpan.Zero);
            session.Begin(new TimelineVisualInput(video, fp, 12.0));
            await WaitUntilAsync(() => session.Snapshot.StripPhase == TimelineVisualStripPhase.Ready && session.Snapshot.WaveReady);
            Assert.AreEqual(ThumbnailService.StripFrames, host.FrameCount);
            Assert.IsTrue(host.FramesAllExisted, "渐进帧回调时帧文件必须存在");
            Assert.AreEqual(ThumbnailService.StripPath(fp), host.LastStripPath);
            Assert.AreEqual((0.0, 12.0), (host.LastStripStart, host.LastStripEnd));
            Assert.AreEqual(ThumbnailService.StripFrames, session.Snapshot.StripFramesShown);
            Assert.IsTrue(host.Waveform is { HasPeaks: true });
            Assert.AreEqual(TimelineVisualWavePhase.Ready, session.Snapshot.WavePhase);

            await session.NotifyViewportChangedAsync(2.0, 5.0, zoomed: true);
            Assert.AreEqual(ThumbnailService.RangeStripPath(fp, 2.0, 5.0), host.LastStripPath);
            Assert.AreEqual((2.0, 5.0), (host.LastStripStart, host.LastStripEnd));
            Assert.IsTrue(File.Exists(host.LastStripPath));

            session.SetEnabled(showThumbnails: false, showWaveform: false);
            var snap = session.Snapshot;
            Assert.AreEqual(TimelineVisualStripPhase.Disabled, snap.StripPhase);
            Assert.AreEqual(TimelineVisualWavePhase.Disabled, snap.WavePhase);
            Assert.IsTrue(host.ClearStripCalls > 0, "关闭缩略图应清空时间轴");
            Assert.IsTrue(host.ClearWaveCalls > 0, "关闭声波应清空声波带");
        });

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > 5000) Assert.Fail("等待可视化会话就绪超时");
            await Task.Delay(10);
        }
    }

    private sealed class RecordingHost : ITimelineVisualHost
    {
        public int FrameCount { get; private set; }
        public bool FramesAllExisted { get; private set; } = true;
        public string LastStripPath { get; private set; } = "";
        public double LastStripStart { get; private set; }
        public double LastStripEnd { get; private set; }
        public WaveformData? Waveform { get; private set; }
        public int ClearStripCalls { get; private set; }
        public int ClearWaveCalls { get; private set; }

        public Task<bool> LoadStripAsync(string path, double stripStart, double stripEnd)
        {
            LastStripPath = path;
            LastStripStart = stripStart;
            LastStripEnd = stripEnd;
            return Task.FromResult(File.Exists(path));
        }

        public Task<bool> LoadStripFrameAsync(int index, int totalFrames, string path, double stripStart, double stripEnd)
        {
            FrameCount++;
            bool exists = File.Exists(path) && new FileInfo(path).Length > 0;
            if (!exists) FramesAllExisted = false;
            return Task.FromResult(exists);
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

        public void ApplyState(TimelineVisualSnapshot state)
        {
            _ = state;
        }
    }
}
