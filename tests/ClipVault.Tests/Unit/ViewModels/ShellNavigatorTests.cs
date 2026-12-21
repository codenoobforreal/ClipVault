using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>壳层导航矩阵：应用以媒体库为根，条目操作进播放页/剪辑台、来源页返回与画质档位可见性。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class ShellNavigatorTests
{
    [TestMethod]
    public void AppRootsAtLibraryWithoutVideoAndQualityPickerHidden()
    {
        var nav = new ShellNavigator();
        Assert.AreEqual(ShellPage.Library, nav.Page);
        Assert.IsFalse(nav.HasVideo);
        Assert.IsFalse(nav.ShowQualityPicker);
        var events = new List<ShellPage>();
        nav.Changed += events.Add;
        Assert.IsFalse(nav.ExitEdit(), "不在剪辑台时退出无操作");
        Assert.AreEqual(ShellPage.Library, nav.Page);
        Assert.AreEqual(0, events.Count);
    }

    [TestMethod]
    public void OpeningEntryInPlayerAlwaysShowsPlayerPageNotEdit()
    {
        var nav = new ShellNavigator();
        nav.RequestEdit(); // 空剪辑台
        Assert.AreEqual(ShellPage.Edit, nav.Page);
        Assert.AreEqual(ShellPage.Library, nav.EditReturnPage);
        nav.OpenVideoInPlayer();
        Assert.AreEqual(ShellPage.Player, nav.Page, "剪辑台里走应用内播放应落到播放页");
        Assert.IsTrue(nav.HasVideo);
        Assert.IsTrue(nav.ShowQualityPicker);
    }

    [TestMethod]
    public void ReturningToLibraryShowsLibraryAndHidesQualityPicker()
    {
        var nav = new ShellNavigator();
        nav.OpenVideoInPlayer();
        var events = new List<ShellPage>();
        nav.Changed += events.Add;
        Assert.IsTrue(nav.GoLibrary());
        Assert.AreEqual(ShellPage.Library, nav.Page);
        Assert.IsFalse(nav.ShowQualityPicker, "媒体库不显示画质档位");
        Assert.IsFalse(nav.GoLibrary(), "已在媒体库时再返回不跳转");
        Assert.IsTrue(nav.HasVideo, "已加载视频保留，供媒体库「播放选中」同条目继续播放");
        nav.OpenVideoInPlayer();
        Assert.AreEqual(ShellPage.Player, nav.Page);
        CollectionAssert.AreEqual(new[] { ShellPage.Library, ShellPage.Player }, events);
    }

    [TestMethod]
    public void EditExitReturnsToOriginPageAndDoesNotToggleEdit()
    {
        var nav = new ShellNavigator();
        nav.OpenEntryInEdit();
        Assert.AreEqual(ShellPage.Edit, nav.Page);
        Assert.AreEqual(ShellPage.Library, nav.EditReturnPage);
        Assert.IsFalse(nav.RequestEdit(), "已在剪辑台时再点剪辑不跳转/不退出");
        Assert.IsTrue(nav.ShowQualityPicker);
        Assert.IsTrue(nav.ExitEdit());
        Assert.AreEqual(ShellPage.Library, nav.Page);

        nav.OpenVideoInPlayer();
        Assert.IsTrue(nav.RequestEdit());
        Assert.AreEqual(ShellPage.Player, nav.EditReturnPage);
        Assert.IsTrue(nav.ExitEdit());
        Assert.AreEqual(ShellPage.Player, nav.Page);
    }

    [TestMethod]
    public void ReturnToLibraryFromEditClearsEditReturnPage()
    {
        var nav = new ShellNavigator();
        nav.OpenVideoInPlayer();
        nav.RequestEdit();
        Assert.AreEqual(ShellPage.Player, nav.EditReturnPage);
        Assert.IsTrue(nav.GoLibrary());
        Assert.AreEqual(ShellPage.Library, nav.Page);
        Assert.AreEqual(ShellPage.Library, nav.EditReturnPage);
        Assert.IsFalse(nav.ExitEdit());
        Assert.AreEqual(ShellPage.Library, nav.Page);
    }

    [TestMethod]
    public void SwitchingToAnotherEntryInPlayerStaysOnPlayerPage()
    {
        var nav = new ShellNavigator();
        nav.OpenVideoInPlayer();
        nav.GoLibrary();
        Assert.IsTrue(nav.HasVideo);
        nav.RequestEdit();
        nav.OpenVideoInPlayer();
        Assert.AreEqual(ShellPage.Player, nav.Page);
        Assert.AreEqual(ShellPage.Library, nav.EditReturnPage);
    }

    [TestMethod]
    public void EmptyEditBenchAllowsLoadingVideoAndStayingInEdit()
    {
        var nav = new ShellNavigator();
        nav.RequestEdit();
        Assert.IsFalse(nav.HasVideo);
        Assert.IsTrue(nav.ShowQualityPicker, "空剪辑台仍显示画质档位");
        nav.MarkVideoLoadedInEdit();
        Assert.IsTrue(nav.HasVideo);
        Assert.AreEqual(ShellPage.Edit, nav.Page);
    }
}
