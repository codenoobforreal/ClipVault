using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>壳层导航矩阵：媒体库 / 播放页 / 剪辑台之间的显式跳转、来源页返回与画质档位可见性。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class ShellNavigatorTests
{
    [TestMethod]
    public void StartsAtLibraryWithoutVideoAndQualityPickerHidden()
    {
        var nav = new ShellNavigator();
        Assert.AreEqual(ShellPage.Library, nav.Page);
        Assert.IsFalse(nav.HasVideo);
        Assert.IsFalse(nav.ShowQualityPicker);
        var events = new List<ShellPage>();
        nav.Changed += events.Add;
        Assert.IsFalse(nav.RequestPlayer(), "未加载视频时顶栏播放页不可进入");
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
        Assert.AreEqual(ShellPage.Player, nav.Page, "剪辑台里点应用内播放应落到播放页");
        Assert.IsTrue(nav.HasVideo);
        Assert.IsTrue(nav.ShowQualityPicker);
    }

    [TestMethod]
    public void LibraryButtonNeverTogglesBackToPlayerAndHidesQualityPicker()
    {
        var nav = new ShellNavigator();
        nav.OpenVideoInPlayer();
        var events = new List<ShellPage>();
        nav.Changed += events.Add;
        Assert.IsTrue(nav.GoLibrary());
        Assert.AreEqual(ShellPage.Library, nav.Page);
        Assert.IsFalse(nav.ShowQualityPicker, "媒体库不显示画质档位");
        Assert.IsFalse(nav.GoLibrary(), "已在媒体库时再点媒体库不跳转");
        Assert.IsTrue(nav.HasVideo, "已加载视频保留给顶栏播放页显式返回");
        Assert.IsTrue(nav.RequestPlayer());
        Assert.AreEqual(ShellPage.Player, nav.Page);
        Assert.IsFalse(nav.RequestPlayer(), "已在播放页时再点播放页不跳转");
        CollectionAssert.AreEqual(new[] { ShellPage.Library, ShellPage.Player }, events);
    }

    [TestMethod]
    public void EditExitReturnsToOriginPageAndDoesNotToggleEdit()
    {
        var nav = new ShellNavigator();
        // 从媒体库进剪辑台 → 退出回媒体库
        nav.OpenEntryInEdit();
        Assert.AreEqual(ShellPage.Edit, nav.Page);
        Assert.AreEqual(ShellPage.Library, nav.EditReturnPage);
        Assert.IsFalse(nav.RequestEdit(), "已在剪辑台时再点剪辑台不跳转/不退出");
        Assert.IsTrue(nav.ShowQualityPicker);
        Assert.IsTrue(nav.ExitEdit());
        Assert.AreEqual(ShellPage.Library, nav.Page);

        // 从播放页进剪辑台 → 退出回播放页
        nav.OpenVideoInPlayer();
        Assert.IsTrue(nav.RequestEdit());
        Assert.AreEqual(ShellPage.Player, nav.EditReturnPage);
        Assert.IsTrue(nav.ExitEdit());
        Assert.AreEqual(ShellPage.Player, nav.Page);

        // 从媒体库点顶栏剪辑台（带视频状态）→ 退出回媒体库
        nav.GoLibrary();
        Assert.IsTrue(nav.RequestEdit());
        Assert.AreEqual(ShellPage.Library, nav.EditReturnPage);
        Assert.IsTrue(nav.ExitEdit());
        Assert.AreEqual(ShellPage.Library, nav.Page);
    }

    [TestMethod]
    public void LibraryFromEditReturnsToLibraryAndClearsReturnPage()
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
    public void TopBarPlayerWithoutVideoIsRejectedFromAnyPage()
    {
        var nav = new ShellNavigator();
        nav.RequestEdit();
        Assert.IsFalse(nav.RequestPlayer());
        Assert.AreEqual(ShellPage.Edit, nav.Page, "无视频时拒绝进入播放页，页面不变");
        nav.GoLibrary();
        Assert.IsFalse(nav.RequestPlayer());
        Assert.AreEqual(ShellPage.Library, nav.Page);
    }

    [TestMethod]
    public void EmptyEditBenchAllowsLoadingVideoAndStayingInEdit()
    {
        var nav = new ShellNavigator();
        nav.RequestEdit();
        Assert.IsFalse(nav.HasVideo);
        Assert.IsTrue(nav.ShowQualityPicker, "空剪辑台仍显示画质档位入口");
        nav.MarkVideoLoadedInEdit();
        Assert.IsTrue(nav.HasVideo);
        Assert.AreEqual(ShellPage.Edit, nav.Page);
    }
}
