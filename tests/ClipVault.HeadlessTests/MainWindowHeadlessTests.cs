using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using ClipVault.ViewModels;
using ClipVault.Views;

namespace ClipVault.HeadlessTests;

/// <summary>
/// 主窗口 Headless 测试：真实 XAML + 编译绑定 + 输入模拟，覆盖播控派生状态与快捷键路由，
/// 不需要真实窗口、libmpv 或 GPU。
/// </summary>
public sealed class MainWindowHeadlessTests
{
    [AvaloniaFact]
    public void PlayPauseButtonReflectsSingleOwnerPlaybackState()
    {
        var window = new MainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var vm = Assert.IsType<MainViewModel>(window.DataContext);
            var button = window.FindControl<Button>("PlayPauseButton");
            Assert.NotNull(button);
            Assert.False(button!.IsEnabled);
            Assert.Equal("播放", button.Content);

            vm.HasFile = true;
            vm.ApplyPlaybackState(paused: false, ended: false, positionSeconds: 12.5);
            Dispatcher.UIThread.RunJobs();
            Assert.True(button.IsEnabled);
            Assert.Equal("暂停", button.Content);

            vm.ApplyPlaybackState(paused: true, ended: false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("播放", button.Content);

            vm.ApplyPlaybackState(paused: true, ended: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("重播", button.Content);

            vm.ApplyPlaybackState(paused: false, ended: false);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("暂停", button.Content);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void QualityComboBoxBindsOptionsAndSelection()
    {
        var window = new MainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var vm = Assert.IsType<MainViewModel>(window.DataContext);
            var qualityBox = window.FindControl<ComboBox>("QualityBox");
            Assert.NotNull(qualityBox);
            Assert.Equal(vm.QualityOptions.Count, qualityBox!.ItemCount);
            Assert.Same(vm.SelectedQuality, qualityBox.SelectedItem);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CtrlLTogglesLibraryViewWithSimulatedKeyboardInput()
    {
        var window = new MainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var playerRoot = window.FindControl<Grid>("PlayerRoot");
            var libraryView = window.FindControl<LibraryView>("LibraryView");
            Assert.NotNull(playerRoot);
            Assert.NotNull(libraryView);
            // 无启动参数时默认进入媒体库视图（PlayerRoot 隐藏、LibraryView 可见）
            Assert.False(playerRoot!.IsVisible);
            Assert.True(libraryView!.IsVisible);

            window.Activate();
            window.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, "l");
            window.KeyRelease(Key.L, RawInputModifiers.Control, PhysicalKey.L, "l");
            Dispatcher.UIThread.RunJobs();
            Assert.True(playerRoot.IsVisible);
            Assert.False(libraryView.IsVisible);

            window.KeyPress(Key.L, RawInputModifiers.Control, PhysicalKey.L, "l");
            window.KeyRelease(Key.L, RawInputModifiers.Control, PhysicalKey.L, "l");
            Dispatcher.UIThread.RunJobs();
            Assert.False(playerRoot.IsVisible);
            Assert.True(libraryView.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
