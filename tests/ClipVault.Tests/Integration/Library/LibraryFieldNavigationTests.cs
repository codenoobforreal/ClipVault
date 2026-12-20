using ClipVault.Library;
using ClipVault.Verification;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>字段跳转（范围筛选结果页）、面包屑、历史栈上限与整页分页。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryFieldNavigationTests
{
    private static (LibraryWorkspace Workspace, LibraryNavigator Navigator, LibraryStore Store, FakeLibraryWorkspaceUi Ui) NewFixture(
        string prefix, Action<LibraryStore> seed)
    {
        var store = TestPaths.NewStore(prefix);
        seed(store);
        var ui = new FakeLibraryWorkspaceUi();
        var workspace = new LibraryWorkspace(ui, "", TestPaths.NewAssets());
        workspace.AttachStore(store);
        var navigator = new LibraryNavigator(workspace);
        return (workspace, navigator, store, ui);
    }

    [TestMethod]
    public async Task ScopedNavigationFiltersBrowseAndUpdatesBreadcrumbs()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-scope", s =>
        {
            s.CreateManual("S-001", "动作片", LibraryStore.ParseNameList("演员甲"), [], LibraryStore.ParseNameList("动作"));
            s.CreateManual("S-002", "喜剧片", LibraryStore.ParseNameList("演员乙"), [], LibraryStore.ParseNameList("喜剧"));
            s.CreateManual("S-003", "动作续集", LibraryStore.ParseNameList("演员甲"), [], LibraryStore.ParseNameList("动作"));
        });
        await workspace.ReloadAsync();
        var sample = store.GetAll().Single(e => e.Code == "S-001");
        long categoryId = sample.CategoryIds.Single();
        long actorId = sample.ActorIds.Single();

        await navigator.BrowseAsync();
        Assert.AreEqual(LibraryPage.Browse, navigator.Snapshot.Page);
        await navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Category(categoryId, "动作")));
        Assert.AreEqual("类别：动作", navigator.Snapshot.Title);
        Assert.AreEqual(BrowseScopeKind.Category, navigator.Snapshot.Scope.Kind);
        Assert.AreEqual(2, workspace.ViewModel.Entries.Count);
        Assert.IsTrue(workspace.ViewModel.Entries.All(e => e.Categories.Contains("动作")));
        var crumbs = navigator.Snapshot.Breadcrumbs;
        Assert.AreEqual(3, crumbs.Count);
        Assert.AreEqual("媒体库主页", crumbs[0].Label);
        Assert.AreEqual("全部条目", crumbs[1].Label);
        Assert.AreEqual("类别：动作", crumbs[2].Label);
        Assert.IsTrue(crumbs[2].IsCurrent);

        // 面包屑跳回全部条目：截断历史并恢复无范围列表
        await navigator.GoToBreadcrumbAsync(crumbs[1].Target!);
        Assert.AreEqual("全部条目", navigator.Snapshot.Title);
        Assert.AreEqual(3, workspace.ViewModel.Entries.Count);
        Assert.IsTrue(navigator.Snapshot.Scope.IsAll);
        Assert.AreEqual(2, navigator.Snapshot.Breadcrumbs.Count);

        // 人员范围页与返回
        await navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Person(actorId, "演员甲", LibraryStore.RoleActor)));
        Assert.AreEqual("演员：演员甲", navigator.Snapshot.Title);
        Assert.AreEqual(2, workspace.ViewModel.Entries.Count);
        await navigator.BackAsync();
        Assert.AreEqual(LibraryPage.Browse, navigator.Snapshot.Page);
        Assert.AreEqual("全部条目", navigator.Snapshot.Title);
    }

    [TestMethod]
    public async Task ScopeQueriesCoverRatingSubtitleWatchedAndStatusFacets()
    {
        var (workspace, navigator, _, _) = NewFixture("nav-facets", s =>
        {
            var a = s.CreateManual("F-001", "已看高分", [], [], []);
            var meta = EntryMetadata.FromEntry(s.GetById(a.Id)!);
            meta.Rating = 9;
            meta.Watched = true;
            meta.SubtitleMode = LibraryStore.SubtitleModeYes;
            s.UpdateMetadata(a.Id, meta);
            var b = s.CreateManual("F-002", "未看低分", [], [], []);
            var meta2 = EntryMetadata.FromEntry(s.GetById(b.Id)!);
            meta2.Rating = 5;
            meta2.SubtitleMode = LibraryStore.SubtitleModeNo;
            s.UpdateMetadata(b.Id, meta2);
        });
        await workspace.ReloadAsync();
        await navigator.BrowseAsync();

        foreach (var (scope, expected) in new (BrowseScope Scope, int Expected)[]
        {
            (BrowseScope.Rating(9), 1),
            (BrowseScope.Rated(), 2),
            (BrowseScope.Watched(), 1),
            (BrowseScope.Favorite(), 0),
            (BrowseScope.Subtitle(true), 1),
            (BrowseScope.Subtitle(false), 1),
            (BrowseScope.FileStatus(LibraryStore.StatusPending), 2),
        })
        {
            await navigator.GoAsync(LibraryNavTarget.Scoped(scope));
            Assert.AreEqual(expected, workspace.ViewModel.Entries.Count, scope.Label);
        }
    }

    [TestMethod]
    public async Task BrowsePaginationPagesAndSizeOptions()
    {
        var (workspace, navigator, _, _) = NewFixture("nav-page", s =>
        {
            for (int i = 1; i <= 5; i++)
                s.CreateManual($"P-{i:000}", $"条目{i}", [], [], []);
        });
        await navigator.BrowseAsync();
        Assert.AreEqual(50, workspace.ViewModel.PageSize);
        workspace.PageSize = 2;
        await workspace.ReloadAsync();
        Assert.AreEqual(2, workspace.ViewModel.Entries.Count);
        Assert.AreEqual(5, workspace.ViewModel.TotalCount);
        Assert.AreEqual(0, workspace.ViewModel.PageIndex);
        Assert.AreEqual("第 1 / 3 页 · 共 5 条", workspace.ViewModel.PageInfoText);
        Assert.IsFalse(workspace.ViewModel.HasPrev);
        Assert.IsTrue(workspace.ViewModel.HasMore);

        await workspace.GoToPageAsync(1);
        Assert.AreEqual("第 2 / 3 页 · 共 5 条", workspace.ViewModel.PageInfoText);
        Assert.AreEqual(2, workspace.ViewModel.Entries.Count);
        Assert.IsTrue(workspace.ViewModel.HasPrev);

        await workspace.GoToPageAsync(99);
        Assert.AreEqual(2, workspace.ViewModel.PageIndex);
        Assert.AreEqual(1, workspace.ViewModel.Entries.Count);
        Assert.IsFalse(workspace.ViewModel.HasMore);

        workspace.PageSize = 50;
        await workspace.GoToPageAsync(0);
        await workspace.SetPageSizeAsync(25);
        Assert.AreEqual(25, workspace.ViewModel.PageSize);
        Assert.AreEqual(0, workspace.ViewModel.PageIndex);
        Assert.AreEqual(5, workspace.ViewModel.Entries.Count);
        await workspace.SetPageSizeAsync(7);
        Assert.AreEqual(50, workspace.ViewModel.PageSize);
    }

    [TestMethod]
    public async Task HistoryAndBreadcrumbStayBounded()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-history", s =>
            s.CreateManual("H-001", "深层条目", LibraryStore.ParseNameList("演员丙"), [], []));
        await workspace.ReloadAsync();
        long entryId = store.GetAll().Single().Id;
        long actorId = store.GetAll().Single().ActorIds.Single();
        await navigator.BrowseAsync();
        for (int i = 0; i < 60; i++)
        {
            await navigator.GoAsync(i % 2 == 0
                ? LibraryNavTarget.Entry(entryId)
                : LibraryNavTarget.Person(actorId));
        }
        var crumbs = navigator.Snapshot.Breadcrumbs;
        Assert.AreEqual(LibraryNavigator.MaxBreadcrumbs, crumbs.Count);
        Assert.AreEqual("媒体库主页", crumbs[0].Label);
        Assert.AreEqual("…", crumbs[1].Label);
        Assert.IsNull(crumbs[1].Target);
        Assert.IsTrue(crumbs[^1].IsCurrent);
        Assert.AreEqual("人员：演员丙", crumbs[^1].Label);

        // 面包屑可回到历史中的条目层
        await navigator.GoToBreadcrumbAsync(LibraryNavTarget.Entry(entryId));
        Assert.AreEqual(LibraryPage.EntryDetail, navigator.Snapshot.Page);
        Assert.AreEqual("条目详情", navigator.Snapshot.Title);
        // 历史栈仍不超过上限（当前为条目，继续返回不会超过 50 步）
        for (int i = 0; i < 60; i++)
            await navigator.BackAsync();
        Assert.AreEqual(LibraryPage.Home, navigator.Snapshot.Page);
    }
}
