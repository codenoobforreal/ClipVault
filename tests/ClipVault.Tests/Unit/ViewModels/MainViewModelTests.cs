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
        Assert.IsTrue(vm.IsPaused);
        Assert.IsFalse(vm.IsEnded);
        Assert.AreEqual("播放", vm.PlayPauseLabel);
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
        Assert.AreEqual(expected, vm.PlayPauseLabel);
        Assert.AreEqual(paused, vm.IsPaused);
        Assert.AreEqual(ended, vm.IsEnded);
    }

    [TestMethod]
    public void ApplyPlaybackStateNotifiesPausedDerivedLabelPositionAndTime()
    {
        var vm = new MainViewModel();
        var raised = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) raised.Add(e.PropertyName);
        };

        vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 12.5);

        CollectionAssert.AreEqual(
            new[] { nameof(MainViewModel.IsPaused), nameof(MainViewModel.PlayPauseLabel), nameof(MainViewModel.PositionSeconds), nameof(MainViewModel.TimeText) },
            raised);
        Assert.AreEqual("00:12.50 / --:--", vm.TimeText);
    }

    [TestMethod]
    public void ApplyPlaybackStateWithSameValuesRaisesNoNotifications()
    {
        var vm = new MainViewModel();
        vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 5);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 5);

        Assert.AreEqual(0, raised.Count);
        Assert.AreEqual("暂停", vm.PlayPauseLabel);
    }

    [TestMethod]
    public void ResetForNewFileClearsEndedStateAndPosition()
    {
        var vm = new MainViewModel();
        vm.DurationSeconds = 12.0;
        vm.ApplyPlaybackState(paused: true, ended: true, positionSeconds: 12.0);

        vm.ResetForNewFile(12.0);

        Assert.IsTrue(vm.IsPaused);
        Assert.IsFalse(vm.IsEnded);
        Assert.AreEqual("播放", vm.PlayPauseLabel);
        Assert.AreEqual(0, vm.PositionSeconds);
        Assert.AreEqual("00:00.00 / 00:12.00", vm.TimeText);
    }

    [TestMethod]
    public void FeedbackChannelsWriteOnlyTheirOwnProperty()
    {
        var vm = new MainViewModel();
        var raised = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) raised.Add(e.PropertyName);
        };

        vm.ReportStatus("状态栏");
        vm.ReportProxyStatus("代理就绪");
        vm.ReportExportFeedback("导出完成");
        vm.ReportBlockingNotice("缺少 ffmpeg");

        Assert.AreEqual("状态栏", vm.StatusText);
        Assert.AreEqual("代理就绪", vm.ProxyStatusText);
        Assert.AreEqual("导出完成", vm.ExportStatusText);
        Assert.AreEqual("缺少 ffmpeg", vm.NoticeText);
        Assert.IsTrue(vm.HasNotice);
        CollectionAssert.AreEqual(
            new[] { nameof(MainViewModel.StatusText), nameof(MainViewModel.ProxyStatusText), nameof(MainViewModel.ExportStatusText), nameof(MainViewModel.NoticeText), nameof(MainViewModel.HasNotice) },
            raised);
    }

    [TestMethod]
    public void VolumePropertiesClampAndDeriveTextAndEffectiveMute()
    {
        var vm = new MainViewModel();
        var raised = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) raised.Add(e.PropertyName);
        };

        Assert.AreEqual("100%", vm.VolumeText);
        Assert.IsFalse(vm.IsMuted);
        Assert.IsFalse(vm.IsEffectivelyMuted);
        Assert.AreEqual("静音 (M)", vm.MuteTooltip);

        vm.VolumePercent = 40;
        Assert.AreEqual("40%", vm.VolumeText);
        Assert.IsFalse(vm.IsEffectivelyMuted);
        CollectionAssert.Contains(raised, nameof(MainViewModel.VolumePercent));
        CollectionAssert.Contains(raised, nameof(MainViewModel.VolumeText));
        CollectionAssert.Contains(raised, nameof(MainViewModel.IsEffectivelyMuted));

        raised.Clear();
        vm.IsMuted = true;
        Assert.IsTrue(vm.IsEffectivelyMuted);
        Assert.AreEqual("取消静音 (M)", vm.MuteTooltip);
        CollectionAssert.Contains(raised, nameof(MainViewModel.IsMuted));
        CollectionAssert.Contains(raised, nameof(MainViewModel.IsEffectivelyMuted));
        CollectionAssert.Contains(raised, nameof(MainViewModel.MuteTooltip));

        vm.IsMuted = false;
        vm.VolumePercent = 0;
        Assert.AreEqual("0%", vm.VolumeText);
        Assert.IsTrue(vm.IsEffectivelyMuted);

        vm.VolumePercent = 250;
        Assert.AreEqual(100, vm.VolumePercent);
        vm.VolumePercent = -10;
        Assert.AreEqual(0, vm.VolumePercent);
        vm.VolumePercent = double.NaN;
        Assert.AreEqual(0, vm.VolumePercent);

        vm.VolumePercent = 70;
        var again = new List<string?>();
        vm.PropertyChanged += (_, e) => again.Add(e.PropertyName);
        vm.VolumePercent = 70;
        Assert.AreEqual(0, again.Count);
    }

    [TestMethod]
    public void FormatTimeHandlesHoursMinutesAndNegativeValues()
    {
        Assert.AreEqual("00:00.00", MainViewModel.FormatTime(-1));
        Assert.AreEqual("01:05.20", MainViewModel.FormatTime(65.2));
        Assert.AreEqual("1:01:01", MainViewModel.FormatTime(3661));
    }
}
