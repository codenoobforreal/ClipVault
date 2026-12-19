using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>播放源状态机 + 假代理服务：按需生成代理、切换回原片、生成失败自动回退（不启动真实 ffmpeg）。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class PlaybackSourceMachineProxyTests
{
    private const string OriginalPath = @"C:\media\fake-source.mp4";

    [TestMethod]
    public Task PlaybackSourceMachineGeneratesSwitchBackAndFallsBackOnProxyFailure() =>
        TestPaths.WithMediaDirAsync("machine-proxy", ["machinesrc", "machinefail"], async (dir, fps) =>
    {
        string proxyFp = fps[0];
        string failFp = fps[1];
        string proxyPath = ProxyService.ProxyPath(fps[0], 480);
        string ffmpeg = TestPaths.NewFile(dir, "ffmpeg.exe");
        var proxyOk = new ProxyService(ffmpeg, TestFakes.Run((call, _) => TestFakes.Write(call, new byte[4096])));
        var host = new FakeSourceHost();
        var player = new FakeSourcePlayer();
        var machine = new PlaybackSourceMachine(host, () => proxyOk, ffmpeg) { Player = player };
        machine.BeginOpen();
        machine.SetOpenedMedia(OriginalPath, proxyFp, 12.0, 1080);
        machine.LoadOriginal();
        machine.OnFileLoaded();
        Assert.IsTrue(host.HasFile);
        Assert.AreEqual(1, machine.FileLoadedSeq);
        Assert.AreEqual(OriginalPath, machine.LastLoadedPath);
        Assert.AreEqual("原片", machine.CurrentSourceLabel);
        Assert.IsFalse(machine.IsCurrentProxy);

        player.Position = 3.0;
        player.SetPaused(true);
        host.SelectedQualityKey = "480p";
        machine.SelectQuality("480p");
        Assert.IsTrue(await SelfTestSupport.WaitUntilAsync(() => player.Loaded.Count >= 2, 8000, 20));
        machine.OnFileLoaded();
        Assert.AreEqual(proxyPath, player.Loaded[1]);
        Assert.AreEqual("480p 代理", machine.CurrentSourceLabel);
        Assert.IsTrue(machine.IsCurrentProxy);
        Assert.AreEqual(1, player.Seeks.Count);
        Assert.AreEqual(3.0, player.Seeks[0], 1e-9);
        Assert.IsTrue(player.IsPaused);
        Assert.IsTrue(host.ProxyStatuses.Contains("480p 代理已就绪"));
        Assert.IsFalse(machine.HasActiveProxyJob);

        host.SelectedQualityKey = "source";
        machine.SelectQuality("source");
        Assert.IsTrue(player.Loaded.Count >= 3);
        machine.OnFileLoaded();
        Assert.AreEqual(OriginalPath, player.Loaded[2]);
        Assert.AreEqual("原片", machine.CurrentSourceLabel);
        Assert.IsFalse(machine.IsCurrentProxy);
        Assert.AreEqual(2, player.Seeks.Count);
        Assert.AreEqual(3.0, player.Seeks[1], 1e-9);
        Assert.IsTrue(player.IsPaused);

        var proxyFail = new ProxyService(ffmpeg, TestFakes.Run(TestFakes.Fail(1, "simulated proxy failure", "ffmpeg")));
        var failHost = new FakeSourceHost();
        var failPlayer = new FakeSourcePlayer();
        var failing = new PlaybackSourceMachine(failHost, () => proxyFail, ffmpeg) { Player = failPlayer };
        failing.BeginOpen();
        failing.SetOpenedMedia(OriginalPath, failFp, 12.0, 1080);
        failing.LoadOriginal();
        failing.OnFileLoaded();
        failHost.SelectedQualityKey = "720p";
        failing.SelectQuality("720p");
        Assert.IsTrue(await SelfTestSupport.WaitUntilAsync(() => failHost.SilentQualitySelections.Count > 0, 8000, 20));
        Assert.AreEqual("source", failHost.SelectedQualityKey);
        Assert.IsTrue(failHost.ProxyStatuses.Contains("代理生成失败，已回退原片"));
        Assert.IsTrue(failHost.Statuses.Any(s => s.Contains("代理生成失败：") && s.Contains("simulated proxy failure")));
        Assert.AreEqual(1, failPlayer.Loaded.Count);
        Assert.AreEqual("原片", failing.CurrentSourceLabel);
        Assert.IsFalse(failing.IsCurrentProxy);
        Assert.IsFalse(failing.HasActiveProxyJob);
    });
}
