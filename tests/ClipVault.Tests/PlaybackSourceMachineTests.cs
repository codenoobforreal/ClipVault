using ClipVault.Media;
using ClipVault.Playback;

namespace ClipVault.Tests;

/// <summary>
/// 播放源状态机纯逻辑单测：画质/有效高度映射、缓存代理切换与位置暂停恢复、代理加载失败回退原片，
/// 全程使用假播放器/假宿主与临时缓存文件，不启动 ffmpeg、libmpv 或窗口。
/// </summary>
[TestClass]
public sealed class PlaybackSourceMachineTests
{
    private const string OriginalPath = @"C:\media\unit-source.mp4";
    private static readonly string[] OriginalOnly = [OriginalPath];
    private static readonly string[] SourceOnly = [PlaybackSourceMachine.SourceKey];
    private static readonly double[] ExpectedSeek = [5.25];

    private sealed class FakePlayer : IPlaybackSourcePlayer
    {
        public string CurrentPath { get; private set; } = "";
        public double Position { get; set; }
        public bool IsPaused { get; set; }
        public bool EofReached { get; set; }
        public List<string> Loaded { get; } = [];
        public List<double> Seeks { get; } = [];

        public void LoadFile(string path)
        {
            CurrentPath = path;
            Loaded.Add(path);
        }

        public void SeekExact(double seconds) => Seeks.Add(seconds);

        public void SetPaused(bool paused) => IsPaused = paused;
    }

    private sealed class FakeHost : IPlaybackSourceHost
    {
        public bool IsClosing { get; set; }
        public bool HasFile { get; set; }
        public string SelectedQualityKey { get; set; } = PlaybackSourceMachine.SourceKey;
        public List<string> ProxyStatuses { get; } = [];
        public List<string> Statuses { get; } = [];
        public List<string> SilentQualitySelections { get; } = [];
        public List<(bool Paused, bool Ended, double? Position)> UiStates { get; } = [];
        public int BadgeUpdates { get; private set; }

        public void PostToUi(Action action) => action();

        public void SetSelectedQualitySilently(string key)
        {
            SilentQualitySelections.Add(key);
            SelectedQualityKey = key;
        }

        public void SetProxyStatus(string text) => ProxyStatuses.Add(text);

        public void SetStatus(string text) => Statuses.Add(text);

        public void SetHasFile(bool hasFile) => HasFile = hasFile;

        public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
            => UiStates.Add((paused, ended, positionSeconds));

        public void RefreshPlaybackBadge() => BadgeUpdates++;

        public void Log(string message)
        {
        }
    }

    private static PlaybackSourceMachine CreateMachine(FakeHost host, FakePlayer player, string ffmpegPath = "")
        => new(host, () => throw new InvalidOperationException("本用例不应生成代理"), ffmpegPath)
        {
            Player = player,
        };

    [TestMethod]
    public void QualityMappingAndEffectiveHeightFollowSourceResolution()
    {
        Assert.AreEqual(0, PlaybackSourceMachine.QualityToHeight(PlaybackSourceMachine.SourceKey));
        Assert.AreEqual(0, PlaybackSourceMachine.QualityToHeight("unknown"));
        Assert.AreEqual(1080, PlaybackSourceMachine.QualityToHeight("1080p"));
        Assert.AreEqual(720, PlaybackSourceMachine.QualityToHeight("720p"));
        Assert.AreEqual(480, PlaybackSourceMachine.QualityToHeight("480p"));

        var host = new FakeHost();
        var machine = CreateMachine(host, new FakePlayer());
        machine.SetOpenedMedia(OriginalPath, "fp", 10, 2160);
        Assert.AreEqual(1080, machine.EffectiveProxyHeight(1080));
        Assert.AreEqual(1080, machine.EffectiveProxyHeight(1081));

        machine.SetOpenedMedia(OriginalPath, "fp", 10, 801);
        Assert.AreEqual(800, machine.EffectiveProxyHeight(1080));
        Assert.AreEqual(720, machine.EffectiveProxyHeight(720));

        machine.SetOpenedMedia(OriginalPath, "fp", 10, 1);
        Assert.AreEqual(2, machine.EffectiveProxyHeight(1));
        Assert.AreEqual(2, machine.EffectiveProxyHeight(2));
    }

    [TestMethod]
    public void InitialLoadStartsOriginalAndPublishesPlaybackState()
    {
        var host = new FakeHost();
        var player = new FakePlayer();
        var machine = CreateMachine(host, player);

        int seq = machine.BeginOpen();
        Assert.AreEqual(1, machine.Sequence);
        Assert.IsTrue(machine.IsCurrentOpen(seq));
        machine.SetOpenedMedia(OriginalPath, "fp-initial", 12.0, 2160);
        machine.LoadOriginal();
        CollectionAssert.AreEqual(OriginalOnly, player.Loaded);

        machine.OnFileLoaded();

        Assert.IsTrue(host.HasFile);
        Assert.IsFalse(player.IsPaused);
        Assert.AreEqual(1, machine.FileLoadedSeq);
        Assert.AreEqual(OriginalPath, machine.LastLoadedPath);
        Assert.AreEqual("原片", machine.CurrentSourceLabel);
        Assert.IsFalse(machine.IsCurrentProxy);
        Assert.AreEqual("", host.Statuses[^1]);
        Assert.AreEqual((false, false, (double?)null), host.UiStates[^1]);
    }

