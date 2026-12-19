using System.Text;
using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>声波图生成：经假 adapter 验证 PCM 解码参数、分桶峰值换算、无音轨缓存、损坏缓存重生成与校验/取消路径。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class WaveformServiceTests
{
    [TestMethod]
    public Task EnsureWaveformFakeAdapterExtractsPeaksCommitsAndCaches() => TestPaths.WithMediaDirAsync("waveform", "stwav", async (dir, fp) =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string cachePath = WaveformService.WaveformPath(fp);
        byte[] pcm = BuildWaveformPcm();
        var fake = TestFakes.Run((call, _) => TestFakes.Write(call, pcm));
        var data = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fp, 1.0, fake);
        Assert.AreEqual(1, fake.Calls.Count);
        var call = fake.Calls[0];
        Assert.AreEqual(ffmpeg, call.ExePath);
        var callArgs = call.Args.ToList();
        string Arg(string option)
        {
            int idx = callArgs.IndexOf(option);
            Assert.IsTrue(idx >= 0, $"缺少 {option} 参数");
            return callArgs[idx + 1];
        }
        Assert.IsTrue(callArgs.Contains("-vn"));
        Assert.AreEqual(video, Arg("-i"));
        Assert.AreEqual("1", Arg("-ac"));
        Assert.AreEqual("8000", Arg("-ar"));
        Assert.AreEqual("s16le", Arg("-f"));
        StringAssert.Contains(call.LastArg, ".part-");
        StringAssert.EndsWith(call.LastArg, ".bin");
        StringAssert.Contains(Path.GetFileName(call.LastArg), fp + "_wave.part-");
        Assert.AreNotEqual(cachePath, call.LastArg);
        byte[] expectedPeaks = [128, 128, 255, 64];
        Assert.AreEqual(cachePath, WaveformService.WaveformPath(fp));
        Assert.IsTrue(data.HasAudio);
        Assert.IsTrue(data.HasPeaks);
        Assert.AreEqual(1.0, data.DurationSeconds, 1e-9);
        Assert.AreEqual(WaveformService.PeaksPerSecond, data.PeaksPerSecond);
        CollectionAssert.AreEqual(expectedPeaks, data.Peaks);
        Assert.IsTrue(File.Exists(cachePath));
        AssertCacheFile(cachePath, 1.0, WaveformService.PeaksPerSecond, expectedPeaks);
        // 缓存命中：不再启动进程，直接返回同一份峰值
        int callsBefore = fake.Calls.Count;
        var cached = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fp, 1.0, fake);
        Assert.AreEqual(callsBefore, fake.Calls.Count);
        Assert.IsTrue(cached.HasAudio);
        Assert.IsTrue(cached.HasPeaks);
        Assert.AreEqual(1.0, cached.DurationSeconds, 1e-9);
        Assert.AreEqual(WaveformService.PeaksPerSecond, cached.PeaksPerSecond);
        CollectionAssert.AreEqual(expectedPeaks, cached.Peaks);
        Assert.IsFalse(Directory.EnumerateFiles(MediaCache.ThumbsDirectory, fp + "*.part-*").Any(), "不应残留临时输出文件");
    });

    [TestMethod]
    public Task EnsureWaveformNoAudioCachesEmptyResultAndThrowsOnRealFailure() =>
        TestPaths.WithMediaDirAsync("wavenoaudio", ["stnostream", "stsilent", "stwavefail"], async (dir, fps) =>
    {
        string fpNoStream = fps[0];
        string fpSilent = fps[1];
        string fpFail = fps[2];
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        var noStreamFake = TestFakes.Run(TestFakes.Fail(1, "Output file #0 does not contain any stream", "ffmpeg"));
        var data = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fpNoStream, 30.0, noStreamFake);
        Assert.AreEqual(1, noStreamFake.Calls.Count);
        Assert.IsFalse(data.HasAudio);
        Assert.IsFalse(data.HasPeaks);
        Assert.AreEqual(0, data.Peaks.Length);
        Assert.AreEqual(30.0, data.DurationSeconds, 1e-9);
        Assert.AreEqual(WaveformService.PeaksPerSecond, data.PeaksPerSecond);
        Assert.IsTrue(File.Exists(WaveformService.WaveformPath(fpNoStream)));
        int callsBefore = noStreamFake.Calls.Count;
        var cached = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fpNoStream, 30.0, noStreamFake);
        Assert.AreEqual(callsBefore, noStreamFake.Calls.Count);
        Assert.IsFalse(cached.HasAudio);
        Assert.IsFalse(cached.HasPeaks);
        Assert.AreEqual(0, cached.Peaks.Length);
        Assert.AreEqual(30.0, cached.DurationSeconds, 1e-9);
        // 非零退出、无输出且无 stderr：同样按无音轨处理
        var silentFake = TestFakes.Run(TestFakes.Fail(1, "", "ffmpeg"));
        var silent = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fpSilent, 5.0, silentFake);
        Assert.IsFalse(silent.HasAudio);
        Assert.AreEqual(0, silent.Peaks.Length);
        Assert.IsTrue(File.Exists(WaveformService.WaveformPath(fpSilent)));
        // 真实失败（stderr 不含无音轨字样）：抛出并带上退出码与 stderr
        var failFake = TestFakes.Run(TestFakes.Fail(7, "Invalid data found when processing input", "ffmpeg"));
        string failure = await TestFakes.CaptureInvalidOperationAsync(() => WaveformService.EnsureWaveformAsync(ffmpeg, video, fpFail, 5.0, failFake));
        StringAssert.Contains(failure, "声波图生成失败：退出码 7：");
        StringAssert.Contains(failure, "Invalid data found when processing input");
        Assert.IsFalse(File.Exists(WaveformService.WaveformPath(fpFail)));
        Assert.IsFalse(Directory.EnumerateFiles(MediaCache.ThumbsDirectory, fpFail + "*").Any(), "失败后不应残留临时文件或缓存");
    });

    [TestMethod]
    public Task EnsureWaveformRegeneratesCorruptCache() => TestPaths.WithMediaDirAsync("wavecorrupt", "stcorrupt", async (dir, fp) =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string cachePath = WaveformService.WaveformPath(fp);
        byte[] expectedPeaks = [128, 128, 255, 64];
        var fake = TestFakes.Run((call, _) => TestFakes.Write(call, BuildWaveformPcm()));
        // 过短垃圾文件：长度小于文件头，视为无效缓存并重生成
        File.WriteAllBytes(cachePath, Encoding.ASCII.GetBytes("CVWV-corrupt"));
        var first = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fp, 1.0, fake);
        Assert.AreEqual(1, fake.Calls.Count);
        CollectionAssert.AreEqual(expectedPeaks, first.Peaks);
        // 魔数正确但版本不符（9）：同样重生成
        byte[] badVersion = new byte[25];
        Encoding.ASCII.GetBytes("CVWV").CopyTo(badVersion, 0);
        badVersion[4] = 9;
        File.WriteAllBytes(cachePath, badVersion);
        var second = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fp, 1.0, fake);
        Assert.AreEqual(2, fake.Calls.Count);
        CollectionAssert.AreEqual(expectedPeaks, second.Peaks);
        // 头部完整但文件被截断（PeakCount 与实际长度不符）：同样重生成
        byte[] valid = File.ReadAllBytes(cachePath);
        File.WriteAllBytes(cachePath, valid[..^2]);
        var third = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fp, 1.0, fake);
        Assert.AreEqual(3, fake.Calls.Count);
        CollectionAssert.AreEqual(expectedPeaks, third.Peaks);
        byte[] repaired = File.ReadAllBytes(cachePath);
        Assert.AreEqual(21 + expectedPeaks.Length, repaired.Length);
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("CVWV"), repaired[..4]);
        Assert.AreEqual((byte)1, repaired[4]);
    });

    [TestMethod]
    public Task EnsureWaveformLongDurationLowersPeaksPerSecond() => TestPaths.WithMediaDirAsync("wavelong", "stlong", async (dir, fp) =>
    {
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        string cachePath = WaveformService.WaveformPath(fp);
        // 20000 秒 * 200 = 4,000,000 > MaxPeaks：每秒峰数降为 100 -> 每桶采样数 = 8000 / 100 = 80
        short[] samples = new short[160];
        samples[100] = 16384;
        var fake = TestFakes.Run((call, _) => TestFakes.Write(call, BuildS16Le(samples)));
        var data = await WaveformService.EnsureWaveformAsync(ffmpeg, video, fp, 20000.0, fake);
        Assert.AreEqual(1, fake.Calls.Count);
        Assert.IsTrue(data.HasAudio);
        Assert.AreEqual(20000.0, data.DurationSeconds, 1e-9);
        Assert.AreEqual(100, data.PeaksPerSecond);
        byte[] expectedPeaks = [0, 128];
        CollectionAssert.AreEqual(expectedPeaks, data.Peaks);
        AssertCacheFile(cachePath, 20000.0, 100, expectedPeaks);
    });

    [TestMethod]
    public Task EnsureWaveformValidatesInputsAndHonorsCancellation() => TestPaths.WithMediaDirAsync("wavevalidation", ["stcancel", "stmissing"], async (dir, fps) =>
    {
        string fpCancel = fps[0];
        string fpMissing = fps[1];
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        string video = TestPaths.NewFile(dir, "video.mp4");
        var unusedFake = new FakeMediaProcess();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => WaveformService.EnsureWaveformAsync(ffmpeg, video, "", 1.0, unusedFake));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => WaveformService.EnsureWaveformAsync("", video, fpMissing, 1.0, unusedFake));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => WaveformService.EnsureWaveformAsync(Path.Combine(dir, "missing-ffmpeg.exe"), video, fpMissing, 1.0, unusedFake));
        await Assert.ThrowsExactlyAsync<FileNotFoundException>(
            () => WaveformService.EnsureWaveformAsync(ffmpeg, Path.Combine(dir, "missing.mp4"), fpMissing, 1.0, unusedFake));
        Assert.AreEqual(0, unusedFake.Calls.Count);
        Assert.IsFalse(File.Exists(WaveformService.WaveformPath(fpMissing)));
        using var cts = new CancellationTokenSource();
        var cancelFake = TestFakes.Run((call, _) =>
        {
            File.WriteAllBytes(call.LastArg, BuildWaveformPcm());
            cts.Cancel();
            return TestFakes.Ok(tool: "ffmpeg");
        });
        bool canceled = false;
        try
        {
            await WaveformService.EnsureWaveformAsync(ffmpeg, video, fpCancel, 1.0, cancelFake, ct: cts.Token);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }
        Assert.IsTrue(canceled, "取消令牌应中止声波图生成");
        Assert.AreEqual(1, cancelFake.Calls.Count);
        Assert.IsFalse(File.Exists(WaveformService.WaveformPath(fpCancel)));
        Assert.IsFalse(Directory.EnumerateFiles(MediaCache.ThumbsDirectory, fpCancel + "*").Any(), "取消后不应残留临时文件或缓存");
    });

    /// <summary>构造 4 个峰桶的 PCM：每桶 40 采样（8000 Hz / 200 peaks/s），前 3 桶满、末桶仅 20 采样，末尾附加 1 个奇数字节。</summary>
    private static byte[] BuildWaveformPcm()
    {
        short[] samples = new short[140];
        samples[20] = 16384;
        samples[60] = -16384;
        samples[100] = 32767;
        samples[130] = 8192;
        byte[] pcm = new byte[samples.Length * 2 + 1];
        BuildS16Le(samples).CopyTo(pcm, 0);
        pcm[^1] = 0xFF;
        return pcm;
    }

    private static byte[] BuildS16Le(short[] samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            bytes[i * 2] = (byte)(samples[i] & 0xFF);
            bytes[i * 2 + 1] = (byte)((samples[i] >> 8) & 0xFF);
        }
        return bytes;
    }

    private static void AssertCacheFile(string cachePath, double duration, int rate, byte[] expectedPeaks)
    {
        using var stream = File.OpenRead(cachePath);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        CollectionAssert.AreEqual(Encoding.ASCII.GetBytes("CVWV"), reader.ReadBytes(4));
        Assert.AreEqual((byte)1, reader.ReadByte());
        Assert.AreEqual(duration, reader.ReadDouble(), 1e-9);
        Assert.AreEqual(rate, reader.ReadInt32());
        Assert.AreEqual(expectedPeaks.Length, reader.ReadInt32());
        CollectionAssert.AreEqual(expectedPeaks, reader.ReadBytes(expectedPeaks.Length));
        Assert.AreEqual(stream.Length, stream.Position);
    }
}
