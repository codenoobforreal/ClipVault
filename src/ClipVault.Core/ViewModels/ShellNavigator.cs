namespace ClipVault.ViewModels;

/// <summary>主窗口的三个顶层页面：媒体库 / 播放页 / 剪辑台。</summary>
public enum ShellPage
{
    Library,
    Player,
    Edit,
}

/// <summary>
/// 壳层导航状态机：应用以媒体库为根，全局顶栏不再放页面切换按钮；
/// 入口都在媒体库条目操作里（播放选中 / 剪辑选中 / 打开视频），播放页与剪辑台提供返回媒体库/退出。
/// 规则：媒体库操作「播放」入播放页、「剪辑」入剪辑台并记来源页（媒体库）；从播放页进剪辑台则退出回播放页；
/// 返回媒体库任何情况下都直达媒体库；画质档位只在播放页与剪辑台可见。
/// </summary>
public sealed class ShellNavigator
{
    private ShellPage _editReturnPage = ShellPage.Library;

    /// <summary>当前页面。</summary>
    public ShellPage Page { get; private set; } = ShellPage.Library;

    /// <summary>退出剪辑台后要回到的页面（Library 或 Player）。</summary>
    public ShellPage EditReturnPage => _editReturnPage;

    /// <summary>是否已加载视频（离开播放页后保留，供顶栏「播放页」显式返回）。</summary>
    public bool HasVideo { get; private set; }

    /// <summary>画质档位只属于有视频预览的页面。</summary>
    public bool ShowQualityPicker => Page is ShellPage.Player or ShellPage.Edit;

    /// <summary>页面切换后触发（参数为切换后的页面）。</summary>
    public event Action<ShellPage>? Changed;

    /// <summary>标记视频已加载；不改变当前页。</summary>
    public void MarkVideoLoaded()
    {
        HasVideo = true;
    }

    /// <summary>媒体库入口：从任意页面直达媒体库。</summary>
    public bool GoLibrary()
    {
        _editReturnPage = ShellPage.Library;
        return SetPage(ShellPage.Library);
    }

    /// <summary>从媒体库条目「在应用内播放」或工具栏打开视频：必定进入播放页（不是剪辑台）。</summary>
    public void OpenVideoInPlayer()
    {
        HasVideo = true;
        _editReturnPage = ShellPage.Library;
        SetPage(ShellPage.Player);
    }

    /// <summary>从播放页「剪辑当前视频」进入剪辑台：来源页记为播放页；无视频也可进入空剪辑台。</summary>
    public bool RequestEdit()
    {
        if (Page == ShellPage.Edit)
            return false;
        _editReturnPage = Page == ShellPage.Player ? ShellPage.Player : ShellPage.Library;
        return SetPage(ShellPage.Edit);
    }

    /// <summary>从媒体库条目「剪辑」进入剪辑台：来源页记为媒体库。</summary>
    public void OpenEntryInEdit()
    {
        HasVideo = true;
        _editReturnPage = ShellPage.Library;
        SetPage(ShellPage.Edit);
    }

    /// <summary>在剪辑台内打开/更换视频：留在剪辑台。</summary>
    public void MarkVideoLoadedInEdit()
    {
        HasVideo = true;
        SetPage(ShellPage.Edit);
    }

    /// <summary>退出剪辑台：回到进入前的来源页（播放页仅在且视频仍加载时有效）。</summary>
    public bool ExitEdit()
    {
        if (Page != ShellPage.Edit)
            return false;
        ShellPage back = _editReturnPage == ShellPage.Player && HasVideo ? ShellPage.Player : ShellPage.Library;
        _editReturnPage = ShellPage.Library;
        return SetPage(back);
    }

    private bool SetPage(ShellPage page)
    {
        if (Page == page)
            return false;
        Page = page;
        Changed?.Invoke(page);
        return true;
    }
}
