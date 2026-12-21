using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Win.Controls;
using ClipVault.Media;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.System;

namespace ClipVault.Win.Views;

public sealed partial class LibraryView : UserControl
{
    private const string UnlinkedHint = "该条目尚未关联原片，请先点击「关联本地文件…」";

    public event Action? OpenVideoRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? PlaySelectedRequested;
    public event Action<LibraryEntry>? EditRequested;
    public event Action<LibraryEntry>? EditSelectedRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    private static readonly string[] BackupExtensions = [".mblib"];

    public LibraryWorkspace Workspace { get; }
    public LibraryNavigator Navigator { get; }
    private LibraryViewModel Vm => Workspace.ViewModel;

    /// <summary>宿主窗口句柄：WinUI 3 选择器与对话框需经 InitializeWithWindow 挂到顶层窗口。</summary>
    public nint OwnerHwnd { get; set; }

    private readonly ObservableCollection<LibraryEntry> _recentEntries = new();
    private readonly ObservableCollection<LibraryEntry> _personActorEntries = new();
    private readonly ObservableCollection<LibraryEntry> _personDirectorEntries = new();
    private readonly ObservableCollection<LibraryEntry> _entityEntries = new();
    private readonly ObservableCollection<LibraryBreadcrumb> _breadcrumbs = new();

    private bool _syncingVm;
    private bool _syncingList;
    private bool _syncingFilterCombos;
    private bool _syncingEditToggle;
    private bool _syncingPageSize;

    public LibraryView()
    {
        // Workspace 先于 InitializeComponent 就绪：筛选下拉与控制绑定在构造末尾统一从 Vm 同步。
        Workspace = new LibraryWorkspace(new LibraryViewUi(this), AppServices.Tools.FfprobePath, AppServices.Assets);
        Navigator = new LibraryNavigator(Workspace);
        InitializeComponent();
        InitEditFieldControls();
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        InitFilterComboItems();
        InitPageSizeOptions();
        NavBreadcrumb.ItemsSource = _breadcrumbs;
        EntryList.ItemsSource = Vm.Entries;
        RecentEntriesList.ItemsSource = _recentEntries;
        PersonActorList.ItemsSource = _personActorEntries;
        PersonDirectorList.ItemsSource = _personDirectorEntries;
        EntityWorksList.ItemsSource = _entityEntries;
        Vm.PropertyChanged += OnVmPropertyChanged;
        Navigator.Changed += OnNavigationChanged;
        SyncVmState();
        RenderNavigation(Navigator.Snapshot);
        ApplyResponsiveLayout();
    }

    // ---------------------------------------------------------------- 页面导航

    /// <summary>主窗口切到媒体库视图后调用：刷新当前页数据（主页统计/当前详情）。</summary>
    public async Task OnLibraryShownAsync()
    {
        if (!await Workspace.ConfirmDiscardDraftAsync()) return;
        await Navigator.RefreshCurrentAsync();
    }

    /// <summary>导航快照变化：视图按快照重新渲染页面、标题、编辑态与各页内容。</summary>
    private void OnNavigationChanged(LibraryNavigationSnapshot snapshot) => RenderNavigation(snapshot);

    private void RenderNavigation(LibraryNavigationSnapshot snapshot)
    {
        SyncBreadcrumbs(snapshot.Breadcrumbs);
        RenderScopeBar(snapshot);
        ShowPage(snapshot.Page);
        switch (snapshot.Page)
        {
            case LibraryPage.Home:
                RenderHome(snapshot.Home);
                break;
            case LibraryPage.EntryDetail:
                RenderEntryDetail();
                break;
            case LibraryPage.Person:
                RenderPersonPage(snapshot.Person);
                break;
            case LibraryPage.NamedEntity:
                RenderEntityPage(snapshot.Entity);
                break;
        }
        ApplyEditModeToCurrentPage();
        UpdatePager();
    }

    private void SyncBreadcrumbs(IReadOnlyList<LibraryBreadcrumb> crumbs)
    {
        if (_breadcrumbs.Count == crumbs.Count)
        {
            bool same = true;
            for (int i = 0; i < crumbs.Count; i++)
            {
                if (_breadcrumbs[i] != crumbs[i])
                {
                    same = false;
                    break;
                }
            }
            if (same) return;
        }
        _breadcrumbs.Clear();
        foreach (var crumb in crumbs)
            _breadcrumbs.Add(crumb);
    }

    private void RenderScopeBar(LibraryNavigationSnapshot snapshot)
    {
        bool scoped = snapshot.Page == LibraryPage.Browse && !snapshot.Scope.IsAll;
        ScopeBar.Visibility = Vis(scoped);
        if (!scoped) return;
        ScopeLabelText.Text = snapshot.Scope.Label;
        ScopeProfileButton.Visibility = Vis(snapshot.Scope.HasProfile);
        ScopeProfileButton.Content = snapshot.Scope.Kind == BrowseScopeKind.Person ? "人员资料" : "资料页";
    }

    private void InitPageSizeOptions()
    {
        _syncingPageSize = true;
        try
        {
            PageSizeBox.Items.Clear();
            foreach (int size in LibraryWorkspace.PageSizeOptions)
                PageSizeBox.Items.Add(new ComboBoxItem { Content = $"{size} 条", Tag = size });
            SelectPageSizeCore(Workspace.PageSize);
        }
        finally
        {
            _syncingPageSize = false;
        }
    }

    private void SelectPageSizeCore(int size)
    {
        for (int i = 0; i < PageSizeBox.Items.Count; i++)
        {
            if (PageSizeBox.Items[i] is ComboBoxItem { Tag: int value } && value == size)
            {
                if (PageSizeBox.SelectedIndex != i)
                    PageSizeBox.SelectedIndex = i;
                return;
            }
        }
    }

    private void UpdatePager()
    {
        if (PageInfoTextBlock == null) return;
        PagerBar.Visibility = Vis(Navigator.CurrentPage == LibraryPage.Browse);
        PageInfoTextBlock.Text = Vm.PageInfoText;
        PrevPageButton.IsEnabled = Vm.HasPrev;
        NextPageButton.IsEnabled = Vm.HasMore;
        _syncingPageSize = true;
        try
        {
            SelectPageSizeCore(Vm.PageSize);
        }
        finally
        {
            _syncingPageSize = false;
        }
    }

