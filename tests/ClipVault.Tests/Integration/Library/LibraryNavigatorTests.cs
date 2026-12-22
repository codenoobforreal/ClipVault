using ClipVault.Library;
using ClipVault.Verification;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>媒体库导航 module：页面状态机、历史栈、各页数据加载与编辑态转换。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryNavigatorTests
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
    public async Task NavigatorSwitchesPagesAndKeepsHistory()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-pages", s =>
            s.CreateManual("N-001", "导航条目", [], [], []));
        await workspace.ReloadAsync();

        await navigator.GoAsync(LibraryNavTarget.Entry(store.GetAll().Single().Id));
        Assert.AreEqual(LibraryPage.EntryDetail, navigator.Snapshot.Page);
        Assert.AreEqual("条目详情", navigator.Snapshot.Title);
        Assert.IsNotNull(navigator.Snapshot.Entry);
        // 从主页进入不压历史栈。
        Assert.IsFalse(navigator.Snapshot.CanGoBack);

        await navigator.BackAsync();
        Assert.AreEqual(LibraryPage.Home, navigator.Snapshot.Page);
        Assert.AreEqual("媒体库主页", navigator.Snapshot.Title);
        Assert.IsNotNull(navigator.Snapshot.Home);
        Assert.IsFalse(navigator.Snapshot.CanGoBack);

        await navigator.BrowseAsync();
        Assert.AreEqual(LibraryPage.Browse, navigator.Snapshot.Page);
        Assert.AreEqual("全部条目", navigator.Snapshot.Title);

        // 从非主页继续进入时才压栈，可返回。
        await navigator.GoAsync(LibraryNavTarget.Entry(store.GetAll().Single().Id));
        Assert.IsTrue(navigator.Snapshot.CanGoBack);
        await navigator.BackAsync();
        Assert.AreEqual(LibraryPage.Browse, navigator.Snapshot.Page);

        await navigator.HomeAsync();
        Assert.AreEqual(LibraryPage.Home, navigator.Snapshot.Page);
        Assert.IsFalse(navigator.Snapshot.CanGoBack);
    }

    [TestMethod]
    public async Task NavigatorCreatePageSavesIntoEntryDetailAndCancelGoesBack()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-create", _ => { });
        await workspace.ReloadAsync();
        await navigator.GoAsync(LibraryNavTarget.Create);
        Assert.AreEqual(LibraryPage.EntryCreate, navigator.Snapshot.Page);
        Assert.AreEqual("新建条目", navigator.Snapshot.Title);
        Assert.IsTrue(navigator.Snapshot.IsCreating && navigator.Snapshot.IsEditing);
        Assert.AreEqual("", workspace.ViewModel.EditDraft.GetText("Title"));

        workspace.ViewModel.EditDraft.SetText("Code", "NAV-NEW-1");
        workspace.ViewModel.EditDraft.SetText("Title", "导航新建条目");
        Assert.IsTrue(await navigator.SaveEntryMetadataAsync());
        Assert.AreEqual(LibraryPage.EntryDetail, navigator.Snapshot.Page);
        Assert.AreEqual("NAV-NEW-1", navigator.Snapshot.Entry?.Code);
        Assert.IsFalse(navigator.Snapshot.IsEditing || navigator.Snapshot.IsCreating);
        Assert.AreEqual(1, store.GetAll().Count);

        // 再进新建页后取消：脏草稿经确认丢弃，返回进入前的页面且不产生新条目
        await navigator.GoAsync(LibraryNavTarget.Create);
        workspace.ViewModel.EditDraft.SetText("Title", "丢弃的标题");
        await navigator.CancelEditAsync();
        Assert.AreEqual(LibraryPage.EntryDetail, navigator.Snapshot.Page);
        Assert.AreEqual(1, store.GetAll().Count);
        Assert.IsFalse(workspace.IsCreatingEntry);
    }

    [TestMethod]
    public async Task NavigatorLoadsPersonAndEntityDetails()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-details", s =>
            s.CreateManual("N-002", "详情条目", LibraryStore.ParseNameList("演员甲"), [], LibraryStore.ParseNameList("测试类别")));
        await workspace.ReloadAsync();

        var entry = store.GetAll().Single();
        long personId = entry.ActorIds.Single();
        long entityId = entry.CategoryIds.Single();

        await navigator.GoAsync(LibraryNavTarget.Person(personId));
        Assert.AreEqual(LibraryPage.Person, navigator.Snapshot.Page);
        Assert.AreEqual("人员详情", navigator.Snapshot.Title);
        Assert.IsNotNull(navigator.Snapshot.Person);
        Assert.AreEqual(personId, navigator.Snapshot.CurrentPersonId);

        await navigator.GoAsync(LibraryNavTarget.Entity(LibraryStore.EntityCategory, entityId));
        Assert.AreEqual(LibraryPage.NamedEntity, navigator.Snapshot.Page);
        Assert.AreEqual("类别详情", navigator.Snapshot.Title);
        Assert.IsNotNull(navigator.Snapshot.Entity);
        Assert.AreEqual(LibraryStore.EntityCategory, navigator.Snapshot.CurrentEntityKind);
    }

    [TestMethod]
    public async Task NavigatorInvalidTargetKeepsCurrentPageAndShowsMessage()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-invalid", s =>
            s.CreateManual("N-003", "存在条目", [], [], []));
        await workspace.ReloadAsync();
        await navigator.HomeAsync();

        await navigator.GoAsync(LibraryNavTarget.Entry(999999));
        Assert.AreEqual(LibraryPage.Home, navigator.Snapshot.Page);
        StringAssert.Contains(workspace.ViewModel.DetailMessage, "条目不存在或已被删除");
    }

    [TestMethod]
    public async Task NavigatorEditStateEntersCancelsAndSaves()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-edit", s =>
            s.CreateManual("N-004", "编辑条目", [], [], []));
        await workspace.ReloadAsync();
        long id = store.GetAll().Single().Id;
        await navigator.GoAsync(LibraryNavTarget.Entry(id));

        await navigator.SetEditingAsync(true);
        Assert.IsTrue(navigator.Snapshot.IsEditing);

        workspace.ViewModel.EditDraft.SetText("Title", "改后标题");
        await navigator.CancelEditAsync();
        Assert.IsFalse(navigator.Snapshot.IsEditing);
        Assert.AreEqual("编辑条目", workspace.ViewModel.EditDraft.GetText("Title"));

        await navigator.SetEditingAsync(true);
        workspace.ViewModel.EditDraft.SetText("Title", "改后标题");
        Assert.IsTrue(await navigator.SaveEntryMetadataAsync());
        Assert.IsFalse(navigator.Snapshot.IsEditing);
        Assert.AreEqual("改后标题", store.GetById(id)!.Title);
    }

    [TestMethod]
    public async Task NavigatorSaveFailureKeepsEditState()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-edit-fail", s =>
            s.CreateManual("N-005", "校验条目", [], [], []));
        await workspace.ReloadAsync();
        long id = store.GetAll().Single().Id;
        await navigator.GoAsync(LibraryNavTarget.Entry(id));
        await navigator.SetEditingAsync(true);

        workspace.ViewModel.EditDraft.SetText("Rating", "11");
        Assert.IsFalse(await navigator.SaveEntryMetadataAsync());
        Assert.IsTrue(navigator.Snapshot.IsEditing);
        Assert.AreEqual("校验条目", store.GetById(id)!.Title);
    }

    [TestMethod]
    public async Task NavigatorRefreshKeepsCurrentPage()
    {
        var (workspace, navigator, store, _) = NewFixture("nav-refresh", s =>
            s.CreateManual("N-006", "刷新条目", LibraryStore.ParseNameList("演员乙"), [], []));
        await workspace.ReloadAsync();
        long personId = store.GetAll().Single().ActorIds.Single();
        await navigator.GoAsync(LibraryNavTarget.Person(personId));

        await navigator.RefreshCurrentAsync();
        Assert.AreEqual(LibraryPage.Person, navigator.Snapshot.Page);
        Assert.IsNotNull(navigator.Snapshot.Person);

        await navigator.SearchAsync("刷新条目");
        Assert.AreEqual(LibraryPage.Browse, navigator.Snapshot.Page);
        Assert.AreEqual(1, workspace.ViewModel.Entries.Count);
    }
}
