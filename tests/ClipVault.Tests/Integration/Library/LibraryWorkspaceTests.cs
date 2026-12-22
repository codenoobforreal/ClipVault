using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Verification;
using ClipVault.ViewModels;

namespace ClipVault.Tests;

/// <summary>媒体库工作台：经 UI 接缝创建手工条目与关联原片，覆盖入口校验、提示与刷新。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class LibraryWorkspaceTests
{
    [TestMethod]
    public async Task WorkspaceLinksFileThroughFakeIntakeAndRejectsDuplicate()
    {
        var store = TestPaths.NewStore("workspace");
        string dir = Path.GetDirectoryName(store.DbPath)!;
        var pending = store.CreateManual("", "", [], [], []);
        var second = store.CreateManual("", "第二条", [], [], []);
        string fakeProbe = Path.Combine(dir, "ffprobe.exe");
        File.WriteAllText(fakeProbe, "fake");
        string linkPath = Path.Combine(dir, "linked.mp4");
        File.WriteAllBytes(linkPath, new byte[4096]);
        const string probeJson = """{"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"3.0","size":"4096","bit_rate":"800000"},"streams":[{"codec_type":"video","codec_name":"h264","profile":"High","width":1280,"height":720,"avg_frame_rate":"30/1","r_frame_rate":"30/1","pix_fmt":"yuv420p"}]}""";
        var fakeProcess = TestFakes.Run(TestFakes.Ok(probeJson));
        var ui = new FakeLibraryWorkspaceUi();
        var workspace = new LibraryWorkspace(ui, fakeProbe, TestPaths.NewAssets(), s => new LibraryIntake(s, fakeProbe, fakeProcess));
        workspace.AttachStore(store);
        await workspace.ReloadAsync(pending.Id);
        ui.OnPickLinkFile = () => Task.FromResult<string?>(null);
        Assert.IsFalse(await workspace.LinkSelectedFileAsync(), "取消选择文件应不关联");
        Assert.AreEqual(LibraryStore.StatusPending, store.GetById(pending.Id)!.FileStatus);
        ui.OnPickLinkFile = () => Task.FromResult<string?>(linkPath);
        Assert.IsTrue(await workspace.LinkSelectedFileAsync());
        var linked = store.GetById(pending.Id)!;
        Assert.AreEqual(LibraryStore.StatusOnline, linked.FileStatus);
        Assert.AreEqual(1280, linked.Width);
        Assert.AreEqual("linked.mp4", linked.OriginalFileName);
        Assert.AreEqual("", workspace.ViewModel.DetailMessage);
        StringAssert.Contains(workspace.ViewModel.StatusText, "已关联原片");
        await workspace.ReloadAsync(second.Id);
        Assert.IsFalse(await workspace.LinkSelectedFileAsync(), "同一原片不得关联到两条条目");
        StringAssert.Contains(workspace.ViewModel.DetailMessage, "其他条目");
    }

    [TestMethod]
    public async Task WorkspaceCreatesManualEntryFromCreateDraft()
    {
        var store = TestPaths.NewStore("workspace");
        var ui = new FakeLibraryWorkspaceUi();
        var workspace = new LibraryWorkspace(ui, "", TestPaths.NewAssets());
        workspace.AttachStore(store);
        await workspace.ReloadAsync();

        Assert.IsFalse(await workspace.CreateManualEntryAsync(), "不在新建态时不创建条目");
        workspace.BeginCreateEntry();
        var draft = workspace.ViewModel.EditDraft;
        draft.SetText("Actors", "演员乙");
        draft.SetText("Directors", "导演乙");
        Assert.IsTrue(await workspace.CreateManualEntryAsync());
        Assert.AreEqual(1, workspace.ViewModel.Entries.Count);
        Assert.AreEqual(PlaceholderTitle.Format(1), workspace.ViewModel.SelectedEntry?.Title);
        Assert.AreEqual("演员乙", workspace.ViewModel.SelectedEntry?.Actors.Single());
        Assert.IsFalse(workspace.ViewModel.HasOriginalFile);
        Assert.IsFalse(workspace.IsCreatingEntry, "创建成功后离开新建态");
        StringAssert.Contains(workspace.ViewModel.StatusText, "待关联原片");
    }

    [TestMethod]
    public async Task WorkspaceCreateDraftWritesEveryFieldInOneStep()
    {
        var store = TestPaths.NewStore("workspace-full");
        var workspace = new LibraryWorkspace(new FakeLibraryWorkspaceUi(), "", TestPaths.NewAssets());
        workspace.AttachStore(store);
        await workspace.ReloadAsync();
        workspace.BeginCreateEntry();
        var draft = workspace.ViewModel.EditDraft;
        draft.SetText("Code", "W-FULL-1");
        draft.SetText("Title", "工作台全字段");
        draft.SetText("TitleZh", "中文标题");
        draft.SetText("Rating", "6");
        draft.SetText("Series", "系列乙");
        draft.SetText("Publisher", "出版商乙");
        draft.SetText("ReleaseDate", "2026-01-02");
        draft.SetText("Magnet", "magnet:?xt=urn:btih:def");
        draft.SetText("SubtitleMode", "no");
        draft.SetFlag("Watched", true);
        draft.SetText("Notes", "录入备注");
        draft.SetText("Content", "内容描述");
        draft.SetText("AudioLanguage", "zh");
        draft.SetText("SubtitleLanguages", "zh,en");
        draft.SetText("Actors", "演员丙");
        draft.SetText("Directors", "导演丙");
        draft.SetText("Categories", "测试类别");
        Assert.IsTrue(await workspace.CreateManualEntryAsync());
        var created = workspace.ViewModel.SelectedEntry!;
        Assert.AreEqual(("W-FULL-1", "工作台全字段", "中文标题", 6, true),
            (created.Code, created.Title, created.TitleZh, created.Rating, created.Watched));
        Assert.AreEqual(("系列乙", "出版商乙", "2026-01-02", "no"),
            (created.SeriesName, created.PublisherName, created.ReleaseDate, created.SubtitleMode));
        Assert.AreEqual(("录入备注", "内容描述", "zh", "zh,en"),
            (created.Notes, created.Content, created.AudioLanguage, created.SubtitleLanguages));
        Assert.AreEqual("演员丙", created.Actors.Single());
        Assert.AreEqual("导演丙", created.Directors.Single());
        Assert.AreEqual("测试类别", created.Categories.Single());
        Assert.IsTrue(created.IsPending, "手工新建的条目仍为待关联");
        StringAssert.Contains(workspace.ViewModel.StatusText, "待关联原片");
    }

    [TestMethod]
    public async Task CreateDraftValidationFailureKeepsCreateModeAndReportsField()
    {
        var store = TestPaths.NewStore("workspace-invalid");
        var workspace = new LibraryWorkspace(new FakeLibraryWorkspaceUi(), "", TestPaths.NewAssets());
        workspace.AttachStore(store);
        await workspace.ReloadAsync();
        workspace.BeginCreateEntry();
        workspace.ViewModel.EditDraft.SetText("Rating", "11");
        Assert.IsFalse(await workspace.CreateManualEntryAsync());
        Assert.IsTrue(workspace.IsCreatingEntry, "校验失败留在新建态，输入不丢");
        Assert.AreEqual(0, store.GetAll().Count);
        StringAssert.Contains(workspace.ViewModel.DetailMessage, "评分");
    }

    [TestMethod]
    public async Task WorkspaceMetadataDraftValidatesSavesConfirmsDiscardAndKeepsDraftOnImageRefresh()
    {
        var store = TestPaths.NewStore("workspace-draft");
        var ui = new FakeLibraryWorkspaceUi();
        var workspace = new LibraryWorkspace(ui, "", TestPaths.NewAssets());
        var created = store.CreateManual("D-001", "原标题", [], [], []);
        workspace.AttachStore(store);
        await workspace.ReloadAsync();
        var vm = workspace.ViewModel;
        Assert.AreEqual(created.Id, vm.SelectedEntry?.Id);
        Assert.IsFalse(vm.EditDraft.IsDirty);

        vm.EditDraft.SetText("Rating", "11");
        Assert.IsFalse(await workspace.SaveSelectedMetadataAsync());
        StringAssert.Contains(vm.DetailMessage, "评分必须为 0–10 的整数");
        Assert.AreEqual("原标题", store.GetById(created.Id)!.Title);

        vm.EditDraft.SetText("Rating", "8");
        vm.EditDraft.SetText("Title", "新标题");
        Assert.IsTrue(vm.EditDraft.IsDirty);
        Assert.IsTrue(await workspace.SaveSelectedMetadataAsync());
        var saved = store.GetById(created.Id)!;
        Assert.AreEqual("新标题", saved.Title);
        Assert.AreEqual(8, saved.Rating);
        Assert.IsFalse(vm.EditDraft.IsDirty);

        vm.EditDraft.SetText("Title", "草稿");
        ui.OnConfirm = (_, _) => Task.FromResult(false);
        await workspace.RefreshFromStoreAsync();
        Assert.IsTrue(vm.EditDraft.IsDirty);
        Assert.AreEqual("草稿", vm.EditDraft.GetText("Title"));
        StringAssert.Contains(ui.ConfirmMessages[^1], "元数据");
        Assert.AreEqual("放弃修改", ui.ConfirmLabels[^1]);

        ui.OnConfirm = (_, _) => Task.FromResult(true);
        await workspace.RefreshFromStoreAsync();
        Assert.IsFalse(vm.EditDraft.IsDirty);
        Assert.AreEqual("新标题", vm.EditDraft.GetText("Title"));

        vm.EditDraft.SetText("Title", "草稿保留");
        string imgPath = Path.Combine(Path.GetDirectoryName(store.DbPath)!, "cover.jpg");
        File.WriteAllBytes(imgPath, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
        Assert.IsNotNull(await workspace.AddEntryImageAsync(created.Id, imgPath));
        await workspace.RefreshSelectedImagesAsync(created.Id);
        Assert.IsTrue(vm.EditDraft.IsDirty);
        Assert.AreEqual("草稿保留", vm.EditDraft.GetText("Title"));
        Assert.AreEqual(1, vm.SelectedEntry!.Images.Count);
    }

    [TestMethod]
    public async Task WorkspaceAsyncInterfaceCoversFilterEmptyInvalidResetAndPaging()
    {
        var store = TestPaths.NewStore("workspace-filter");
        store.CreateManual("C1", "试片一", LibraryStore.ParseNameList("演员甲"), [], LibraryStore.ParseNameList("测试"));
        store.CreateManual("C2", "试片二", LibraryStore.ParseNameList("演员甲"), [], LibraryStore.ParseNameList("测试"));
        store.CreateManual("C3", "其他影片", LibraryStore.ParseNameList("演员乙"), [], LibraryStore.ParseNameList("其他"));
        store.CreateManual("C4", "另一影片", [], [], []);
        var ui = new FakeLibraryWorkspaceUi();
        var workspace = new LibraryWorkspace(ui, "", TestPaths.NewAssets());
        workspace.AttachStore(store);
        await workspace.ReloadAsync();
        var vm = workspace.ViewModel;
        Assert.AreEqual(4, vm.Entries.Count);

        vm.FilterKeyword = "试片";
        Assert.IsTrue(await workspace.ApplyFilterAsync());
        Assert.AreEqual(2, vm.Entries.Count);
        StringAssert.Contains(vm.CountText, "匹配 2 条");
        StringAssert.Contains(vm.StatusText, "已应用筛选条件");

        vm.FilterKeyword = "绝不存在的关键词zzz";
        Assert.IsTrue(await workspace.ApplyFilterAsync());
        Assert.AreEqual(0, vm.Entries.Count);
        Assert.IsTrue(vm.HasNoSelection);
        StringAssert.StartsWith(vm.EmptyHintText, "没有匹配");

        vm.FilterKeyword = "";
        vm.FilterMinDuration = "abc";
        Assert.IsFalse(await workspace.ApplyFilterAsync());
        StringAssert.Contains(vm.StatusText, "筛选条件错误");
        vm.FilterMinDuration = "100";
        vm.FilterMaxDuration = "10";
        Assert.IsFalse(await workspace.ApplyFilterAsync());

        await workspace.ResetFilterAsync();
        Assert.AreEqual(4, vm.Entries.Count);
        Assert.AreEqual("", vm.FilterKeyword);
        Assert.AreEqual("", vm.FilterMinDuration);
        Assert.AreEqual("", vm.FilterMaxDuration);
        StringAssert.Contains(vm.StatusText, "已重置筛选");

        workspace.PageSize = 2;
        await workspace.ReloadAsync();
        Assert.AreEqual(2, vm.Entries.Count);
        Assert.IsTrue(vm.HasMore);
        StringAssert.Contains(vm.CountText, "匹配 4 条");
        await workspace.LoadMoreAsync();
        Assert.AreEqual(4, vm.Entries.Count);
        Assert.IsFalse(vm.HasMore);
        Assert.AreEqual(4, vm.Entries.Select(e => e.Id).Distinct().Count());

        workspace.PageSize = 200;
        await workspace.ResetFilterAsync();
        Assert.AreEqual(4, vm.Entries.Count);
        Assert.AreEqual(0, ui.ConfirmCalls);
    }
}
