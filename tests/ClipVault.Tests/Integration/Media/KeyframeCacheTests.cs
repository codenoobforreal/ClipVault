using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>关键帧 SQLite 缓存：身份校验（路径+大小+修改时间）、空结果不缓存、LRU 容量淘汰、损坏库降级。</summary>
[TestClass]
[TestCategory("Integration")]
public sealed class KeyframeCacheTests
{
    [TestMethod]
    public void CacheRoundTripInvalidatesStaleAndSkipsEmpty()
    {
        string dir = TestPaths.NewDirectory("kfcache");
        try
        {
            var cache = new KeyframeCache(Path.Combine(dir, "data", "library.db"));
            string file = Path.Combine(dir, "a.mp4");
            var kfs = new double[] { 0, 1.5, 3.25 };

            Assert.IsFalse(cache.TryGet(file, 100, 111, out _));
            cache.Put(file, 100, 111, Array.Empty<double>());
            Assert.IsFalse(cache.TryGet(file, 100, 111, out _), "空结果不得入缓存");

            cache.Put(file, 100, 111, kfs);
            Assert.IsTrue(cache.TryGet(file, 100, 111, out var hit));
            Assert.AreEqual(3, hit.Count);
            Assert.AreEqual(3.25, hit[2], 1e-9);

            // 大小或修改时间变化 → 失效且旧条目被清除
            Assert.IsFalse(cache.TryGet(file, 101, 111, out _));
            Assert.IsFalse(cache.TryGet(file, 100, 111, out _), "失效条目应已删除");
            cache.Put(file, 100, 111, kfs);
            Assert.IsFalse(cache.TryGet(file, 100, 112, out _));
            Assert.IsFalse(cache.TryGet(file, 100, 111, out _));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void CacheEvictsLeastRecentlyUsedBeyondCapacity()
    {
        string dir = TestPaths.NewDirectory("kflru");
        try
        {
            var cache = new KeyframeCache(Path.Combine(dir, "kf.db"), capacity: 2);
            string a = Path.Combine(dir, "a.mp4");
            string b = Path.Combine(dir, "b.mp4");
            string c = Path.Combine(dir, "c.mp4");
            double[] kfs = [0, 2, 4];
            cache.Put(a, 1, 1, kfs);
            cache.Put(b, 1, 1, kfs);
            Assert.IsTrue(cache.TryGet(a, 1, 1, out _)); // 刷新 a 的最近使用
            cache.Put(c, 1, 1, kfs);
            Assert.IsTrue(cache.TryGet(a, 1, 1, out _), "最近使用过的 a 应保留");
            Assert.IsTrue(cache.TryGet(c, 1, 1, out _), "最新写入的 c 应保留");
            Assert.IsFalse(cache.TryGet(b, 1, 1, out _), "最久未用的 b 应被淘汰");
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }

    [TestMethod]
    public void CacheFailsSoftOnUnavailableDatabase()
    {
        string dir = TestPaths.NewDirectory("kfbad");
        try
        {
            // 用同名目录占住 db 路径：SQLite 无法打开文件，缓存必须静默降级
            string dbPath = Path.Combine(dir, "library.db");
            Directory.CreateDirectory(dbPath);
            var cache = new KeyframeCache(dbPath);
            cache.Put(Path.Combine(dir, "a.mp4"), 1, 1, [0, 2]);
            Assert.IsFalse(cache.TryGet(Path.Combine(dir, "a.mp4"), 1, 1, out var kfs));
            Assert.AreEqual(0, kfs.Count);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(dir);
        }
    }
}
