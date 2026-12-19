using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>播控 UI 状态单所有者：PlayPauseLabel 只由 IsPaused/IsEnded 派生，综合状态一次写入。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class MainViewModelTests
{
    [TestMethod]
    public void DefaultStateIsPausedAndShowsPlay()
    {
        var vm = new MainViewModel();
        Assert.AreEqual((true, false, "播放"), (vm.IsPaused, vm.IsEnded, vm.PlayPauseLabel));
    }

    [TestMethod]
    [DataRow(true, false, "播放")]
    [DataRow(false, false, "暂停")]
    [DataRow(true, true, "重播")]
    [DataRow(false, true, "重播")]
    public void ApplyPlaybackStateDerivesPlayPauseLabel(bool paused, bool ended, string expected)
    {
        var vm = new MainViewModel();
        vm.ApplyPlaybackState(paused, ended);
        Assert.AreEqual((expected, paused, ended), (vm.PlayPauseLabel, vm.IsPaused, vm.IsEnded));
    }

    [TestMethod]
    public void ApplyPlaybackStateNotifiesPausedDerivedLabelPositionAndTime()
    {
        var (vm, raised) = Observed();
        vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 12.5);
        CollectionAssert.AreEqual(new[] { nameof(MainViewModel.IsPaused), nameof(MainViewModel.PlayPauseLabel),
            nameof(MainViewModel.PositionSeconds), nameof(MainViewModel.TimeText) }, raised);
        Assert.AreEqual("00:12.50 / --:--", vm.TimeText);
    }

    [TestMethod]
    public void ApplyPlaybackStateWithSameValuesRaisesNoNotifications()
    {
        var (vm, raised) = Observed(includeNull: true);
        vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 5);
        raised.Clear();
        vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 5);
        Assert.AreEqual((0, "暂停"), (raised.Count, vm.PlayPauseLabel));
    }

    [TestMethod]
    public void ResetForNewFileClearsEndedStateAndPosition()
    {
        var vm = new MainViewModel { DurationSeconds = 12.0 };
        vm.ApplyPlaybackState(paused: true, ended: true, positionSeconds: 12.0);
        vm.ResetForNewFile(12.0);
        Assert.AreEqual((true, false, "播放", 0.0, "00:00.00 / 00:12.00"), (vm.IsPaused, vm.IsEnded, vm.PlayPauseLabel, vm.PositionSeconds, vm.TimeText));
    }

    [TestMethod]
    public void FeedbackChannelsWriteOnlyTheirOwnProperty()
    {
        var (vm, raised) = Observed();
        vm.ReportStatus("状态栏");
        vm.ReportProxyStatus("代理就绪");
        vm.ReportExportFeedback("导出完成");
        vm.ReportBlockingNotice("缺少 ffmpeg");
        Assert.AreEqual(("状态栏", "代理就绪", "导出完成", "缺少 ffmpeg"), (vm.StatusText, vm.ProxyStatusText, vm.ExportStatusText, vm.NoticeText));
        Assert.IsTrue(vm.HasNotice);
        CollectionAssert.AreEqual(new[] { nameof(MainViewModel.StatusText), nameof(MainViewModel.ProxyStatusText),
            nameof(MainViewModel.ExportStatusText), nameof(MainViewModel.NoticeText), nameof(MainViewModel.HasNotice) }, raised);
    }

    [TestMethod]
    public void VolumePropertiesClampAndDeriveTextAndEffectiveMute()
    {
        var (vm, raised) = Observed();
        Assert.AreEqual(("100%", false, false, "静音 (M)"), (vm.VolumeText, vm.IsMuted, vm.IsEffectivelyMuted, vm.MuteTooltip));
        vm.VolumePercent = 40;
        Assert.AreEqual(("40%", false), (vm.VolumeText, vm.IsEffectivelyMuted));
        ContainsAll(raised, nameof(MainViewModel.VolumePercent), nameof(MainViewModel.VolumeText), nameof(MainViewModel.IsEffectivelyMuted));
        raised.Clear();
        vm.IsMuted = true;
        Assert.AreEqual((true, "取消静音 (M)"), (vm.IsEffectivelyMuted, vm.MuteTooltip));
        ContainsAll(raised, nameof(MainViewModel.IsMuted), nameof(MainViewModel.IsEffectivelyMuted), nameof(MainViewModel.MuteTooltip));
        vm.IsMuted = false;
        vm.VolumePercent = 0;
        Assert.AreEqual(("0%", true), (vm.VolumeText, vm.IsEffectivelyMuted));
        vm.VolumePercent = 250;
        Assert.AreEqual(100, vm.VolumePercent);
        vm.VolumePercent = -10;
        Assert.AreEqual(0, vm.VolumePercent);
        vm.VolumePercent = double.NaN;
        Assert.AreEqual(0, vm.VolumePercent);
        vm.VolumePercent = 70;
        raised.Clear();
        vm.VolumePercent = 70;
        Assert.AreEqual(0, raised.Count);
    }

    [TestMethod]
    public void FormatTimeHandlesHoursMinutesAndNegativeValues()
        => Assert.AreEqual(("00:00.00", "01:05.20", "1:01:01"), (MainViewModel.FormatTime(-1), MainViewModel.FormatTime(65.2), MainViewModel.FormatTime(3661)));

    private static (MainViewModel Vm, List<string?> Raised) Observed(bool includeNull = false)
    {
        var vm = new MainViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (includeNull || e.PropertyName != null)
                raised.Add(e.PropertyName);
        };
        return (vm, raised);
    }

    private static void ContainsAll(List<string?> raised, params string[] names)
        => Array.ForEach(names, name => CollectionAssert.Contains(raised, name));
}
