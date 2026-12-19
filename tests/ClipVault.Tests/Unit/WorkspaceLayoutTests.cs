using ClipVault.Config;
using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>工作区布局：路径由可写根与捆绑根推导，目录按需创建。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class WorkspaceLayoutTests
{
    [TestMethod]
    public void LayoutComposesPathsFromRootAndBundleRoot()
    {
        TestPaths.WithDir("layout", dir =>
        {
            string root = Path.Combine(dir, "root");
            string bundle = Path.Combine(dir, "bundle");
            var layout = new WorkspaceLayout(root, bundle);

            Assert.AreEqual(Path.GetFullPath(root), layout.Root);
            Assert.AreEqual(Path.GetFullPath(bundle), layout.BundleRoot);
            Assert.AreEqual(Path.Combine(Path.GetFullPath(bundle), "runtime"), layout.RuntimeDir);
            Assert.AreEqual(Path.Combine(Path.GetFullPath(root), "config.json"), layout.ConfigPath);
            Assert.AreEqual(Path.Combine(Path.GetFullPath(root), "data", "library.db"), layout.LibraryDbPath);
            Assert.AreEqual(Path.Combine(Path.GetFullPath(root), "data", "assets"), layout.AssetsDir);
            Assert.AreEqual(Path.Combine(Path.GetFullPath(root), "data", "projects"), layout.ProjectsDir);
            Assert.AreEqual(Path.Combine(Path.GetFullPath(root), "data", "clipvault.log"), layout.LogPath);
        });
    }

    [TestMethod]
    public void LayoutCreatesDirectoriesOnDemand()
    {
        TestPaths.WithDir("layout", dir =>
        {
            var layout = new WorkspaceLayout(Path.Combine(dir, "root"), Path.Combine(dir, "bundle"));
            Assert.IsTrue(Directory.Exists(layout.DataDir));
            Assert.IsTrue(Directory.Exists(layout.ProxiesDir));
            Assert.IsTrue(Directory.Exists(layout.ThumbsDir));
            Assert.IsTrue(Directory.Exists(layout.BackupsDir));
            Assert.IsTrue(Directory.Exists(layout.AssetsDir));
            Assert.IsTrue(Directory.Exists(layout.ProjectsDir));
        });
    }

    [TestMethod]
    public void LayoutRejectsEmptyRoots()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new WorkspaceLayout("", "C:\\bundle"));
        Assert.ThrowsExactly<ArgumentException>(() => new WorkspaceLayout("C:\\root", " "));
    }

    [TestMethod]
    public void SettingsAndStoreOfTwoLayoutsDoNotInterleave()
    {
        var layoutA = TestPaths.NewLayout("iso-a");
        var layoutB = TestPaths.NewLayout("iso-b");

        var storeA = new LibraryStore(layoutA.LibraryDbPath, new AssetStore(layoutA.AssetsDir));
        storeA.Initialize();
        var storeB = new LibraryStore(layoutB.LibraryDbPath, new AssetStore(layoutB.AssetsDir));
        storeB.Initialize();
        storeA.CreateManual("A-001", "条目 A", [], [], []);
        storeB.CreateManual("B-001", "条目 B", [], [], []);

        Assert.AreEqual(1, storeA.CountEntries());
        Assert.AreEqual(1, storeB.CountEntries());
        Assert.AreEqual("条目 A", storeA.GetAll().Single().Title);
        Assert.AreEqual("条目 B", storeB.GetAll().Single().Title);
        Assert.AreNotEqual(storeA.DbPath, storeB.DbPath);

        var settingsA = new SettingsModule(layoutA.ConfigPath);
        var settingsB = new SettingsModule(layoutB.ConfigPath);
        var draftA = settingsA.CreateDraft();
        draftA.ThemeMode = "light";
        Assert.IsTrue(settingsA.Commit(draftA));
        var draftB = settingsB.CreateDraft();
        draftB.ThemeMode = "system";
        Assert.IsTrue(settingsB.Commit(draftB));

        Assert.AreEqual("light", settingsA.Current.ThemeMode);
        Assert.AreEqual("system", settingsB.Current.ThemeMode);
        Assert.IsTrue(File.Exists(layoutA.ConfigPath));
        Assert.IsTrue(File.Exists(layoutB.ConfigPath));
    }
}
