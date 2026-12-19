using System.IO.Compression;
using System.Security.Cryptography;
using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>资产 module：命名去重、合法名校验、导入导出边界与删除。</summary>
[TestCategory("Integration")]
[TestClass]
public sealed class AssetStoreTests
{
    [TestMethod]
    public void ImportFromFileNamesBySha256AndDeduplicates()
    {
        TestPaths.WithDir("assets", dir =>
        {
            var assets = TestPaths.NewAssetsIn(dir);
            string source = Path.Combine(dir, "pic.png");
            File.WriteAllBytes(source, [1, 2, 3, 4, 5]);

            string asset = assets.ImportFromFile(source);
            string expected = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4, 5])).ToLowerInvariant();
            Assert.AreEqual(expected + ".png", asset);
            Assert.IsTrue(assets.Exists(asset));
            Assert.IsTrue(File.Exists(assets.PathOf(asset)));

            // 同一内容重复导入：同名去重，不产生第二份文件。
            string again = assets.ImportFromFile(source);
            Assert.AreEqual(asset, again);
            Assert.AreEqual(1, Directory.GetFiles(assets.AssetsDir).Length);
        });
    }

    [TestMethod]
    public void ImportFromFileRejectsInvalidInputs()
    {
        TestPaths.WithDir("assets", dir =>
        {
            var assets = TestPaths.NewAssetsIn(dir);

            string text = Path.Combine(dir, "note.txt");
            File.WriteAllBytes(text, [1, 2, 3]);
            StringAssert.Contains(
                Assert.ThrowsExactly<InvalidOperationException>(() => assets.ImportFromFile(text)).Message, "不支持");

            string empty = Path.Combine(dir, "empty.png");
            File.WriteAllBytes(empty, []);
            StringAssert.Contains(
                Assert.ThrowsExactly<InvalidOperationException>(() => assets.ImportFromFile(empty)).Message, "为空");

            string big = Path.Combine(dir, "big.png");
            File.WriteAllBytes(big, new byte[AssetStore.MaxAssetBytes + 1]);
            StringAssert.Contains(
                Assert.ThrowsExactly<InvalidOperationException>(() => assets.ImportFromFile(big)).Message, "不能超过");

            StringAssert.Contains(
                Assert.ThrowsExactly<InvalidOperationException>(() => assets.ImportFromFile(Path.Combine(dir, "nope.png"))).Message,
                "不存在");
        });
    }

    [TestMethod]
    public void AssetNameRuleAcceptsOnlyHashNames()
    {
        string hash = new string('a', 64);
        Assert.IsTrue(AssetStore.IsValidAssetName(hash + ".png"));
        Assert.IsTrue(AssetStore.IsValidAssetName(hash.ToUpperInvariant() + ".JPG"));
        Assert.IsFalse(AssetStore.IsValidAssetName(hash + ".txt"));
        Assert.IsFalse(AssetStore.IsValidAssetName(hash));
        Assert.IsFalse(AssetStore.IsValidAssetName("../../etc/passwd"));
        Assert.IsFalse(AssetStore.IsValidAssetName("..\\..\\evil.png"));
        Assert.IsFalse(AssetStore.IsValidAssetName(null));
    }

    [TestMethod]
    public void DeleteFileRemovesAssetAndIgnoresMissing()
    {
        TestPaths.WithDir("assets", dir =>
        {
            var assets = TestPaths.NewAssetsIn(dir);
            string source = Path.Combine(dir, "pic.png");
            File.WriteAllBytes(source, [9, 9]);
            string asset = assets.ImportFromFile(source);

            assets.DeleteFile(asset);
            Assert.IsFalse(assets.Exists(asset));
            // 重复删除与非法名都应静默。
            assets.DeleteFile(asset);
            assets.DeleteFile("../escape.png");
        });
    }

    [TestMethod]
    public void ImportFromArchiveExtractsReferencedAssetsAndSkipsExisting()
    {
        TestPaths.WithDir("assets", dir =>
        {
            var assets = TestPaths.NewAssetsIn(dir);
            string source = Path.Combine(dir, "pic.png");
            File.WriteAllBytes(source, [7, 7, 7]);
            string asset = assets.ImportFromFile(source);

            string archive = Path.Combine(dir, "pack.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("assets/" + asset);
                using var output = entry.Open();
                output.Write([7, 7, 7]);
            }

            var target = TestPaths.NewAssetsIn(Path.Combine(dir, "target"));
            Assert.AreEqual(1, target.ImportFromArchive(archive, "assets/", [asset]));
            Assert.IsTrue(target.Exists(asset));
            // 已存在则跳过，不重复解压。
            Assert.AreEqual(1, target.ImportFromArchive(archive, "assets/", [asset]));
        });
    }

    [TestMethod]
    public void ImportFromArchiveRejectsMissingAssetAndLeavesNoPartialFile()
    {
        TestPaths.WithDir("assets", dir =>
        {
            var assets = TestPaths.NewAssetsIn(Path.Combine(dir, "target"));
            string missing = new string('b', 64) + ".png";
            string archive = Path.Combine(dir, "pack.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using var output = zip.CreateEntry("assets/other.png").Open();
                output.Write([1]);
            }

            StringAssert.Contains(
                Assert.ThrowsExactly<InvalidDataException>(() => assets.ImportFromArchive(archive, "assets/", [missing])).Message,
                "缺少图片资产");
            Assert.AreEqual(0, Directory.GetFiles(assets.AssetsDir).Length);
        });
    }

    [TestMethod]
    public void ImportFromArchiveRejectsInvalidReferencedName()
    {
        TestPaths.WithDir("assets", dir =>
        {
            var assets = TestPaths.NewAssetsIn(dir);
            string archive = Path.Combine(dir, "pack.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using var output = zip.CreateEntry("assets/x.png").Open();
                output.Write([1]);
            }

            StringAssert.Contains(
                Assert.ThrowsExactly<InvalidDataException>(() => assets.ImportFromArchive(archive, "assets/", ["../escape.png"])).Message,
                "无效");
        });
    }
}
