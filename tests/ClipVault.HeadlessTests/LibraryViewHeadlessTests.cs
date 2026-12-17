using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ClipVault.Library;
using ClipVault.Views;

namespace ClipVault.HeadlessTests;

/// <summary>
/// 媒体库视图 Headless 测试：界面编译绑定、双向文本输入与可见性派生，不依赖窗口壳与数据库。
/// </summary>
public sealed class LibraryViewHeadlessTests
{
    [AvaloniaFact]
    public void FilterKeywordInputFlowsBothWaysBetweenTextBoxAndViewModel()
    {
        var view = new LibraryView();
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var vm = view.Workspace.ViewModel;
            var box = view.FindControl<TextBox>("FilterKeywordBox");
            Assert.NotNull(box);

            window.Activate();
            box!.Focus();
            window.KeyTextInput("测试ABC");
            Assert.Equal("测试ABC", box.Text);
            Assert.Equal("测试ABC", vm.FilterKeyword);

            vm.FilterKeyword = "来自视图模型";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("来自视图模型", box.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void VisibilityBindingsFollowViewModelState()
    {
        var view = new LibraryView();
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var vm = view.Workspace.ViewModel;
            var loadMore = view.FindControl<Button>("LoadMoreButton");
            var emptyHint = view.FindControl<TextBlock>("EmptyHintTextBlock");
            Assert.NotNull(loadMore);
            Assert.NotNull(emptyHint);
            Assert.False(loadMore!.IsVisible);
            Assert.True(emptyHint!.IsVisible);

            vm.HasMore = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(loadMore.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PendingEntryShowsLinkButtonInsteadOfPlaybackButtons()
    {
        var view = new LibraryView();
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var vm = view.Workspace.ViewModel;
            vm.LoadEntries(
                [new LibraryEntry { Id = 7, Title = "未知视频001", FileStatus = LibraryStore.StatusPending }],
                7);
            Dispatcher.UIThread.RunJobs();

            var link = view.FindControl<Button>("LinkFileButton");
            var play = view.FindControl<Button>("PlayInAppButton");
            var newEntry = view.FindControl<Button>("NewEntryButton");
            Assert.NotNull(link);
            Assert.NotNull(play);
            Assert.NotNull(newEntry);
            Assert.True(link!.IsVisible);
            Assert.False(play!.IsVisible);
            Assert.True(newEntry!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
