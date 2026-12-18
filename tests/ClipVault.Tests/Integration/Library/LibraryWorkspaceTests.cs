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
        const string probeJson = """
            {"format":{"format_name":"mov,mp4,m4a,3gp,3g2,mj2","duration":"3.0","size":"4096","bit_rate":"800000"},
             "streams":[{"codec_type":"video","codec_name":"h264","profile":"High","width":1280,"height":720,"avg_frame_rate":"30/1","r_frame_rate":"30/1","pix_fmt":"yuv420p"}]}
            """;
        var fakeProcess = new FakeMediaProcess
        {
            Handler = (_, _, _) => Task.FromResult(new MediaProcessResult
            {
                ToolName = "ffprobe",
                ExitCode = 0,
                Stdout = probeJson,
            }),
        };
        var ui = new FakeLibraryWorkspaceUi();
        var workspace = new LibraryWorkspace(ui, fakeProbe, s => new LibraryIntake(s, fakeProbe, fakeProcess));
        workspace.UseStore(store);
        workspace.ReloadSelecting(pending.Id);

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

        workspace.ReloadSelecting(second.Id);
        Assert.IsFalse(await workspace.LinkSelectedFileAsync(), "同一原片不得关联到两条条目");
        StringAssert.Contains(workspace.ViewModel.DetailMessage, "其他条目");
    }

    [TestMethod]
    public async Task WorkspaceCreatesManualEntryThroughUiSeam()
    {
        var store = TestPaths.NewStore("workspace");
        var ui = new FakeLibraryWorkspaceUi
        {
            OnCreateManualEntry = () => Task.FromResult<ManualEntryInput?>(
                new ManualEntryInput("", "", "演员乙", "导演乙", "")),
        };
        var workspace = new LibraryWorkspace(ui, "");
        workspace.UseStore(store);
        await workspace.CreateManualEntryAsync();

        Assert.AreEqual(1, workspace.ViewModel.Entries.Count);
        Assert.AreEqual(PlaceholderTitle.Format(1), workspace.ViewModel.SelectedEntry?.Title);
        Assert.AreEqual("演员乙", workspace.ViewModel.SelectedEntry?.Actors.Single());
        Assert.IsFalse(workspace.ViewModel.HasOriginalFile);
        StringAssert.Contains(workspace.ViewModel.StatusText, "待关联原片");
    }
}
