using ClipVault.Library;

namespace ClipVault.Tests;

/// <summary>筛选目录：筛选项的标签、判定与查询解释同源，界面选项与存储层解释不再各写一份。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class FilterCatalogTests
{
    [TestMethod]
    public void EveryCatalogItemHasLabelAndFirstItemIsAll()
    {
        foreach (IReadOnlyList<FilterCatalogItem> items in new[]
        {
            FilterCatalog.Resolutions, FilterCatalog.VideoCodecs, FilterCatalog.AudioCodecs,
            FilterCatalog.FileStatuses, FilterCatalog.EntryFlags,
        })
        {
            Assert.AreEqual("", items[0].Key, "每组筛选的第一项应为「全部」");
            foreach (FilterCatalogItem item in items)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(item.Label), "筛选项须有标签：" + item.Key);
            }
        }
    }

    [TestMethod]
    public void ResolutionKeyAndWhereClauseAgreeOnTheSameThreshold()
    {
        Assert.AreEqual("4k", FilterCatalog.ResolutionKey(3840, 2160));
        Assert.AreEqual("4k", FilterCatalog.ResolutionKey(7680, 4320));
        Assert.AreEqual("1080p", FilterCatalog.ResolutionKey(1920, 1080));
        Assert.AreEqual("1080p", FilterCatalog.ResolutionKey(2560, 1440));
        Assert.AreEqual("720p", FilterCatalog.ResolutionKey(1280, 720));
        Assert.AreEqual("sd", FilterCatalog.ResolutionKey(640, 480));
        Assert.AreEqual("", FilterCatalog.ResolutionKey(0, 0), "尺寸未知时不归档");
    }

    [TestMethod]
    public void ResolutionItemsCarryBothPredicateAndQueryExplanation()
    {
        foreach (FilterCatalogItem item in FilterCatalog.Resolutions)
        {
            if (item.Key.Length == 0) continue;
            Assert.IsNotNull(item.MatchesResolution, "分辨率档位须有判定条件：" + item.Key);
            Assert.IsTrue(item.WhereClause.Length > 0, "分辨率档位须有查询解释：" + item.Key);
        }
    }

    [TestMethod]
    public void ShortLabelFallsBackToLabelWhenAbsent()
    {
        Assert.AreEqual("4K", FilterCatalog.ResolutionShortLabel("4k"));
        Assert.AreEqual("SD", FilterCatalog.ResolutionShortLabel("sd"));
        Assert.AreEqual("", FilterCatalog.ResolutionShortLabel(""));
        Assert.AreEqual("", FilterCatalog.ResolutionShortLabel("unknown"));
    }

    [TestMethod]
    public void EntryFlagPendingIsSameConditionAsFileStatusPendingButNotInTheUiList()
    {
        Assert.AreEqual($"e.file_status = '{LibraryStore.StatusPending}'", FilterCatalog.EntryFlagClause(FilterCatalog.FlagPending));
        Assert.IsFalse(FilterCatalog.EntryFlags.Any(i => i.Key == FilterCatalog.FlagPending), "同一条件不在界面下拉里重复出现");
        Assert.AreEqual("e.title_is_placeholder = 1", FilterCatalog.EntryFlagClause("placeholder"));
        Assert.AreEqual("", FilterCatalog.EntryFlagClause("unknown"));
    }

    [TestMethod]
    public void FindResolvesKeysCaseInsensitively()
    {
        Assert.AreEqual("4k", FilterCatalog.Find(FilterCatalog.Resolutions, "4K")?.Key);
        Assert.AreEqual("4k", FilterCatalog.Find(FilterCatalog.Resolutions, " 4k ")?.Key);
        Assert.IsNull(FilterCatalog.Find(FilterCatalog.Resolutions, "nope"));
    }
}
