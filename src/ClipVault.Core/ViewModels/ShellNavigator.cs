namespace ClipVault.ViewModels;

/// <summary>主窗口的三个顶层页面：媒体库 / 播放页 / 剪辑台。</summary>
public enum ShellPage
{
    Library,
    Player,
    Edit,
}

/// <summary>
/// 壳层导航状态机：每个入口只表示“去某页”，不做切换开关。
/// 规则：顶栏「媒体库」永远回媒体库；「播放页」需要已有已加载视频，否则拒绝（由界面提示从媒体库选片）；
/// 「剪辑台」进入时记住来源页，退出剪辑台回到来源页（媒体库或播放页）；
/// 从媒体库打开条目播放入播放页，打开剪辑入剪辑台；画质档位只在播放页与剪辑台可见。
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

    /// <summary>顶栏「播放页」：已加载视频才可进入；当前已在播放页或无视频时返回 false。</summary>
    public bool RequestPlayer()
    {
        if (!HasVideo)
            return false;
        return SetPage(ShellPage.Player);
    }

    /// <summary>从媒体库条目「在应用内播放」或工具栏打开视频：必定进入播放页（不是剪辑台）。</summary>
    public void OpenVideoInPlayer()
    {
        HasVideo = true;
        _editReturnPage = ShellPage.Library;
        SetPage(ShellPage.Player);
    }

    /// <summary>顶栏「剪辑台」：进入并记录来源页；无视频也可进入空剪辑台。</summary>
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
