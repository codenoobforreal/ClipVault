using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using ClipVault.Backup;
using ClipVault.Library;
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

    public event Action? BackToPlayerRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? EditRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    private enum PageKind
    {
        Home,
        Browse,
        EntryDetail,
        Person,
        NamedEntity,
    }

    private sealed record NavTarget(PageKind Page, long Id, string EntityKind);

    private static readonly string[] BackupExtensions = [".mblib"];
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp"];

    public LibraryWorkspace Workspace { get; }
    private LibraryViewModel Vm => Workspace.ViewModel;

    /// <summary>宿主窗口句柄：WinUI 3 选择器与对话框需经 InitializeWithWindow 挂到顶层窗口。</summary>
    public nint OwnerHwnd { get; set; }

    private readonly ObservableCollection<ActivityItem> _activities = new();
    private readonly ObservableCollection<LibraryEntry> _recentEntries = new();
    private readonly ObservableCollection<LibraryEntry> _personActorEntries = new();
    private readonly ObservableCollection<LibraryEntry> _personDirectorEntries = new();
    private readonly ObservableCollection<LibraryEntry> _entityEntries = new();
    private readonly List<NavTarget> _history = new();

    private PageKind _page = PageKind.Home;
    private long _currentEntryId;
    private long _currentPersonId;
    private long _currentEntityId;
    private string _currentEntityKind = LibraryStore.EntityCategory;
    private PersonDetail? _personDetail;
    private NamedEntityDetail? _entityDetail;
    private bool _syncingVm;
    private bool _syncingList;
    private bool _syncingFilterCombos;

    public LibraryView()
    {
        // Workspace 先于 InitializeComponent 就绪：筛选下拉与控制绑定在构造末尾统一从 Vm 同步。
        Workspace = new LibraryWorkspace(new LibraryViewUi(this), AppServices.Tools.FfprobePath);
        InitializeComponent();
        InitFilterComboItems();
        EntryList.ItemsSource = Vm.Entries;
        ActivityList.ItemsSource = _activities;
        RecentEntriesList.ItemsSource = _recentEntries;
        PersonActorList.ItemsSource = _personActorEntries;
        PersonDirectorList.ItemsSource = _personDirectorEntries;
        EntityWorksList.ItemsSource = _entityEntries;
        Vm.PropertyChanged += OnVmPropertyChanged;
        SyncVmState();
        ShowPage(PageKind.Home);
    }

    // ---------------------------------------------------------------- 页面导航

    /// <summary>主窗口切到媒体库视图后调用：刷新当前页数据（主页统计/当前详情）。</summary>
    public async Task OnLibraryShownAsync()
    {
        switch (_page)
        {
            case PageKind.Home:
                await RefreshHomeAsync();
                break;
            case PageKind.EntryDetail:
                await ReloadEntryPageAsync();
                break;
            case PageKind.Person:
                await ReloadPersonPageAsync();
                break;
            case PageKind.NamedEntity:
                await ReloadEntityPageAsync();
                break;
        }
    }

    private NavTarget CurrentTarget() => _page switch
    {
        PageKind.EntryDetail => new NavTarget(PageKind.EntryDetail, _currentEntryId, ""),
        PageKind.Person => new NavTarget(PageKind.Person, _currentPersonId, ""),
        PageKind.NamedEntity => new NavTarget(PageKind.NamedEntity, _currentEntityId, _currentEntityKind),
        PageKind.Browse => new NavTarget(PageKind.Browse, 0, ""),
        _ => new NavTarget(PageKind.Home, 0, ""),
    };

    private async Task GoAsync(NavTarget target, bool record = true)
    {
        if (record && _page != PageKind.Home)
            _history.Add(CurrentTarget());
        await ShowTargetAsync(target);
    }

    private async Task ShowTargetAsync(NavTarget target)
    {
        switch (target.Page)
        {
            case PageKind.Home:
                _page = PageKind.Home;
                NavTitleTextBlock.Text = "媒体库主页";
                ShowPage(PageKind.Home);
                await RefreshHomeAsync();
                break;
            case PageKind.Browse:
                _page = PageKind.Browse;
                NavTitleTextBlock.Text = "全部条目";
                ShowPage(PageKind.Browse);
                await Workspace.RefreshFromStoreAsync();
                UpdateBrowseEmptyHint();
                break;
            case PageKind.EntryDetail:
                await LoadAndShowEntryAsync(target.Id);
                break;
            case PageKind.Person:
                await LoadAndShowPersonAsync(target.Id);
                break;
            case PageKind.NamedEntity:
                await LoadAndShowEntityAsync(target.EntityKind, target.Id);
                break;
        }
    }

    private void ShowPage(PageKind page)
    {
        HomePanel.Visibility = Vis(page == PageKind.Home);
        BrowsePagePanel.Visibility = Vis(page == PageKind.Browse);
        EntryDetailPanel.Visibility = Vis(page == PageKind.EntryDetail);
        PersonPagePanel.Visibility = Vis(page == PageKind.Person);
        EntityPagePanel.Visibility = Vis(page == PageKind.NamedEntity);
        UpdateBrowseEmptyHint();
    }

    private async Task LoadAndShowEntryAsync(long id)
    {
        var entry = await Workspace.LoadEntryAsync(id);
        if (entry == null)
        {
            Workspace.SetDetailMessage("条目不存在或已被删除");
            return;
        }
        _currentEntryId = entry.Id;
        _page = PageKind.EntryDetail;
        NavTitleTextBlock.Text = "条目详情";
        ShowPage(PageKind.EntryDetail);
        Vm.SelectedEntry = entry;
        RenderEntryDetail();
    }

    private async Task LoadAndShowPersonAsync(long id)
    {
        var detail = await Workspace.LoadPersonDetailAsync(id);
        if (detail == null)
        {
            Workspace.SetDetailMessage("人员不存在或已被删除");
            return;
        }
        _currentPersonId = id;
        _personDetail = detail;
        _page = PageKind.Person;
        NavTitleTextBlock.Text = "人员详情";
        ShowPage(PageKind.Person);
        RenderPersonPage();
    }

    private async Task LoadAndShowEntityAsync(string kind, long id)
    {
        var detail = await Workspace.LoadNamedEntityDetailAsync(kind, id);
        if (detail == null)
        {
            Workspace.SetDetailMessage("分类实体不存在或已被删除");
            return;
        }
        _currentEntityKind = kind;
        _currentEntityId = id;
        _entityDetail = detail;
        _page = PageKind.NamedEntity;
        NavTitleTextBlock.Text = EntityLabel(kind) + "详情";
        ShowPage(PageKind.NamedEntity);
        RenderEntityPage();
    }

    private async Task ReloadEntryPageAsync()
    {
        var entry = await Workspace.LoadEntryAsync(_currentEntryId);
        if (entry == null) return;
        Vm.SelectedEntry = entry;
        RenderEntryDetail();
    }

    private async Task ReloadPersonPageAsync()
    {
        var detail = await Workspace.LoadPersonDetailAsync(_currentPersonId);
        if (detail == null) return;
        _personDetail = detail;
        RenderPersonPage();
    }

    private async Task ReloadEntityPageAsync()
    {
        var detail = await Workspace.LoadNamedEntityDetailAsync(_currentEntityKind, _currentEntityId);
        if (detail == null) return;
        _entityDetail = detail;
        RenderEntityPage();
    }

    private async Task RefreshCurrentPageDataAsync()
    {
        switch (_page)
        {
            case PageKind.Home:
                await RefreshHomeAsync();
                break;
            case PageKind.EntryDetail:
                await ReloadEntryPageAsync();
                break;
            case PageKind.Person:
                await ReloadPersonPageAsync();
                break;
            case PageKind.NamedEntity:
                await ReloadEntityPageAsync();
                break;
        }
    }

    // ---------------------------------------------------------------- 主页

    private async Task RefreshHomeAsync()
    {
        var summary = await Workspace.LoadHomeSummaryAsync();
        if (summary == null) return;
        StatTotalText.Text = summary.TotalEntries.ToString("N0", CultureInfo.InvariantCulture);
        StatStatusText.Text = $"在线 {summary.OnlineCount} · 丢失 {summary.MissingCount} · 待关联 {summary.PendingCount}";
        StatDurationText.Text = FormatTotalDuration(summary.TotalDurationSeconds);
        StatSizeText.Text = MediaProbe.FormatSize(summary.TotalFileSize);
        StatPeopleText.Text = summary.PeopleCount.ToString("N0", CultureInfo.InvariantCulture);
        StatPeopleSubText.Text = $"演员 {summary.ActorCount} · 导演 {summary.DirectorCount}";
        StatTaxonomyText.Text = $"类别 {summary.CategoryCount} · 系列 {summary.SeriesCount} · 出版商 {summary.PublisherCount}";
        StatWatchText.Text = $"已看 {summary.WatchedCount} · 收藏 {summary.FavoriteCount}";
        StatRatingText.Text = summary.AverageRating is double avg
            ? $"平均 {avg:0.0} / 10（{summary.RatedCount} 条已评分）"
            : "暂无评分";
        StatExtraText.Text = $"预览图/人员图片随备份导出 · 视频不导出";
        _activities.Clear();
        foreach (var item in summary.RecentActivities)
            _activities.Add(item);
        _recentEntries.Clear();
        foreach (var entry in summary.RecentEntries)
            _recentEntries.Add(entry);
    }

    private static string FormatTotalDuration(double seconds)
    {
        if (seconds <= 0) return "0 分钟";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分钟"
            : $"{ts.Minutes} 分钟 {ts.Seconds} 秒";
    }

    private async Task DoHomeSearchAsync()
    {
        string keyword = (HomeSearchBox.Text ?? "").Trim();
        _history.Clear();
        _page = PageKind.Browse;
        NavTitleTextBlock.Text = "全部条目";
        ShowPage(PageKind.Browse);
        if (keyword.Length == 0)
        {
            await Workspace.ResetFilterAsync();
        }
        else
        {
            Vm.ResetFilters();
            Vm.FilterKeyword = keyword;
            await Workspace.ApplyFilterAsync();
        }
        UpdateBrowseEmptyHint();
    }

    private async void OnHomeClick(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        await ShowTargetAsync(new NavTarget(PageKind.Home, 0, ""));
    }

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        _page = PageKind.Browse;
        NavTitleTextBlock.Text = "全部条目";
        ShowPage(PageKind.Browse);
        await Workspace.ResetFilterAsync();
        UpdateBrowseEmptyHint();
    }

    private async void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_history.Count > 0)
        {
            var target = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            await ShowTargetAsync(target);
            return;
        }
        await ShowTargetAsync(new NavTarget(PageKind.Home, 0, ""));
    }

    private void OnHomeSearchClick(object sender, RoutedEventArgs e) => _ = DoHomeSearchAsync();

    private async void OnHomeSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await DoHomeSearchAsync();
    }

    private async void OnActivityItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ActivityItem { EntryId: long id })
            await GoAsync(new NavTarget(PageKind.EntryDetail, id, ""));
    }

    private async void OnRecentEntryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryEntry entry)
            await GoAsync(new NavTarget(PageKind.EntryDetail, entry.Id, ""));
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
            await GoAsync(new NavTarget(PageKind.EntryDetail, entry.Id, ""));
    }

    private void OnEntrySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingList) return;
        if (EntryList.SelectedItem is LibraryEntry entry && !ReferenceEquals(Vm.SelectedEntry, entry))
            Vm.SelectedEntry = entry;
    }

    private void UpdateBrowseEmptyHint()
    {
        bool show = _page == PageKind.Browse && Vm.Entries.Count == 0;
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
        EntryViewTitle.Text = e.TitleDisplay;
        EntryViewTitleZh.Text = string.IsNullOrWhiteSpace(e.TitleZh) ? "" : e.TitleZh;
        EntryViewMetaLine.Text = string.Join(" · ", new[]
        {
            "编号 " + e.CodeDisplay,
            "评分 " + e.RatingDisplay,
            e.WatchedDisplay,
            e.FavoriteDisplay,
            e.SubtitleDisplay,
            string.IsNullOrWhiteSpace(e.ReleaseDate) ? "" : "发行 " + e.ReleaseDate,
            e.WatchCount > 0 ? $"观看 {e.WatchCount} 次" : "",
        }.Where(s => s.Length > 0));
        EntrySeriesLink.Content = string.IsNullOrWhiteSpace(e.SeriesName) ? "" : "系列：" + e.SeriesName;
        EntrySeriesLink.Visibility = Vis(e.SeriesId is long && !string.IsNullOrWhiteSpace(e.SeriesName));
        EntryPublisherLink.Content = string.IsNullOrWhiteSpace(e.PublisherName) ? "" : "出版商：" + e.PublisherName;
        EntryPublisherLink.Visibility = Vis(e.PublisherId is long && !string.IsNullOrWhiteSpace(e.PublisherName));
        EntryViewMagnet.Text = string.IsNullOrWhiteSpace(e.Magnet) ? "磁力链接：（无）" : "磁力链接：\n" + e.Magnet;
        EntryNotesText.Text = string.IsNullOrWhiteSpace(e.Notes) ? "（无）" : e.Notes;
        EntryViewSourceText.Text = e.SourceEntryId is long sid ? $"来源：由来源条目 #{sid} 的合并导出自动入库" : "";
        EntryViewSourceText.Visibility = Vis(e.SourceEntryId is long);
        FillEntryLinks(EntryActorsPanel, e.Actors, e.ActorIds, id => _ = GoAsync(new NavTarget(PageKind.Person, id, "")));
        FillEntryLinks(EntryDirectorsPanel, e.Directors, e.DirectorIds, id => _ = GoAsync(new NavTarget(PageKind.Person, id, "")));
        FillEntryLinks(EntryCategoriesPanel, e.Categories, e.CategoryIds,
            id => _ = GoAsync(new NavTarget(PageKind.NamedEntity, id, LibraryStore.EntityCategory)));
        SetImageSource(EntryCoverImage, EntryCoverPlaceholder, e.Images.FirstOrDefault());
        DetailStatusText.Text = Vm.StatusTextDetail;
        TechnicalSummaryText.Text = Vm.TechnicalSummary;
        FilePathBox.Text = Vm.FilePath;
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

    private static void FillEntryLinks(StackPanel panel, List<string> names, List<long> ids, Action<long> navigate)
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
            long captured = id;
            var link = new HyperlinkButton { Content = names[i], Padding = new Thickness(0, 0, 4, 0), Tag = captured };
            AutomationProperties.SetAutomationId(link, "EntryEntityLinkButton");
            link.Click += (_, _) => navigate(captured);
            panel.Children.Add(link);
        }
    }

    private static void SetImageSource(Image image, TextBlock? placeholder, string? asset)
    {
        BitmapImage? bitmap = null;
        if (LibraryStore.IsValidAssetName(asset))
        {
            string path = LibraryStore.GetAssetPath(asset!);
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
            if (!LibraryStore.IsValidAssetName(asset)) continue;
            string path = LibraryStore.GetAssetPath(asset);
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
                await ReloadEntryPageAsync();
            };
            row.Children.Add(remove);
            stack.Children.Add(row);
            EntryImagesEditPanel.Children.Add(stack);
        }
    }

    private async void OnEntrySeriesClick(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry?.SeriesId is long id)
            await GoAsync(new NavTarget(PageKind.NamedEntity, id, LibraryStore.EntitySeries));
    }

    private async void OnEntryPublisherClick(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry?.PublisherId is long id)
            await GoAsync(new NavTarget(PageKind.NamedEntity, id, LibraryStore.EntityPublisher));
    }

    private void OnEntryEditClick(object sender, RoutedEventArgs e) => EditModeToggle.IsChecked = true;

    private async void OnCancelEditClick(object sender, RoutedEventArgs e)
    {
        EditModeToggle.IsChecked = false;
        await ReloadEntryPageAsync();
    }

    private async void OnAddEntryImageClick(object sender, RoutedEventArgs e)
    {
        long entryId = _currentEntryId;
        var files = await PickImagesAsync(multiple: true);
        if (files.Count == 0) return;
        bool any = false;
        foreach (string file in files)
        {
            string? asset = await Workspace.AddEntryImageAsync(entryId, file);
            if (asset == null) break;
            any = true;
        }
        if (any) await ReloadEntryPageAsync();
    }

    // ---------------------------------------------------------------- 人员页

    private void RenderPersonPage()
    {
        var detail = _personDetail;
        if (detail == null) return;
        var p = detail.Person;
        PersonHeaderText.Text = $"{p.Name} · 人员详情";
        PersonNameText.Text = p.Name;
        PersonRealNameText.Text = "真名：" + (string.IsNullOrWhiteSpace(p.RealName) ? "（未填写）" : p.RealName);
        PersonFormerNamesText.Text = "曾用名：" + (p.FormerNames.Count == 0 ? "（无）" : string.Join("、", p.FormerNames));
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
        PersonNameBox.Text = p.Name;
        RealNameBox.Text = p.RealName;
        FormerNamesBox.Text = string.Join("\n", p.FormerNames);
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
            if (!LibraryStore.IsValidAssetName(asset)) continue;
            string path = LibraryStore.GetAssetPath(asset);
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
                await ReloadPersonPageAsync();
            };
            stack.Children.Add(remove);
            PersonPhotosEditPanel.Children.Add(stack);
        }
    }

    private async void OnPersonEditClick(object sender, RoutedEventArgs e) => EditModeToggle.IsChecked = true;

    private async void OnSavePersonClick(object sender, RoutedEventArgs e)
    {
        if (_personDetail == null) return;
        var input = new PersonUpdateInput
        {
            Name = PersonNameBox.Text ?? "",
            RealName = RealNameBox.Text ?? "",
            FormerNames = LibraryStore.ParseNameList(FormerNamesBox.Text),
            Birthday = BirthdayBox.Text ?? "",
            Birthplace = BirthplaceBox.Text ?? "",
            Bio = BioBox.Text ?? "",
        };
        if (await Workspace.UpdatePersonAsync(_currentPersonId, input))
        {
            EditModeToggle.IsChecked = false;
            await ReloadPersonPageAsync();
        }
    }

    private void OnCancelPersonEditClick(object sender, RoutedEventArgs e)
    {
        EditModeToggle.IsChecked = false;
        if (_personDetail != null) RenderPersonPage();
    }

    private async void OnSetAvatarClick(object sender, RoutedEventArgs e)
    {
        var files = await PickImagesAsync(multiple: false);
        if (files.Count == 0) return;
        if (await Workspace.SetPersonAvatarAsync(_currentPersonId, files[0]))
            await ReloadPersonPageAsync();
    }

    private async void OnRemoveAvatarClick(object sender, RoutedEventArgs e)
    {
        if (_personDetail == null || _personDetail.Person.AvatarAsset.Length == 0) return;
        await Workspace.RemovePersonImageAsync(_currentPersonId, _personDetail.Person.AvatarAsset, avatar: true);
        await ReloadPersonPageAsync();
    }

    private async void OnAddPersonPhotoClick(object sender, RoutedEventArgs e)
    {
        var files = await PickImagesAsync(multiple: true);
        if (files.Count == 0) return;
        bool any = false;
        foreach (string file in files)
        {
            if (!await Workspace.AddPersonPhotoAsync(_currentPersonId, file)) break;
            any = true;
        }
        if (any) await ReloadPersonPageAsync();
    }

    private async void OnWorkItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryEntry entry)
            await GoAsync(new NavTarget(PageKind.EntryDetail, entry.Id, ""));
    }

    // ---------------------------------------------------------------- 类别/系列/出版商页

    private static string EntityLabel(string kind) => kind switch
    {
        LibraryStore.EntitySeries => "系列",
        LibraryStore.EntityPublisher => "出版商",
        _ => "类别",
    };

    private void RenderEntityPage()
    {
        var detail = _entityDetail;
        if (detail == null) return;
        string label = EntityLabel(detail.Kind);
        EntityHeaderText.Text = $"{label}详情";
        EntityEditHeaderText.Text = $"编辑{label}名称与说明";
        EntityNameText.Text = detail.Name;
        EntityStatsText.Text = detail.AverageRating is double avg
            ? $"{detail.EntryCount} 部作品 · 平均评分 {avg:0.0} / 10"
            : $"{detail.EntryCount} 部作品";
        EntityDescriptionText.Text = string.IsNullOrWhiteSpace(detail.Description) ? "（暂无说明）" : detail.Description;
        _entityEntries.Clear();
        foreach (var e in detail.Entries)
            _entityEntries.Add(e);
        EntityNoWorksText.Visibility = Vis(detail.Entries.Count == 0);
        EntityWorksList.Visibility = Vis(detail.Entries.Count > 0);
        EntityNameBox.Text = detail.Name;
        EntityDescriptionBox.Text = detail.Description;
        ApplyEditModeToCurrentPage();
    }

    private async void OnEntityEditClick(object sender, RoutedEventArgs e) => EditModeToggle.IsChecked = true;

    private async void OnSaveEntityClick(object sender, RoutedEventArgs e)
    {
        if (_entityDetail == null) return;
        if (await Workspace.UpdateNamedEntityAsync(_currentEntityKind, _currentEntityId,
                EntityNameBox.Text ?? "", EntityDescriptionBox.Text ?? ""))
        {
            EditModeToggle.IsChecked = false;
            await ReloadEntityPageAsync();
        }
    }

    private void OnCancelEntityEditClick(object sender, RoutedEventArgs e)
    {
        EditModeToggle.IsChecked = false;
        if (_entityDetail != null) RenderEntityPage();
    }

    // ---------------------------------------------------------------- 查看 / 编辑模式

    private void OnEditModeToggleChanged(object sender, RoutedEventArgs e)
    {
        if (EditModeToggle.IsChecked == true && _page == PageKind.EntryDetail && Vm.SelectedEntry != null)
            Vm.RefreshDetailFromStore(Vm.SelectedEntry);
        ApplyEditModeToCurrentPage();
    }

    private void ApplyEditModeToCurrentPage()
    {
        if (EntryViewPanel == null) return;
        bool edit = EditModeToggle.IsChecked == true;
        if (_page == PageKind.EntryDetail)
        {
            EntryViewPanel.Visibility = Vis(!edit);
            EntryEditPanel.Visibility = Vis(edit);
            if (edit)
            {
                PushInputs();
                BuildEntryImagesEditPanel();
            }
        }
        if (_page == PageKind.Person)
        {
            PersonViewPanel.Visibility = Vis(!edit);
            PersonEditPanel.Visibility = Vis(edit);
        }
        if (_page == PageKind.NamedEntity)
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
            case nameof(Vm.HasMore):
                LoadMoreButton.Visibility = Vis(Vm.HasMore);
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
                if (_page == PageKind.EntryDetail) RenderEntryDetail();
                break;
            case nameof(Vm.DetailMessage) or nameof(Vm.HasDetailMessage):
                LibraryMessageText.Text = Vm.DetailMessage;
                LibraryMessageText.Visibility = Vis(Vm.HasDetailMessage);
                break;
            case nameof(Vm.FilterKeyword) or nameof(Vm.FilterCode) or nameof(Vm.FilterActor) or nameof(Vm.FilterDirector)
                or nameof(Vm.FilterCategory) or nameof(Vm.FilterMinDuration) or nameof(Vm.FilterMaxDuration)
                or nameof(Vm.EditCode) or nameof(Vm.EditTitle) or nameof(Vm.EditActors) or nameof(Vm.EditDirectors)
                or nameof(Vm.EditCategories) or nameof(Vm.EditTitleZh) or nameof(Vm.EditRating) or nameof(Vm.EditSeries)
                or nameof(Vm.EditPublisher) or nameof(Vm.EditReleaseDate) or nameof(Vm.EditMagnet)
                or nameof(Vm.EditSubtitleMode) or nameof(Vm.EditWatched) or nameof(Vm.EditFavorite) or nameof(Vm.EditNotes):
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
        (LoadMoreButton.Visibility, ActivityPanel.Visibility) = (Vis(Vm.HasMore), Vis(Vm.HasActivity));
        (LibraryMessageText.Text, LibraryMessageText.Visibility) = (Vm.DetailMessage, Vis(Vm.HasDetailMessage));
        ActivityProgressBar.Value = Vm.ActivityProgress;
        PushInputs();
        SyncFilterComboSelection();
        SyncListSelection();
        UpdateBrowseEmptyHint();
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
                (CodeBox, Vm.EditCode),
                (TitleBox, Vm.EditTitle),
                (TitleZhBox, Vm.EditTitleZh),
                (RatingBox, Vm.EditRating),
                (SeriesBox, Vm.EditSeries),
                (PublisherBox, Vm.EditPublisher),
                (ReleaseDateBox, Vm.EditReleaseDate),
                (MagnetBox, Vm.EditMagnet),
                (NotesBox, Vm.EditNotes),
                (ActorsBox, Vm.EditActors),
                (DirectorsBox, Vm.EditDirectors),
                (CategoriesBox, Vm.EditCategories),
            })
            {
                if (box.Text != value)
                    box.Text = value;
            }
            if (WatchedCheck.IsChecked != Vm.EditWatched)
                WatchedCheck.IsChecked = Vm.EditWatched;
            if (FavoriteCheck.IsChecked != Vm.EditFavorite)
                FavoriteCheck.IsChecked = Vm.EditFavorite;
            SelectTaggedCombo(SubtitleModeBox, Vm.EditSubtitleMode);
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

    private void OnFilterBoxTextChanged(object sender, TextChangedEventArgs e) => OnInputTextChanged((TextBox)sender);
    private void OnEditBoxTextChanged(object sender, TextChangedEventArgs e) => OnInputTextChanged((TextBox)sender);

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
            case nameof(CodeBox):
                Vm.EditCode = text;
                break;
            case nameof(TitleBox):
                Vm.EditTitle = text;
                break;
            case nameof(TitleZhBox):
                Vm.EditTitleZh = text;
                break;
            case nameof(RatingBox):
                Vm.EditRating = text;
                break;
            case nameof(SeriesBox):
                Vm.EditSeries = text;
                break;
            case nameof(PublisherBox):
                Vm.EditPublisher = text;
                break;
            case nameof(ReleaseDateBox):
                Vm.EditReleaseDate = text;
                break;
            case nameof(MagnetBox):
                Vm.EditMagnet = text;
                break;
            case nameof(NotesBox):
                Vm.EditNotes = text;
                break;
            case nameof(ActorsBox):
                Vm.EditActors = text;
                break;
            case nameof(DirectorsBox):
                Vm.EditDirectors = text;
                break;
            case nameof(CategoriesBox):
                Vm.EditCategories = text;
                break;
        }
    }

    private void OnEditCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingVm) return;
        Vm.EditWatched = WatchedCheck.IsChecked == true;
        Vm.EditFavorite = FavoriteCheck.IsChecked == true;
    }

    private void OnEditComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingVm || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string mode } }) return;
        Vm.EditSubtitleMode = mode;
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
        await ReloadEntryPageAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Workspace.Store == null) return;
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
    private void OnBackToPlayerClick(object sender, RoutedEventArgs e) => BackToPlayerRequested?.Invoke();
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
    private async void OnLoadMoreClick(object sender, RoutedEventArgs e) => await Workspace.LoadMoreAsync();

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (await Workspace.SaveSelectedMetadataAsync())
        {
            EditModeToggle.IsChecked = false;
            await ReloadEntryPageAsync();
        }
    }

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

    private void OnPlayInAppClick(object sender, RoutedEventArgs e) =>
        WithPlayableEntry("原片处于丢失状态，无法在应用内播放：", entry => OpenInPlayerRequested?.Invoke(entry));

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
            await ReloadEntryPageAsync();
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var entry = Vm.SelectedEntry;
        if (entry == null) return;
        if (await Workspace.RequestDeleteSelectedAsync())
        {
            _history.Clear();
            await ShowTargetAsync(new NavTarget(PageKind.Home, 0, ""));
        }
    }

    // ---------------------------------------------------------------- 图片选择

    private async Task<List<string>> PickImagesAsync(bool multiple)
    {
        if (OwnerHwnd == nint.Zero) return [];
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, OwnerHwnd);
        foreach (string ext in ImageExtensions)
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