    private async void OnBreadcrumbItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is LibraryBreadcrumb { Target: { } target, IsCurrent: false })
            await Navigator.GoToBreadcrumbAsync(target);
    }

    private async void OnScopeProfileClick(object sender, RoutedEventArgs e)
    {
        var scope = Navigator.Snapshot.Scope;
        LibraryNavTarget? target = scope.Kind switch
        {
            BrowseScopeKind.Category => LibraryNavTarget.Entity(LibraryStore.EntityCategory, scope.Id),
            BrowseScopeKind.Series => LibraryNavTarget.Entity(LibraryStore.EntitySeries, scope.Id),
            BrowseScopeKind.Publisher => LibraryNavTarget.Entity(LibraryStore.EntityPublisher, scope.Id),
            BrowseScopeKind.Person => LibraryNavTarget.Person(scope.Id),
            _ => null,
        };
        if (target != null)
            await Navigator.GoAsync(target);
    }

    private async void OnScopeClearClick(object sender, RoutedEventArgs e) =>
        await Navigator.GoAsync(LibraryNavTarget.Browse);

    private async void OnEntryScopeLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowseScope scope })
            await Navigator.GoAsync(LibraryNavTarget.Scoped(scope));
    }

    private async void OnPrevPageClick(object sender, RoutedEventArgs e) =>
        await Workspace.GoToPageAsync(Math.Max(0, Vm.PageIndex - 1));

    private async void OnNextPageClick(object sender, RoutedEventArgs e) =>
        await Workspace.GoToPageAsync(Vm.PageIndex + 1);

    private async void OnPageSizeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPageSize) return;
        if (PageSizeBox.SelectedItem is ComboBoxItem { Tag: int size })
            await Workspace.SetPageSizeAsync(size);
    }

    private void ShowPage(LibraryPage page)
    {
        HomePanel.Visibility = Vis(page == LibraryPage.Home);
        BrowsePagePanel.Visibility = Vis(page == LibraryPage.Browse);
        EntryDetailPanel.Visibility = Vis(page == LibraryPage.EntryDetail);
        PersonPagePanel.Visibility = Vis(page == LibraryPage.Person);
        EntityPagePanel.Visibility = Vis(page == LibraryPage.NamedEntity);
        UpdateBrowseEmptyHint();
    }

    // ---------------------------------------------------------------- 自测接缝

    internal bool HasNamedControl(string name) => FindName(name) is not null;

    internal bool OpenVideoButtonPassive => !OpenVideoButton.AllowFocusOnInteraction;

    internal bool EntryEditHeaderVisibleInEdit => EntryEditHeaderBar.Visibility == Visibility.Visible
        && SaveButton.Visibility == Visibility.Visible && CancelEditButton.Visibility == Visibility.Visible;

    internal double DetailEditScrollOffset => EntryDetailScroll.VerticalOffset;

    internal void SimulateRatingClickForSelfTest(double x) => RatingStars.ApplyPointerAt(x);

    internal double ViewportWidth => ActualWidth;

    internal double HomeViewportWidth => HomePanel.ViewportWidth;

    internal double DetailViewportWidth => EntryDetailScroll.ViewportWidth;

    internal double PersonViewportWidth => PersonPagePanel.ViewportWidth;

    internal double EntityViewportWidth => EntityPagePanel.ViewportWidth;

    internal double HomeCenterError => CenterError(HomeContentPanel, HomePanel);

    internal double DetailCenterError => CenterError(EntryDetailContentPanel, EntryDetailScroll);

    internal double PersonCenterError => CenterError(PersonContentPanel, PersonPagePanel);

    internal double EntityCenterError => CenterError(EntityContentPanel, EntityPagePanel);

    private static double CenterError(FrameworkElement panel, ScrollViewer host)
    {
        if (host.ViewportWidth <= 0 || panel.ActualWidth <= 0) return double.NaN;
        double left = panel.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        return Math.Abs(left - (host.ViewportWidth - panel.ActualWidth) / 2);
    }

    internal double HomeContentWidth => HomeContentPanel.ActualWidth;

    internal double DetailContentWidth => EntryDetailContentPanel.ActualWidth;

    internal double PersonContentWidth => PersonContentPanel.ActualWidth;

    internal double EntityContentWidth => EntityContentPanel.ActualWidth;

    internal int PersonWorksColumns => _personWorksColumns;

    internal int FilterFieldColumns => _filterFieldColumns;

    internal int HomeStatColumns => _homeStatsColumns;

    internal int EntryViewCardColumns => _entryViewCardColumns;

    internal bool PageHorizontalScrollDisabled =>
        HomePanel.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled
        && EntryDetailScroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled
        && PersonPagePanel.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled
        && EntityPagePanel.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled;

    // ---------------------------------------------------------------- 响应式布局（内容宽度断点：紧凑 <1000 / 标准 / 宽屏 ≥1400）

    private const double HomeMaxWidth = 1600, BrowseMaxWidth = 1600, EntryDetailMaxWidth = 1440,
        PersonMaxWidth = 1280, EntityMaxWidth = 1280;
    private const double CompactContentWidth = 1000, WideContentWidth = 1400;

    private int _homeStatsColumns;
    private int _filterFieldColumns;
    private int _entryViewCardColumns;
    private int _personWorksColumns;

    private static readonly string[] FilterFieldNames =
    [
        "FilterCodeField", "FilterActorField", "FilterDirectorField", "FilterCategoryField", "FilterDurationField",
        "FilterResolutionField", "FilterVideoCodecField", "FilterAudioCodecField", "FilterFileStatusField", "FilterEntryFlagField",
    ];

    private void ApplyResponsiveLayout()
    {
        if (ActionBarGrid is null) return;
        double width = ActualWidth > 0 ? ActualWidth : 1200;
        bool compact = width < 1080, wide = width >= 1440, barCompact = width < 1160;

        // 操作栏：窄窗口把次要备份/重定位操作收进「更多」菜单，避免横向溢出
        (RelocateHistoryButton.Visibility, RelocateDirectoryButton.Visibility, ExportBackupButton.Visibility,
            ImportBackupButton.Visibility, OverflowActionsButton.Visibility) = barCompact
            ? (Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed, Visibility.Collapsed, Visibility.Visible)
            : (Visibility.Visible, Visibility.Visible, Visibility.Visible, Visibility.Visible, Visibility.Collapsed);
        if (CountTextBlock is not null)
            CountTextBlock.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

        // 每页按内容类型设合理最大宽度：不到上限撑满可用宽度，超过上限水平居中
        double leftRight = compact ? 12 : wide ? 24 : 20;
        double top = compact ? 12 : wide ? 20 : 16;
        double bottom = compact ? 16 : wide ? 24 : 20;
        SetupContentHost(HomeContentHost, HomeMaxWidth, leftRight, top, bottom);
        SetupContentHost(EntryDetailContentHost, EntryDetailMaxWidth, leftRight, top, bottom);
        SetupContentHost(PersonContentHost, PersonMaxWidth, leftRight, top, bottom);
        SetupContentHost(EntityContentHost, EntityMaxWidth, leftRight, top, bottom);
        EntryEditHeaderHost.Margin = new Thickness(leftRight, 0, leftRight, 0);

        // 列数按内容宽度切换（与最大宽度后的落位一致，不随窗口继续变化）
        double available = Math.Max(0, width - leftRight * 2);
        double homeContent = Math.Min(available, HomeMaxWidth);
        double browseContent = Math.Min(available, BrowseMaxWidth);
        double detailContent = Math.Min(available, EntryDetailMaxWidth);
        double personContent = Math.Min(available, PersonMaxWidth);

        ArrangeHomeStats(homeContent < CompactContentWidth ? 2 : 5);
        ArrangeFilterFields(browseContent < CompactContentWidth ? 2 : 5);
        ArrangeEntryViewCards(detailContent < CompactContentWidth ? 1 : detailContent >= WideContentWidth ? 3 : 2);
        ArrangePersonWorks(personContent < CompactContentWidth ? 1 : 2);

        RecentEntriesList.MaxHeight = compact ? 280 : wide ? 480 : 360;
        EntryCoverBorder.Width = compact ? 180 : 240;
        EntryCoverBorder.Height = compact ? 105 : 140;
        EntryCoverBorder.Margin = default;
        PersonActorList.MaxHeight = compact ? 240 : wide ? 420 : 320;
        PersonDirectorList.MaxHeight = compact ? 240 : wide ? 420 : 320;
        EntityWorksList.MaxHeight = compact ? 340 : wide ? 600 : 460;
    }

    private static void SetupContentHost(CenteredContentHost host, double maxWidth, double leftRight, double top, double bottom)
    {
        host.MaxContentWidth = maxWidth;
        host.HorizontalAlignment = HorizontalAlignment.Stretch;
        host.Margin = new Thickness(leftRight, top, leftRight, bottom);
    }

    private void ArrangeHomeStats(int cols)
    {
        if (HomeStatsGrid is null || _homeStatsColumns == cols) return;
        _homeStatsColumns = cols;
        int rows = cols == 2 ? 3 : 1;
        RebuildGrid(HomeStatsGrid, cols, rows);
        if (cols == 2)
        {
            Place(StatTotalCard, 0, 0, 1);
            Place(StatDurationCard, 0, 1, 1);
            Place(StatPeopleCard, 1, 0, 1);
            Place(StatTaxonomyCard, 1, 1, 1);
            Place(StatRatingCard, 2, 0, 2);
        }
        else
        {
            Place(StatTotalCard, 0, 0, 1);
            Place(StatDurationCard, 0, 1, 1);
            Place(StatPeopleCard, 0, 2, 1);
            Place(StatTaxonomyCard, 0, 3, 1);
            Place(StatRatingCard, 0, 4, 1);
        }
    }

    private void ArrangeFilterFields(int cols)
    {
        if (FilterFieldsGrid is null || _filterFieldColumns == cols) return;
        _filterFieldColumns = cols;
        int rows = (FilterFieldNames.Length + cols - 1) / cols;
        RebuildGrid(FilterFieldsGrid, cols, rows);
        for (int i = 0; i < FilterFieldNames.Length; i++)
        {
            if (FindName(FilterFieldNames[i]) is FrameworkElement field)
                Place(field, i / cols, i % cols, 1);
        }
    }

    private void ArrangeEntryViewCards(int cols)
    {
        if (EntryViewCardsGrid is null || _entryViewCardColumns == cols) return;
        _entryViewCardColumns = cols;
        int rows = cols switch { 1 => 3, 2 => 2, _ => 1 };
        RebuildGrid(EntryViewCardsGrid, cols, rows);
        if (cols == 1)
        {
            Place(EntryInfoCard, 0, 0, 1);
            Place(EntryMediaCard, 1, 0, 1);
            Place(EntryTechCard, 2, 0, 1);
        }
        else if (cols == 2)
        {
            Place(EntryInfoCard, 0, 0, 1);
            Place(EntryMediaCard, 0, 1, 1);
            Place(EntryTechCard, 1, 0, 2);
        }
        else
        {
            Place(EntryInfoCard, 0, 0, 1);
            Place(EntryMediaCard, 0, 1, 1);
            Place(EntryTechCard, 0, 2, 1);
        }
    }

    private void ArrangePersonWorks(int cols)
    {
        if (PersonWorksGrid is null || _personWorksColumns == cols) return;
        _personWorksColumns = cols;
        int rows = cols == 1 ? 2 : 1;
        RebuildGrid(PersonWorksGrid, cols, rows);
        Place(PersonActorWorksPanel, 0, 0, 1);
        Place(PersonDirectorWorksPanel, cols == 1 ? 1 : 0, cols == 1 ? 0 : 1, 1);
    }

    private static void RebuildGrid(Grid grid, int columns, int rows)
    {
        grid.ColumnDefinitions.Clear();
        for (int i = 0; i < columns; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Clear();
        for (int i = 0; i < rows; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    }

    private static void Place(FrameworkElement element, int row, int column, int columnSpan)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private async Task RefreshCurrentPageDataAsync() => await Navigator.RefreshCurrentAsync();

    // ---------------------------------------------------------------- 主页

    private void RenderHome(HomeSummary? summary)
    {
        if (summary == null) return;
        StatTotalText.Text = summary.TotalEntries.ToString("N0", CultureInfo.InvariantCulture);
        StatStatusText.Text = $"在线 {summary.OnlineCount} · 丢失 {summary.MissingCount} · 待关联 {summary.PendingCount}";
        StatDurationText.Text = FormatTotalDuration(summary.TotalDurationSeconds);
        StatSizeText.Text = MediaProbe.FormatSize(summary.TotalFileSize);
        StatPeopleText.Text = summary.PeopleCount.ToString("N0", CultureInfo.InvariantCulture);
        StatPeopleSubText.Text = $"演员 {summary.ActorCount} · 导演 {summary.DirectorCount}";
        StatTaxonomyText.Text = $"类别 {summary.CategoryCount} · 系列 {summary.SeriesCount} · 出版商 {summary.PublisherCount}";
        StatWatchText.Text = $"已看 {summary.WatchedCount}";
        StatRatingText.Text = summary.AverageRating is double avg
            ? $"平均 {avg:0.0} / 10（{summary.RatedCount} 条已评分）"
            : "暂无评分";
        StatExtraText.Text = $"预览图/人员图片随备份导出 · 视频不导出";
        _recentEntries.Clear();
        foreach (var entry in summary.RecentEntries)
            _recentEntries.Add(entry);
        BuildHomeQuickLinks(summary);
    }

    private void BuildHomeQuickLinks(HomeSummary summary)
    {
        HomeQuickLinksPanel.Children.Clear();
        AddHomeScopeLink($"全部 {summary.TotalEntries}", BrowseScope.All);
        AddHomeScopeLink($"在线 {summary.OnlineCount}", BrowseScope.FileStatus(LibraryStore.StatusOnline));
        AddHomeScopeLink($"丢失 {summary.MissingCount}", BrowseScope.FileStatus(LibraryStore.StatusMissing));
        AddHomeScopeLink($"待关联 {summary.PendingCount}", BrowseScope.FileStatus(LibraryStore.StatusPending));
        AddHomeScopeLink($"已看 {summary.WatchedCount}", BrowseScope.Watched());
        AddHomeScopeLink($"已评分 {summary.RatedCount}", BrowseScope.Rated());
    }

    private void AddHomeScopeLink(string label, BrowseScope scope)
    {
        var link = new HyperlinkButton { Content = label, Tag = scope, Padding = new Thickness(2, 0, 8, 0) };
        AutomationProperties.SetAutomationId(link, "HomeScopeLink");
        link.Click += OnEntryScopeLinkClick;
        HomeQuickLinksPanel.Children.Add(link);
    }

    private static string FormatTotalDuration(double seconds)
    {
        if (seconds <= 0) return "0 分钟";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分钟"
            : $"{ts.Minutes} 分钟 {ts.Seconds} 秒";
    }

    private async Task DoHomeSearchAsync() => await Navigator.SearchAsync(HomeSearchBox.Text ?? "");

    private async void OnHomeClick(object sender, RoutedEventArgs e) => await Navigator.HomeAsync();

    private async void OnBrowseClick(object sender, RoutedEventArgs e) => await Navigator.BrowseAsync();

    private async void OnBackClick(object sender, RoutedEventArgs e) => await Navigator.BackAsync();

    private void OnHomeSearchClick(object sender, RoutedEventArgs e) => _ = DoHomeSearchAsync();

    private async void OnHomeSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await DoHomeSearchAsync();
    }

    private async void OnRecentEntryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryEntry entry)
            await Navigator.GoAsync(LibraryNavTarget.Entry(entry.Id));
    }

    // ---------------------------------------------------------------- 全部条目：筛选与列表

    private void InitFilterComboItems()
    {
        foreach (var (box, options) in new[]
        {
            (FilterResolutionBox, Vm.ResolutionOptions),
            (FilterVideoCodecBox, Vm.VideoCodecOptions),
            (FilterAudioCodecBox, Vm.AudioCodecOptions),
            (FilterFileStatusBox, Vm.FileStatusOptions),
            (FilterEntryFlagBox, Vm.EntryFlagOptions),
        })
            PopulateCombo(box, options);
    }

    private static void PopulateCombo(ComboBox box, IReadOnlyList<FilterOption> options)
    {
        box.Items.Clear();
        foreach (FilterOption opt in options)
            box.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt });
    }

    private void SyncFilterComboSelection()
    {
        _syncingFilterCombos = true;
        try
        {
            foreach (var (box, option) in new[]
            {
                (FilterResolutionBox, Vm.SelectedResolution),
                (FilterVideoCodecBox, Vm.SelectedVideoCodec),
                (FilterAudioCodecBox, Vm.SelectedAudioCodec),
                (FilterFileStatusBox, Vm.SelectedFileStatus),
                (FilterEntryFlagBox, Vm.SelectedEntryFlag),
            })
                SelectComboOption(box, option);
        }
        finally
        {
            _syncingFilterCombos = false;
        }
    }

    private static void SelectComboOption(ComboBox box, FilterOption? option)
    {
        int idx = option is null ? 0 : Enumerable.Range(0, box.Items.Count).FirstOrDefault(i =>
            box.Items[i] is ComboBoxItem { Tag: FilterOption opt } && opt.Key == option.Key, 0);
        if (box.SelectedIndex != idx) box.SelectedIndex = idx;
    }

    private void OnFilterComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFilterCombos || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: FilterOption opt } } box)
            return;
        switch (box.Name)
        {
            case nameof(FilterResolutionBox):
                Vm.SelectedResolution = opt;
                break;
            case nameof(FilterVideoCodecBox):
                Vm.SelectedVideoCodec = opt;
                break;
            case nameof(FilterAudioCodecBox):
                Vm.SelectedAudioCodec = opt;
                break;
            case nameof(FilterFileStatusBox):
                Vm.SelectedFileStatus = opt;
                break;
            case nameof(FilterEntryFlagBox):
                Vm.SelectedEntryFlag = opt;
                break;
        }
    }

    private async void OnEntryItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryEntry entry)
            await Navigator.GoAsync(LibraryNavTarget.Entry(entry.Id));
    }

    private async void OnEntrySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingList) return;
        if (EntryList.SelectedItem is LibraryEntry entry && !ReferenceEquals(Vm.SelectedEntry, entry))
        {
            if (!await Workspace.ConfirmDiscardDraftAsync())
            {
                SyncListSelection();
                return;
            }
            Vm.SelectedEntry = entry;
        }
    }

    private void UpdateBrowseEmptyHint()
    {
        bool show = Navigator.CurrentPage == LibraryPage.Browse && Vm.Entries.Count == 0;
        EmptyHintTextBlock.Text = Vm.EmptyHintText;
        EmptyHintTextBlock.Visibility = Vis(show);
    }

    // ---------------------------------------------------------------- 条目详情

    private void RenderEntryDetail()
    {
        var e = Vm.SelectedEntry;
        if (e == null) return;
        EntryHeaderText.Text = $"{e.CodeDisplay} · {e.TitleDisplay}";
        EntryHeaderSubText.Text = string.IsNullOrWhiteSpace(e.TitleZh) ? "" : "中文译名：" + e.TitleZh;
        EntryEditHeaderSummary.Text = $"{e.CodeDisplay} · {e.TitleDisplay}" + (string.IsNullOrWhiteSpace(e.TitleZh) ? "" : " · " + e.TitleZh);
        EntryViewTitle.Text = e.TitleDisplay;
        EntryViewTitleZh.Text = string.IsNullOrWhiteSpace(e.TitleZh) ? "" : e.TitleZh;
        EntryViewMetaLine.Text = string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(e.ReleaseDate) ? "" : "发行 " + e.ReleaseDate,
            e.WatchCount > 0 ? $"观看 {e.WatchCount} 次" : "",
            string.IsNullOrWhiteSpace(e.LastWatchedAt) ? "" : "上次观看 " + ActivityItem.FormatLocal(e.LastWatchedAt),
        }.Where(s => s.Length > 0));
        BuildEntryMetaLinks(e);
        EntrySeriesLink.Content = string.IsNullOrWhiteSpace(e.SeriesName) ? "" : "系列：" + e.SeriesName;
        EntrySeriesLink.Visibility = Vis(e.SeriesId is long && !string.IsNullOrWhiteSpace(e.SeriesName));
        EntryPublisherLink.Content = string.IsNullOrWhiteSpace(e.PublisherName) ? "" : "出版商：" + e.PublisherName;
        EntryPublisherLink.Visibility = Vis(e.PublisherId is long && !string.IsNullOrWhiteSpace(e.PublisherName));
        EntryViewMagnet.Text = string.IsNullOrWhiteSpace(e.Magnet) ? "磁力链接：（无）" : "磁力链接：\n" + e.Magnet;
        EntryWatchProgressText.Text = e.WatchProgressDisplay;
        EntryLanguageText.Text = e.LanguageDisplay;
        EntryEditedText.Text = e.LastEditedDisplay;
        EntryNotesText.Text = string.IsNullOrWhiteSpace(e.Notes) ? "（无）" : e.Notes;
        EntryContentText.Text = string.IsNullOrWhiteSpace(e.Content) ? "（无）" : e.Content;
        BuildEntryRelations(e);
        EntryViewSourceText.Text = e.SourceEntryId is long sid ? $"来源：由来源条目 #{sid} 的合并导出自动入库" : "";
        EntryViewSourceText.Visibility = Vis(e.SourceEntryId is long);
        FillEntryLinks(EntryActorsPanel, e.Actors, e.ActorIds,
            (id, name) => _ = Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Person(id, name, LibraryStore.RoleActor))));
        FillEntryLinks(EntryDirectorsPanel, e.Directors, e.DirectorIds,
            (id, name) => _ = Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Person(id, name, LibraryStore.RoleDirector))));
        FillEntryLinks(EntryCategoriesPanel, e.Categories, e.CategoryIds,
            (id, name) => _ = Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Category(id, name))));
        SetImageSource(EntryCoverImage, EntryCoverPlaceholder, e.Images.FirstOrDefault());
        DetailStatusText.Text = Vm.StatusTextDetail;
        TechnicalSummaryText.Text = Vm.TechnicalSummary;
        BuildEntryTechLinks(e);
        FilePathBox.Text = Vm.FilePath;
        EntryPathHistoryText.Visibility = Vis(e.PathHistory.Count > 0);
        EntryPathHistoryText.Text = e.PathHistory.Count == 0 ? "" : "历史位置：\n" + string.Join("\n", e.PathHistory);
        OriginalFileNameBox.Text = Vm.OriginalFileName;
        FingerprintBox.Text = Vm.Fingerprint;
        CreatedAtTextBlock.Text = Vm.CreatedAtText;
        UpdatedAtTextBlock.Text = Vm.UpdatedAtText;
        FileModifiedTextBlock.Text = Vm.FileModifiedText;
        LinkFileButton.Visibility = Vis(!Vm.HasOriginalFile);
        foreach (var button in new[] { PlayInAppButton, EditButton, OpenSystemButton, ReprobeButton })
            button.Visibility = Vis(Vm.HasOriginalFile);
        PushInputs();
        ApplyEditModeToCurrentPage();
    }

    private void BuildEntryMetaLinks(LibraryEntry e)
    {
        EntryMetaLinksPanel.Children.Clear();
        if (!string.IsNullOrWhiteSpace(e.Code))
            AddScopeLink(EntryMetaLinksPanel, "编号 " + e.Code, BrowseScope.Code(e.Code));
        else
            AddPlainText(EntryMetaLinksPanel, e.CodeDisplay);
        if (e.Rating is int rating)
            AddScopeLink(EntryMetaLinksPanel, $"评分 {rating}/10", BrowseScope.Rating(rating));
        else
            AddPlainText(EntryMetaLinksPanel, "未评分");
        if (e.Watched)
            AddScopeLink(EntryMetaLinksPanel, "已看", BrowseScope.Watched());
        else
            AddPlainText(EntryMetaLinksPanel, "未看");
        AddScopeLink(EntryMetaLinksPanel, e.SubtitleDisplay, BrowseScope.Subtitle(e.HasSubtitles));
        AddScopeLink(EntryMetaLinksPanel, "状态：" + e.StatusText, BrowseScope.FileStatus(e.FileStatus));
    }

    private void BuildEntryRelations(LibraryEntry e)
    {
        EntryRelationsPanel.Children.Clear();
        if (e.ContentGroupCodes.Count == 0 && e.SegmentMatches.Count == 0)
        {
            AddPlainText(EntryRelationsPanel, "（无）");
            return;
        }
        if (e.ContentGroupCodes.Count > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            AddPlainText(row, "同内容组：");
            for (int i = 0; i < e.ContentGroupCodes.Count; i++)
            {
                string reference = e.ContentGroupCodes[i];
                long memberId = i < e.ContentGroupMemberIds.Count ? e.ContentGroupMemberIds[i] : 0;
                string title = i < e.ContentGroupMemberTitles.Count ? e.ContentGroupMemberTitles[i] : "";
                string label = title.Length > 0 ? title : reference;
                if (memberId > 0)
                {
                    var memberLink = new HyperlinkButton { Content = label, Padding = new Thickness(0, 0, 4, 0) };
                    AutomationProperties.SetAutomationId(memberLink, "EntryRelationLinkButton");
                    memberLink.Click += async (_, _) => await Navigator.GoAsync(LibraryNavTarget.Entry(memberId));
                    row.Children.Add(memberLink);
                }
                else
                {
                    AddPlainText(row, label);
                }
            }
            EntryRelationsPanel.Children.Add(row);
        }
        foreach (var m in e.SegmentMatches)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            string kind = m.MatchKind switch
            {
                LibraryStore.MatchKindContains => "包含",
                LibraryStore.MatchKindContainedBy => "被包含于",
                _ => "片段交叠",
            };
            AddPlainText(row, kind);
            long relatedId = m.RelatedEntryId;
            string relatedLabel = m.RelatedTitle.Length > 0
                ? m.RelatedTitle
                : (m.RelatedCode.Length > 0 ? m.RelatedCode : EntryRelationRef.Format(m.RelatedCode, relatedId));
            var link = new HyperlinkButton { Content = relatedLabel, Padding = new Thickness(0, 0, 4, 0) };
            AutomationProperties.SetAutomationId(link, "EntryRelationLinkButton");
            link.Click += async (_, _) => await Navigator.GoAsync(LibraryNavTarget.Entry(relatedId));
            row.Children.Add(link);
            AddPlainText(row, $"{TimeText(m.FromStart, m.FromEnd)} ↔ {TimeText(m.ToStart, m.ToEnd)}{m.Note}");
            EntryRelationsPanel.Children.Add(row);
        }
    }

    private void BuildEntryTechLinks(LibraryEntry e)
    {
        EntryTechLinksPanel.Children.Clear();
        if (e.Width > 0 && e.Height > 0)
        {
            string key = ResolutionKey(e);
            if (key.Length > 0)
                AddScopeLink(EntryTechLinksPanel, e.ResolutionText, BrowseScope.Resolution(key, ResolutionLabel(key)));
        }
        if (e.VideoCodec.Length > 0)
            AddScopeLink(EntryTechLinksPanel, e.VideoCodecDisplay, BrowseScope.VideoCodec(e.VideoCodec.ToLowerInvariant(), e.VideoCodecDisplay));
        if (e.AudioCodec.Length > 0)
        {
            string codec = e.AudioCodec.ToLowerInvariant();
            AddScopeLink(EntryTechLinksPanel, codec.ToUpperInvariant(), BrowseScope.AudioCodec(codec, codec.ToUpperInvariant()));
        }
        else
        {
            AddScopeLink(EntryTechLinksPanel, "无音频", BrowseScope.AudioCodec("none", "无音频"));
        }
    }

    private static string ResolutionKey(LibraryEntry e)
    {
        if (e.Width >= 3840 && e.Height >= 2160) return "4k";
        if (e.Width >= 1920 && e.Height >= 1080) return "1080p";
        if (e.Width >= 1280 && e.Height >= 720) return "720p";
        if (e.Height > 0 && e.Height < 720) return "sd";
        return "";
    }

    private static string ResolutionLabel(string key) => key switch
    {
        "4k" => "4K",
        "1080p" => "1080p",
        "720p" => "720p",
        "sd" => "SD",
        _ => key,
    };

    private void AddScopeLink(Panel panel, string label, BrowseScope scope)
    {
        var link = new HyperlinkButton { Content = label, Tag = scope, Padding = new Thickness(0, 0, 6, 0) };
        AutomationProperties.SetAutomationId(link, "EntryScopeLinkButton");
        link.Click += OnEntryScopeLinkClick;
        panel.Children.Add(link);
    }

    private static void AddPlainText(Panel panel, string text) =>
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Opacity = 0.8 });

    private static void FillEntryLinks(Panel panel, List<string> names, List<long> ids, Action<long, string> navigate)
    {
        panel.Children.Clear();
        if (names.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "（无）", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            return;
        }
        for (int i = 0; i < names.Count; i++)
        {
            long id = i < ids.Count ? ids[i] : 0;
            if (id <= 0)
            {
                panel.Children.Add(new TextBlock { Text = names[i], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                continue;
            }
            long capturedId = id;
            string capturedName = names[i];
            var link = new HyperlinkButton { Content = capturedName, Padding = new Thickness(0, 0, 4, 0), Tag = capturedId };
            AutomationProperties.SetAutomationId(link, "EntryEntityLinkButton");
            link.Click += (_, _) => navigate(capturedId, capturedName);
            panel.Children.Add(link);
        }
    }

    private void SetImageSource(Image image, TextBlock? placeholder, string? asset)
    {
        BitmapImage? bitmap = null;
        if (AssetStore.IsValidAssetName(asset))
        {
            string path = Workspace.Assets.PathOf(asset);
            if (File.Exists(path))
            {
                try
                {
                    bitmap = new BitmapImage(new Uri(path));
                }
                catch
                {
                    bitmap = null;
                }
            }
        }
        image.Source = bitmap;
        if (placeholder != null)
            placeholder.Visibility = Vis(bitmap == null);
    }

    private void BuildEntryImagesEditPanel()
    {
        EntryImagesEditPanel.Children.Clear();
        var e = Vm.SelectedEntry;
        if (e == null) return;
        long entryId = e.Id;
        for (int i = 0; i < e.Images.Count; i++)
        {
            string asset = e.Images[i];
            if (!AssetStore.IsValidAssetName(asset)) continue;
            string path = Workspace.Assets.PathOf(asset);
            if (!File.Exists(path)) continue;
            var stack = new StackPanel { Spacing = 4, Width = 150 };
            try
            {
                stack.Children.Add(new Image
                {
                    Width = 150,
                    Height = 84,
                    Stretch = Stretch.UniformToFill,
                    Source = new BitmapImage(new Uri(path)),
                });
            }
            catch
            {
                /* 损坏图片留空占位 */
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = i == 0 ? "封面" : $"图 {i + 1}",
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.8,
            });
            var remove = new Button { Content = "移除", Tag = asset, Padding = new Thickness(8, 2, 8, 2) };
            AutomationProperties.SetAutomationId(remove, "EntryImageRemoveButton");
            string capturedAsset = asset;
            remove.Click += async (_, _) =>
            {
                await Workspace.RemoveEntryImageAsync(entryId, capturedAsset);
                await Workspace.RefreshSelectedImagesAsync(entryId);
            };
            row.Children.Add(remove);
            stack.Children.Add(row);
            EntryImagesEditPanel.Children.Add(stack);
        }
    }

    private async void OnEntrySeriesClick(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry is { SeriesId: long id, SeriesName.Length: > 0 } entry)
            await Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Series(id, entry.SeriesName)));
    }

    private async void OnEntryPublisherClick(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry is { PublisherId: long id, PublisherName.Length: > 0 } entry)
            await Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Publisher(id, entry.PublisherName)));
    }

    private void OnEntryEditClick(object sender, RoutedEventArgs e) => EditModeToggle.IsChecked = true;

    private async void OnCancelEditClick(object sender, RoutedEventArgs e) => await Navigator.CancelEditAsync();

    private async void OnAddEntryImageClick(object sender, RoutedEventArgs e)
    {
        long entryId = Navigator.Snapshot.CurrentEntryId;
        var files = await PickImagesAsync(multiple: true);
        if (files.Count == 0) return;
        bool any = false;
        foreach (string file in files)
        {
            string? asset = await Workspace.AddEntryImageAsync(entryId, file);
            if (asset == null) break;
            any = true;
        }
        if (any) await Workspace.RefreshSelectedImagesAsync(entryId);
    }

    // ---------------------------------------------------------------- 人员页

    private void RenderPersonPage(PersonDetail? detail)
    {
        if (detail == null) return;
        var p = detail.Person;
        PersonHeaderText.Text = $"{p.Name} · 人员详情";
        PersonNameText.Text = p.Name;
        PersonRealNameText.Text = "真名：" + (string.IsNullOrWhiteSpace(p.RealName) ? "（未填写）" : p.RealName);
        PersonFormerNamesText.Text = "曾用名：" + (p.FormerNames.Count == 0 ? "（无）" : string.Join("、", p.FormerNames));
        PersonNameUsagesText.Text = "艺名：" + (p.NameUsages.Count == 0 ? "（无）" : string.Join("、", p.NameUsages.Select(u =>
            $"{u.Name}{(u.ValidFrom.Length > 0 ? "（" + u.ValidFrom : "")}{(u.ValidTo.Length > 0 ? "–" + u.ValidTo : "")}{(u.ValidFrom.Length > 0 || u.ValidTo.Length > 0 ? "）" : "")}")));
        PersonSocialText.Text = "社交账号：" + (p.SocialAccounts.Count == 0 ? "（无）" : string.Join("、", p.SocialAccounts.Select(a => $"{a.PlatformName}@{a.Handle}")));
        PersonBirthText.Text = $"生日：{(string.IsNullOrWhiteSpace(p.Birthday) ? "（未填写）" : p.Birthday)} · 出生地：{(string.IsNullOrWhiteSpace(p.Birthplace) ? "（未填写）" : p.Birthplace)}";
        PersonStatsText.Text = $"参演 {detail.ActorCount} 部 · 执导 {detail.DirectorCount} 部";
        PersonBioText.Text = string.IsNullOrWhiteSpace(p.Bio) ? "（暂无简介）" : p.Bio;
        SetImageSource(PersonAvatarImage, PersonAvatarPlaceholder, p.AvatarAsset);
        _personActorEntries.Clear();
        foreach (var e in detail.ActorEntries)
            _personActorEntries.Add(e);
        _personDirectorEntries.Clear();
        foreach (var e in detail.DirectorEntries)
            _personDirectorEntries.Add(e);
        PersonNoActorText.Visibility = Vis(detail.ActorEntries.Count == 0);
        PersonActorList.Visibility = Vis(detail.ActorEntries.Count > 0);
        PersonNoDirectorText.Visibility = Vis(detail.DirectorEntries.Count == 0);
        PersonDirectorList.Visibility = Vis(detail.DirectorEntries.Count > 0);
        PersonBrowseActorButton.Content = $"查看全部参演作品（{detail.ActorCount}）";
        PersonBrowseActorButton.Visibility = Vis(detail.ActorCount > 0);
        PersonBrowseDirectorButton.Content = $"查看全部执导作品（{detail.DirectorCount}）";
        PersonBrowseDirectorButton.Visibility = Vis(detail.DirectorCount > 0);
        PersonNameBox.Text = p.Name;
        RealNameBox.Text = p.RealName;
        FormerNamesBox.Text = string.Join("\n", p.FormerNames);
        NameUsagesBox.Text = PersonNameUsage.FormatText(p.NameUsages);
        SocialAccountsBox.Text = PersonSocialAccount.FormatText(p.SocialAccounts);
        BirthdayBox.Text = p.Birthday;
        BirthplaceBox.Text = p.Birthplace;
        BioBox.Text = p.Bio;
        RemoveAvatarButton.Visibility = Vis(p.AvatarAsset.Length > 0);
        BuildPersonPhotosEditPanel(p);
        ApplyEditModeToCurrentPage();
    }

    private void BuildPersonPhotosEditPanel(PersonRecord p)
    {
        PersonPhotosEditPanel.Children.Clear();
        long personId = p.Id;
        foreach (string asset in p.Photos)
        {
            if (!AssetStore.IsValidAssetName(asset)) continue;
            string path = Workspace.Assets.PathOf(asset);
            if (!File.Exists(path)) continue;
            var stack = new StackPanel { Spacing = 4, Width = 150 };
            try
            {
                stack.Children.Add(new Image
                {
                    Width = 150,
                    Height = 100,
                    Stretch = Stretch.UniformToFill,
                    Source = new BitmapImage(new Uri(path)),
                });
            }
            catch
            {
                /* 损坏图片留空占位 */
            }
            var remove = new Button { Content = "移除", Tag = asset, Padding = new Thickness(8, 2, 8, 2) };
            AutomationProperties.SetAutomationId(remove, "PersonImageRemoveButton");
            string capturedAsset = asset;
            remove.Click += async (_, _) =>
            {
                await Workspace.RemovePersonImageAsync(personId, capturedAsset, avatar: false);
                await Navigator.RefreshCurrentAsync();
            };
            stack.Children.Add(remove);
            PersonPhotosEditPanel.Children.Add(stack);
        }
    }

    private async void OnPersonEditClick(object sender, RoutedEventArgs e) => EditModeToggle.IsChecked = true;

    private async void OnSavePersonClick(object sender, RoutedEventArgs e)
    {
        if (Navigator.Snapshot.Person is null) return;
        var input = new PersonUpdateInput
        {
            Name = PersonNameBox.Text ?? "",
            RealName = RealNameBox.Text ?? "",
            FormerNames = LibraryStore.ParseNameList(FormerNamesBox.Text),
            NameUsageText = NameUsagesBox.Text ?? "",
            SocialAccountText = SocialAccountsBox.Text ?? "",
            Birthday = BirthdayBox.Text ?? "",
            Birthplace = BirthplaceBox.Text ?? "",
            Bio = BioBox.Text ?? "",
        };
        await Navigator.SavePersonAsync(input);
    }

    private async void OnCancelPersonEditClick(object sender, RoutedEventArgs e) => await Navigator.CancelEditAsync();

    private async void OnSetAvatarClick(object sender, RoutedEventArgs e)
    {
        var files = await PickImagesAsync(multiple: false);
        if (files.Count == 0) return;
        if (await Workspace.SetPersonAvatarAsync(Navigator.Snapshot.CurrentPersonId, files[0]))
            await Navigator.RefreshCurrentAsync();
    }

    private async void OnRemoveAvatarClick(object sender, RoutedEventArgs e)
    {
        var person = Navigator.Snapshot.Person;
        if (person == null || person.Person.AvatarAsset.Length == 0) return;
        await Workspace.RemovePersonImageAsync(Navigator.Snapshot.CurrentPersonId, person.Person.AvatarAsset, avatar: true);
        await Navigator.RefreshCurrentAsync();
    }

    private async void OnAddPersonPhotoClick(object sender, RoutedEventArgs e)
    {
        var files = await PickImagesAsync(multiple: true);
        if (files.Count == 0) return;
        bool any = false;
        foreach (string file in files)
        {
            if (!await Workspace.AddPersonPhotoAsync(Navigator.Snapshot.CurrentPersonId, file)) break;
            any = true;
        }
        if (any) await Navigator.RefreshCurrentAsync();
    }

    private async void OnPersonBrowseActorClick(object sender, RoutedEventArgs e)
    {
        if (Navigator.Snapshot.Person is { } detail)
            await Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Person(detail.Person.Id, detail.Person.Name, LibraryStore.RoleActor)));
    }

    private async void OnPersonBrowseDirectorClick(object sender, RoutedEventArgs e)
    {
        if (Navigator.Snapshot.Person is { } detail)
            await Navigator.GoAsync(LibraryNavTarget.Scoped(BrowseScope.Person(detail.Person.Id, detail.Person.Name, LibraryStore.RoleDirector)));
    }

    private async void OnWorkItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryEntry entry)
            await Navigator.GoAsync(LibraryNavTarget.Entry(entry.Id));
    }

    // ---------------------------------------------------------------- 类别/系列/出版商页

    private void RenderEntityPage(NamedEntityDetail? detail)
    {
        if (detail == null) return;
        string label = LibraryNavigator.EntityLabel(detail.Kind);
        EntityHeaderText.Text = $"{label}详情";
        EntityEditHeaderText.Text = $"编辑{label}名称与说明";
        EntityNameText.Text = detail.Name;
        EntityStatsText.Text = detail.AverageRating is double avg
            ? $"{detail.EntryCount} 部作品 · 平均评分 {avg:0.0} / 10"
            : $"{detail.EntryCount} 部作品";
        EntityDescriptionText.Text = string.IsNullOrWhiteSpace(detail.Description) ? "（暂无说明）" : detail.Description;
        bool isCategory = string.Equals(detail.Kind, LibraryStore.EntityCategory, StringComparison.OrdinalIgnoreCase);
        EntityAliasesText.Text = isCategory
            ? "别名：" + (detail.Aliases.Count == 0 ? "（无）" : string.Join("、", detail.Aliases))
            : "";
        EntityAliasesText.Visibility = Vis(isCategory);
        EntityAliasesEditPanel.Visibility = Vis(isCategory);
        _entityEntries.Clear();
        foreach (var e in detail.Entries)
            _entityEntries.Add(e);
        EntityNoWorksText.Visibility = Vis(detail.Entries.Count == 0);
        EntityWorksList.Visibility = Vis(detail.Entries.Count > 0);
        EntityBrowseAllButton.Content = $"查看全部作品（{detail.EntryCount}）";
        EntityBrowseAllButton.Visibility = Vis(detail.EntryCount > 0);
        EntityNameBox.Text = detail.Name;
        EntityDescriptionBox.Text = detail.Description;
        EntityAliasesBox.Text = string.Join("\n", detail.Aliases);
        ApplyEditModeToCurrentPage();
    }

    private async void OnEntityEditClick(object sender, RoutedEventArgs e) => EditModeToggle.IsChecked = true;

    private async void OnEntityBrowseAllClick(object sender, RoutedEventArgs e)
    {
        if (Navigator.Snapshot.Entity is not { } detail) return;
        BrowseScope scope = detail.Kind switch
        {
            LibraryStore.EntitySeries => BrowseScope.Series(detail.Id, detail.Name),
            LibraryStore.EntityPublisher => BrowseScope.Publisher(detail.Id, detail.Name),
            _ => BrowseScope.Category(detail.Id, detail.Name),
        };
        await Navigator.GoAsync(LibraryNavTarget.Scoped(scope));
    }

    private async void OnSaveEntityClick(object sender, RoutedEventArgs e)
    {
        if (Navigator.Snapshot.Entity is null) return;
        var aliases = LibraryStore.ParseNameList(EntityAliasesBox.Text);
        await Navigator.SaveEntityAsync(EntityNameBox.Text ?? "", EntityDescriptionBox.Text ?? "", aliases);
    }

    private async void OnCancelEntityEditClick(object sender, RoutedEventArgs e) => await Navigator.CancelEditAsync();

    // ---------------------------------------------------------------- 查看 / 编辑模式

    private async void OnEditModeToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingEditToggle) return;
        await Navigator.SetEditingAsync(EditModeToggle.IsChecked == true);
    }

    private bool _entryEditWasActive;
    private long _detailEntryId;

    private void ApplyEditModeToCurrentPage()
    {
        if (EntryViewPanel == null) return;
        bool edit = Navigator.Snapshot.IsEditing;
        _syncingEditToggle = true;
        try
        {
            if (EditModeToggle.IsChecked != edit)
                EditModeToggle.IsChecked = edit;
        }
        finally
        {
            _syncingEditToggle = false;
        }
        var page = Navigator.CurrentPage;
        if (page == LibraryPage.EntryDetail)
        {
            EntryViewPanel.Visibility = Vis(!edit);
            EntryEditPanel.Visibility = Vis(edit);
            EntryEditHeaderBar.Visibility = Vis(edit);
            long entryId = Vm.SelectedEntry?.Id ?? 0;
            if (edit && (!_entryEditWasActive || _detailEntryId != entryId))
                EntryDetailScroll.ChangeView(null, 0, null, true);
            _detailEntryId = entryId;
            if (edit)
            {
                PushInputs();
                BuildEntryImagesEditPanel();
            }
        }
        _entryEditWasActive = edit && page == LibraryPage.EntryDetail;
        if (page == LibraryPage.Person)
        {
            PersonViewPanel.Visibility = Vis(!edit);
            PersonEditPanel.Visibility = Vis(edit);
        }
        if (page == LibraryPage.NamedEntity)
        {
            EntityViewPanel.Visibility = Vis(!edit);
            EntityEditPanel.Visibility = Vis(edit);
        }
    }

    // ---------------------------------------------------------------- VM 同步与输入

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "":
                SyncVmState();
                break;
            case nameof(Vm.StatusText):
                LibraryStatusText.Text = Vm.StatusText;
                break;
            case nameof(Vm.CountText):
                CountTextBlock.Text = Vm.CountText;
                UpdateBrowseEmptyHint();
                break;
            case nameof(Vm.EmptyHintText):
                EmptyHintTextBlock.Text = Vm.EmptyHintText;
                break;
            case nameof(Vm.HasMore) or nameof(Vm.HasPrev) or nameof(Vm.PageInfoText) or nameof(Vm.PageIndex) or nameof(Vm.PageSize):
                UpdatePager();
                break;
            case nameof(Vm.HasActivity):
                ActivityPanel.Visibility = Vis(Vm.HasActivity);
                break;
            case nameof(Vm.ActivityProgress):
                ActivityProgressBar.Value = Vm.ActivityProgress;
                break;
            case nameof(Vm.ActivityText):
                ActivityTextBlock.Text = Vm.ActivityText;
                break;
            case nameof(Vm.SelectedEntry):
                SyncListSelection();
                if (Navigator.CurrentPage == LibraryPage.EntryDetail) RenderEntryDetail();
                break;
            case nameof(Vm.DetailMessage) or nameof(Vm.HasDetailMessage):
                LibraryMessageText.Text = Vm.DetailMessage;
                LibraryMessageText.Visibility = Vis(Vm.HasDetailMessage);
                break;
            case nameof(Vm.FilterKeyword) or nameof(Vm.FilterCode) or nameof(Vm.FilterActor) or nameof(Vm.FilterDirector)
                or nameof(Vm.FilterCategory) or nameof(Vm.FilterMinDuration) or nameof(Vm.FilterMaxDuration)
                or nameof(Vm.EditDraft):
                PushInputs();
                break;
            case nameof(Vm.SelectedResolution) or nameof(Vm.SelectedVideoCodec) or nameof(Vm.SelectedAudioCodec)
                or nameof(Vm.SelectedFileStatus) or nameof(Vm.SelectedEntryFlag):
                SyncFilterComboSelection();
                break;
        }
    }

    private void SyncVmState()
    {
        (LibraryStatusText.Text, CountTextBlock.Text, EmptyHintTextBlock.Text, ActivityTextBlock.Text) =
            (Vm.StatusText, Vm.CountText, Vm.EmptyHintText, Vm.ActivityText);
        ActivityPanel.Visibility = Vis(Vm.HasActivity);
        (LibraryMessageText.Text, LibraryMessageText.Visibility) = (Vm.DetailMessage, Vis(Vm.HasDetailMessage));
        ActivityProgressBar.Value = Vm.ActivityProgress;
        PushInputs();
        SyncFilterComboSelection();
        SyncListSelection();
        UpdateBrowseEmptyHint();
        UpdatePager();
    }

    private void PushInputs()
    {
        _syncingVm = true;
        try
        {
            foreach (var (box, value) in new (TextBox, string)[]
            {
                (FilterKeywordBox, Vm.FilterKeyword),
                (FilterCodeBox, Vm.FilterCode),
                (FilterActorBox, Vm.FilterActor),
                (FilterDirectorBox, Vm.FilterDirector),
                (FilterCategoryBox, Vm.FilterCategory),
                (FilterMinDurationBox, Vm.FilterMinDuration),
                (FilterMaxDurationBox, Vm.FilterMaxDuration),
            })
            {
                if (box.Text != value)
                    box.Text = value;
            }
            var draft = Vm.EditDraft;
            int? draftRating = int.TryParse(draft.GetText("Rating"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedRating)
                ? parsedRating : null;
            if (RatingStars.Value != draftRating)
                RatingStars.Value = draftRating;
            foreach (var field in EntryMetadataDraft.Fields)
            {
                if (field.Kind == MetadataFieldKind.Flag)
                {
                    if (FindName(field.Key + "Check") is CheckBox check)
                    {
                        bool flag = draft.GetFlag(field.Key);
                        if (check.IsChecked != flag)
                            check.IsChecked = flag;
                    }
                    continue;
                }
                string value = draft.GetText(field.Key);
                if (FindName(field.Key + "Box") is TextBox box)
                {
                    if (box.Text != value)
                        box.Text = value;
                }
                else if (FindName(field.Key + "Box") is ComboBox combo)
                {
                    SelectTaggedCombo(combo, value);
                }
            }
        }
        finally
        {
            _syncingVm = false;
        }
    }

    private static void SelectTaggedCombo(ComboBox box, string? tag)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem { Tag: string value } && value == tag)
            {
                box.SelectedIndex = i;
                return;
            }
        }
        box.SelectedIndex = 0;
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static string TimeText(double? start, double? end)
        => start is double s && end is double e ? $"{s:0.##}-{e:0.##}s" : "整片";

    private void InitEditFieldControls()
    {
        RatingStars.ValueChanged += (_, _) =>
        {
            if (_syncingVm) return;
            int? rating = RatingStars.Value;
            Vm.SetEditField("Rating", rating is int v ? v.ToString(CultureInfo.InvariantCulture) : "");
        };
        foreach (var field in EntryMetadataDraft.Fields)
        {
            if (field.Kind == MetadataFieldKind.Flag)
            {
                if (FindName(field.Key + "Check") is CheckBox check)
                {
                    check.Checked += OnEditCheckChanged;
                    check.Unchecked += OnEditCheckChanged;
                }
                continue;
            }
            if (FindName(field.Key + "Box") is TextBox box)
            {
                box.TextChanged += OnEditBoxTextChanged;
            }
            else if (FindName(field.Key + "Box") is ComboBox combo)
            {
                combo.SelectionChanged += OnEditComboSelectionChanged;
            }
        }
    }

    private async void OnCategorySuggestTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_syncingVm || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        string query = (sender.Text ?? "").Trim();
        var names = await Workspace.GetCategoryNamesWithAliasesAsync();
        sender.ItemsSource = query.Length == 0
            ? names.Take(20).ToList()
            : names.Where(n => n.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
    }

    private void OnCategorySuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string name) AppendCategory(name);
        sender.Text = "";
    }

    private void OnCategorySuggestQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string name = (args.QueryText ?? sender.Text ?? "").Trim();
        if (name.Length > 0) AppendCategory(name);
        sender.Text = "";
    }

    private void AppendCategory(string name)
    {
        if (_syncingVm || string.IsNullOrWhiteSpace(name)) return;
        CategoriesBox.Text = NameListRules.Append(CategoriesBox.Text, name);
        Vm.SetEditField("Categories", CategoriesBox.Text);
    }

    private static string EditFieldKeyOf(string controlName, string suffix)
        => controlName.EndsWith(suffix, StringComparison.Ordinal) ? controlName[..^suffix.Length] : "";

    private void OnFilterBoxTextChanged(object sender, TextChangedEventArgs e) => OnInputTextChanged((TextBox)sender);

    private void OnReleaseDateLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box || _syncingVm) return;
        string text = box.Text ?? "";
        if (text.Trim().Length == 0) return;
        if (MetadataModule.TryNormalizeReleaseDate(text, out string normalized, out _) && normalized != text)
            box.Text = normalized;
    }

    private void OnEditBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingVm || sender is not TextBox box) return;
        string key = EditFieldKeyOf(box.Name, "Box");
        if (key.Length == 0) return;
        Vm.SetEditField(key, box.Text);
    }

    private void OnInputTextChanged(TextBox box)
    {
        if (_syncingVm) return;
        string text = box.Text;
        switch (box.Name)
        {
            case nameof(FilterKeywordBox):
                Vm.FilterKeyword = text;
                break;
            case nameof(FilterCodeBox):
                Vm.FilterCode = text;
                break;
            case nameof(FilterActorBox):
                Vm.FilterActor = text;
                break;
            case nameof(FilterDirectorBox):
                Vm.FilterDirector = text;
                break;
            case nameof(FilterCategoryBox):
                Vm.FilterCategory = text;
                break;
            case nameof(FilterMinDurationBox):
                Vm.FilterMinDuration = text;
                break;
            case nameof(FilterMaxDurationBox):
                Vm.FilterMaxDuration = text;
                break;
        }
    }

    private void OnEditCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingVm || sender is not CheckBox check) return;
        string key = EditFieldKeyOf(check.Name, "Check");
        if (key.Length == 0) return;
        Vm.SetEditFlag(key, check.IsChecked == true);
    }

    private void OnEditComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingVm || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string mode } } combo) return;
        string key = EditFieldKeyOf(combo.Name, "Box");
        if (key.Length == 0) return;
        Vm.SetEditField(key, mode);
    }

    private void SyncListSelection()
    {
        if (ReferenceEquals(EntryList.SelectedItem, Vm.SelectedEntry)) return;
        _syncingList = true;
        try
        {
            EntryList.SelectedItem = Vm.SelectedEntry != null && Vm.Entries.Contains(Vm.SelectedEntry) ? Vm.SelectedEntry : null;
        }
        finally
        {
            _syncingList = false;
        }
    }

    // ---------------------------------------------------------------- 工具栏动作

    private async void OnIngestClick(object sender, RoutedEventArgs e)
    {
        await Workspace.PickAndIngestAsync();
        await RefreshCurrentPageDataAsync();
    }

    private async void OnNewEntryClick(object sender, RoutedEventArgs e)
    {
        await Workspace.CreateManualEntryAsync();
        await RefreshCurrentPageDataAsync();
    }

    private async void OnLinkFileClick(object sender, RoutedEventArgs e)
    {
        await Workspace.LinkSelectedFileAsync();
        await Navigator.RefreshCurrentAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (!Workspace.HasStore) return;
        await Workspace.RefreshFromStoreAsync();
        Workspace.SetStatus("已刷新媒体库与文件状态");
        await RefreshCurrentPageDataAsync();
    }

    private async void OnRelocateHistoryClick(object sender, RoutedEventArgs e)
    {
        await Workspace.RelocateHistoryAsync();
        await RefreshCurrentPageDataAsync();
    }

    private async void OnRelocateDirectoryClick(object sender, RoutedEventArgs e)
    {
        await Workspace.PickAndRelocateDirectoryAsync();
        await RefreshCurrentPageDataAsync();
    }

    private async void OnExportBackupClick(object sender, RoutedEventArgs e) => await Workspace.ExportBackupAsync();
    private async void OnImportMergeClick(object sender, RoutedEventArgs e)
    {
        await Workspace.ImportBackupAsync(ImportMode.Merge);
        await RefreshCurrentPageDataAsync();
    }
    private async void OnImportReplaceClick(object sender, RoutedEventArgs e)
    {
        await Workspace.ImportBackupAsync(ImportMode.Replace);
        await RefreshCurrentPageDataAsync();
    }
    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        await Workspace.ApplyFilterAsync();
        UpdateBrowseEmptyHint();
    }
    private async void OnResetFilterClick(object sender, RoutedEventArgs e)
    {
        await Workspace.ResetFilterAsync();
        UpdateBrowseEmptyHint();
    }
    private async void OnSaveClick(object sender, RoutedEventArgs e) => await Navigator.SaveEntryMetadataAsync();

    private void ShowUnlinkedHint() => Workspace.SetDetailMessage(UnlinkedHint);

    private LibraryEntry? SelectedEntryOrLinkHint()
    {
        var entry = Vm.SelectedEntry;
        if (entry is null || entry.HasOriginalFile) return entry;
        ShowUnlinkedHint();
        return null;
    }

    private void WithPlayableEntry(string lostPrefix, Action<LibraryEntry> action)
    {
        if (SelectedEntryOrLinkHint() is not { } entry) return;
        if (File.Exists(entry.FilePath)) action(entry);
        else Workspace.SetDetailMessage(lostPrefix + entry.FilePath);
    }

    private void OnOpenVideoClick(object sender, RoutedEventArgs e) => OpenVideoRequested?.Invoke();

    private void OnPlayInAppClick(object sender, RoutedEventArgs e) =>
        WithPlayableEntry("原片处于丢失状态，无法在应用内播放：", entry => OpenInPlayerRequested?.Invoke(entry));

    private void OnPlaySelectedClick(object sender, RoutedEventArgs e)
    {
        if (RequireSelectedPlayableEntry("原片处于丢失状态，无法在应用内播放：") is { } entry)
            PlaySelectedRequested?.Invoke(entry);
    }

    private void OnEditSelectedClick(object sender, RoutedEventArgs e)
    {
        if (RequireSelectedPlayableEntry("原片处于丢失状态，无法进入剪辑台：") is { } entry)
            EditSelectedRequested?.Invoke(entry);
    }

    private LibraryEntry? RequireSelectedPlayableEntry(string lostPrefix)
    {
        var entry = Vm.SelectedEntry;
        if (entry is null)
        {
            Workspace.SetStatus("请先选择一个条目");
            return null;
        }
        if (!entry.HasOriginalFile)
        {
            ShowUnlinkedHint();
            return null;
        }
        if (!File.Exists(entry.FilePath))
        {
            Workspace.SetDetailMessage(lostPrefix + entry.FilePath);
            return null;
        }
        return entry;
    }

    private void OnEditClick(object sender, RoutedEventArgs e) =>
        WithPlayableEntry("原片处于丢失状态，无法进入剪辑台：", entry => EditRequested?.Invoke(entry));

    private void OnOpenSystemClick(object sender, RoutedEventArgs e)
    {
        if (SelectedEntryOrLinkHint() is { } entry)
            SystemOpenRequested?.Invoke(entry);
    }

    private async void OnReprobeClick(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry is { HasOriginalFile: false }) ShowUnlinkedHint();
        else
        {
            await Workspace.ReprobeSelectedAsync();
            await Navigator.RefreshCurrentAsync();
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var entry = Vm.SelectedEntry;
        if (entry == null) return;
        if (await Workspace.RequestDeleteSelectedAsync())
            await Navigator.HomeAsync();
    }

    // ---------------------------------------------------------------- 图片选择

    private async Task<List<string>> PickImagesAsync(bool multiple)
    {
        if (OwnerHwnd == nint.Zero) return [];
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, OwnerHwnd);
        foreach (string ext in AssetStore.AllowedExtensions)
            picker.FileTypeFilter.Add(ext);
        if (!multiple)
        {
            var single = await picker.PickSingleFileAsync();
            return single is { Path.Length: > 0 } ? new List<string> { single.Path } : [];
        }
        var files = await picker.PickMultipleFilesAsync();
        return files.Where(f => f.Path.Length > 0).Select(f => f.Path).ToList();
    }

    private sealed class LibraryViewUi : ILibraryWorkspaceUi
    {
        private readonly LibraryView _view;
        public LibraryViewUi(LibraryView view) => _view = view;

        private bool HasOwner => _view.OwnerHwnd != nint.Zero;

        private T? Owned<T>(T picker) where T : class
        {
            if (!HasOwner) return null;
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _view.OwnerHwnd);
            return picker;
        }

        private FileOpenPicker? CreateOpenPicker(string[] extensions, PickerViewMode? viewMode = null)
        {
            if (Owned(new FileOpenPicker()) is not { } picker) return null;
            if (viewMode is { } mode) picker.ViewMode = mode;
            foreach (string ext in extensions)
                picker.FileTypeFilter.Add(ext);
            return picker;
        }

        private static string? NonEmptyOrNull(string? path) => path is { Length: > 0 } ? path : null;

        public async Task<IReadOnlyList<string>> PickIngestFilesAsync() =>
            CreateOpenPicker(VideoFormats.Extensions, PickerViewMode.List) is not { } picker
                ? Array.Empty<string>()
                : (await picker.PickMultipleFilesAsync()).Where(f => f.Path.Length > 0).Select(f => f.Path).ToList();

        public async Task<ManualEntryInput?> CreateManualEntryAsync() =>
            HasOwner ? await ManualEntryDialog.ShowAsync(_view.OwnerHwnd) : null;

        public async Task<string?> PickLinkFileAsync() =>
            CreateOpenPicker(VideoFormats.Extensions, PickerViewMode.List) is not { } picker
                ? null
                : NonEmptyOrNull((await picker.PickSingleFileAsync())?.Path);

        public async Task<string?> PickBackupExportPathAsync()
        {
            if (Owned(new FileSavePicker()) is not { } picker) return null;
            (picker.SuggestedFileName, picker.DefaultFileExtension) =
                ($"ClipVault-{DateTime.Now:yyyyMMdd-HHmmss}", BackupExtensions[0]);
            picker.FileTypeChoices.Add("ClipVault 备份包", new List<string>(BackupExtensions));
            return NonEmptyOrNull((await picker.PickSaveFileAsync())?.Path);
        }

        public async Task<string?> PickBackupImportPathAsync() =>
            CreateOpenPicker(BackupExtensions) is not { } picker
                ? null
                : NonEmptyOrNull((await picker.PickSingleFileAsync())?.Path);

        public async Task<string?> PickFolderAsync(string title) =>
            Owned(new FolderPicker()) is not { } picker
                ? null
                : NonEmptyOrNull((await picker.PickSingleFolderAsync())?.Path);

        public async Task<bool> ConfirmAsync(string message, string confirmLabel) =>
            HasOwner && await ConfirmDialog.ShowAsync(_view.OwnerHwnd, message, confirmLabel);
    }
}