    [TestMethod]
    public void CachedProxySwitchRestoresPositionAndPausedState()
    {
        string fingerprint = "pstest-" + Guid.NewGuid().ToString("N");
        string proxyPath = ProxyService.ProxyPath(fingerprint, 720);
        Directory.CreateDirectory(Path.GetDirectoryName(proxyPath)!);
        File.WriteAllBytes(proxyPath, new byte[2048]);
        try
        {
            var host = new FakeHost();
            var player = new FakePlayer();
            var machine = CreateMachine(host, player);
            machine.BeginOpen();
            machine.SetOpenedMedia(OriginalPath, fingerprint, 12.0, 2160);
            machine.OnFileLoaded();

            host.SelectedQualityKey = "720p";
            player.Position = 5.25;
            player.IsPaused = true;
            machine.SelectQuality("720p");

            Assert.AreEqual("720p 代理已就绪", host.ProxyStatuses[^1]);
            Assert.AreEqual(proxyPath, player.Loaded[^1]);
            Assert.AreEqual("原片", machine.CurrentSourceLabel);

            machine.OnFileLoaded();

            Assert.IsTrue(machine.IsCurrentProxy);
            Assert.AreEqual("720p 代理", machine.CurrentSourceLabel);
            Assert.AreEqual(2, machine.FileLoadedSeq);
            CollectionAssert.AreEqual(ExpectedSeek, player.Seeks);
            Assert.IsTrue(player.IsPaused);
            Assert.AreEqual((true, false, (double?)5.25), host.UiStates[^1]);
            Assert.AreEqual("", host.Statuses[^1]);
        }
        finally
        {
            if (File.Exists(proxyPath)) File.Delete(proxyPath);
        }
    }

    [TestMethod]
    public void ProxyLoadFailureFallsBackToOriginal()
    {
        string fingerprint = "pstest-" + Guid.NewGuid().ToString("N");
        string proxyPath = ProxyService.ProxyPath(fingerprint, 720);
        Directory.CreateDirectory(Path.GetDirectoryName(proxyPath)!);
        File.WriteAllBytes(proxyPath, new byte[2048]);
        try
        {
            var host = new FakeHost();
            var player = new FakePlayer();
            var machine = CreateMachine(host, player);
            machine.BeginOpen();
            machine.SetOpenedMedia(OriginalPath, fingerprint, 12.0, 2160);
            machine.OnFileLoaded();
            host.SelectedQualityKey = "720p";
            machine.SelectQuality("720p");
            Assert.AreEqual(proxyPath, player.Loaded[^1]);

            bool handled = machine.OnFileLoadFailed("proxy load error");

            Assert.IsTrue(handled);
            Assert.AreEqual(PlaybackSourceMachine.SourceKey, host.SelectedQualityKey);
            CollectionAssert.AreEqual(SourceOnly, host.SilentQualitySelections);
            Assert.AreEqual("代理加载失败，已回退原片", host.ProxyStatuses[^1]);
            StringAssert.Contains(host.Statuses[^1], "proxy load error");
            Assert.IsFalse(machine.IsCurrentProxy);
            Assert.AreEqual("原片", machine.CurrentSourceLabel);
            Assert.AreEqual(OriginalPath, player.Loaded[^1]);

            machine.OnFileLoaded();

            Assert.AreEqual("原片", machine.CurrentSourceLabel);
            Assert.IsFalse(machine.IsCurrentProxy);
            Assert.AreEqual(0, player.Seeks.Count);
            Assert.IsFalse(player.IsPaused);
            Assert.AreEqual((false, false, (double?)0), host.UiStates[^1]);
        }
        finally
        {
            if (File.Exists(proxyPath)) File.Delete(proxyPath);
        }
    }

    [TestMethod]
    public void NonProxyLoadFailureIsNotHandled()
    {
        var host = new FakeHost();
        var player = new FakePlayer();
        var machine = CreateMachine(host, player);
        machine.BeginOpen();
        machine.SetOpenedMedia(OriginalPath, "fp-failure", 12.0, 2160);
        machine.OnFileLoaded();

        Assert.IsFalse(machine.OnFileLoadFailed("original failed"));
        Assert.AreEqual(0, host.SilentQualitySelections.Count);
    }

    [TestMethod]
    public void ProxySelectionWithoutFfmpegReportsMissingTool()
    {
        var host = new FakeHost();
        var player = new FakePlayer();
        var machine = CreateMachine(host, player, ffmpegPath: "");
        machine.BeginOpen();
        machine.SetOpenedMedia(OriginalPath, "pstest-" + Guid.NewGuid().ToString("N"), 12.0, 2160);
        machine.LoadOriginal();
        machine.OnFileLoaded();
        host.SelectedQualityKey = "720p";

        machine.SelectQuality("720p");

        Assert.AreEqual("未找到 ffmpeg，无法生成代理", host.ProxyStatuses[^1]);
        Assert.IsFalse(machine.HasActiveProxyJob);
        Assert.AreEqual(OriginalPath, player.Loaded[^1]);
    }

    [TestMethod]
    public void BeginOpenInvalidatesPreviousSequenceAndDurationBackfillOnlyOnce()
    {
        var host = new FakeHost();
        var machine = CreateMachine(host, new FakePlayer());

        int first = machine.BeginOpen();
        int second = machine.BeginOpen();
        Assert.AreEqual(2, second);
        Assert.IsFalse(machine.IsCurrentOpen(first));
        Assert.IsTrue(machine.IsCurrentOpen(second));

        machine.SetOpenedMedia(OriginalPath, "fp-duration", duration: 0, sourceVideoHeight: 1080);
        Assert.IsTrue(machine.UpdateDurationIfUnset(8.5));
        Assert.AreEqual(8.5, machine.Duration);
        Assert.IsFalse(machine.UpdateDurationIfUnset(20));
        Assert.AreEqual(8.5, machine.Duration);
    }
}
