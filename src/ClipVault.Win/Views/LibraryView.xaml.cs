using System.ComponentModel;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace ClipVault.Win.Views;

public sealed partial class LibraryView : UserControl
{
    private const string UnlinkedHint = "该条目尚未关联原片，请先点击「关联本地文件…」";

    public event Action? BackToPlayerRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? EditRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    private static readonly string[] BackupExtensions = [".mblib"];

    public LibraryWorkspace Workspace { get; }
    private LibraryViewModel Vm => Workspace.ViewModel;

    /// <summary>宿主窗口句柄：WinUI 3 选择器与对话框需经 InitializeWithWindow 挂到顶层窗口。</summary>
    public nint OwnerHwnd { get; set; }

    private static readonly string[] DetailPropertyNames =
    [
        nameof(Vm.FilePath), nameof(Vm.OriginalFileName), nameof(Vm.HasOriginalFile), nameof(Vm.IsPlaceholderTitle),
        nameof(Vm.StatusTextDetail), nameof(Vm.TechnicalSummary), nameof(Vm.Fingerprint), nameof(Vm.CreatedAtText),
        nameof(Vm.UpdatedAtText), nameof(Vm.FileModifiedText), nameof(Vm.PeopleSummary), nameof(Vm.IsOnline),
    ];

    private bool _syncingVm, _syncingList, _syncingFilterCombos;

    public LibraryView()
    {
        // Workspace 先于 InitializeComponent 就绪：筛选下拉与控制绑定在构造末尾统一从 Vm 同步。
        Workspace = new LibraryWorkspace(new LibraryViewUi(this), AppServices.Tools.FfprobePath);
        InitializeComponent();
        InitFilterComboItems();
        EntryList.ItemsSource = Vm.Entries;
        Vm.PropertyChanged += OnVmPropertyChanged;
        SyncVmState();
    }

    // 筛选下拉：AOT 友好（ComboBoxItem + Tag，不走 ItemsSource 托管集合绑定）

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
            case nameof(Vm.HasSelection) or nameof(Vm.HasNoSelection):
                SyncDetailVisibility();
                break;
            case nameof(Vm.SelectedEntry):
                SyncListSelection();
                SyncDetailVisibility();
                SyncDetail();
                break;
            case nameof(Vm.DetailMessage) or nameof(Vm.HasDetailMessage):
                (DetailMessageText.Text, DetailMessageText.Visibility) = (Vm.DetailMessage, Vis(Vm.HasDetailMessage));
                break;
            case string name when DetailPropertyNames.Contains(name):
                SyncDetail();
                break;
            case nameof(Vm.FilterKeyword) or nameof(Vm.FilterCode) or nameof(Vm.FilterActor) or nameof(Vm.FilterDirector) or nameof(Vm.FilterCategory)
                or nameof(Vm.FilterMinDuration) or nameof(Vm.FilterMaxDuration) or nameof(Vm.EditCode) or nameof(Vm.EditTitle)
                or nameof(Vm.EditActors) or nameof(Vm.EditDirectors) or nameof(Vm.EditCategories):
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
        ActivityProgressBar.Value = Vm.ActivityProgress;
        PushInputs();
        SyncDetailVisibility();
        SyncDetail();
        SyncFilterComboSelection();
        SyncListSelection();
    }

    private void SyncDetailVisibility()
    {
        (DetailScroll.Visibility, EmptyHintTextBlock.Visibility) = (Vis(Vm.HasSelection), Vis(Vm.HasNoSelection));
    }

    private void SyncDetail()
    {
        (DetailStatusText.Text, TechnicalSummaryText.Text, FilePathBox.Text, OriginalFileNameBox.Text, FingerprintBox.Text, CreatedAtTextBlock.Text,
            UpdatedAtTextBlock.Text, FileModifiedTextBlock.Text) =
            (Vm.StatusTextDetail, Vm.TechnicalSummary, Vm.FilePath, Vm.OriginalFileName, Vm.Fingerprint, Vm.CreatedAtText, Vm.UpdatedAtText, Vm.FileModifiedText);
        LinkFileButton.Visibility = Vis(!Vm.HasOriginalFile);
        foreach (var button in new[] { PlayInAppButton, EditButton, OpenSystemButton, ReprobeButton })
            button.Visibility = Vis(Vm.HasOriginalFile);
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
                (ActorsBox, Vm.EditActors),
                (DirectorsBox, Vm.EditDirectors),
                (CategoriesBox, Vm.EditCategories),
            })
            {
                if (box.Text != value)
                    box.Text = value;
            }
        }
        finally
        {
            _syncingVm = false;
        }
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

    private void SyncListSelection()
    {
        if (ReferenceEquals(EntryList.SelectedItem, Vm.SelectedEntry)) return;
        _syncingList = true;
        try
        {
            EntryList.SelectedItem = Vm.SelectedEntry;
        }
        finally
        {
            _syncingList = false;
        }
    }

    private void OnEntrySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingList) return;
        var entry = EntryList.SelectedItem as LibraryEntry;
        if (!ReferenceEquals(Vm.SelectedEntry, entry)) Vm.SelectedEntry = entry;
    }

    private async void OnIngestClick(object sender, RoutedEventArgs e) => await Workspace.PickAndIngestAsync();
    private async void OnNewEntryClick(object sender, RoutedEventArgs e) => await Workspace.CreateManualEntryAsync();
    private async void OnLinkFileClick(object sender, RoutedEventArgs e) => await Workspace.LinkSelectedFileAsync();

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Workspace.Store == null) return;
        await Workspace.RefreshFromStoreAsync();
        Workspace.SetStatus("已刷新媒体库与文件状态");
    }

    private async void OnRelocateHistoryClick(object sender, RoutedEventArgs e) => await Workspace.RelocateHistoryAsync();
    private async void OnRelocateDirectoryClick(object sender, RoutedEventArgs e) => await Workspace.PickAndRelocateDirectoryAsync();
    private async void OnExportBackupClick(object sender, RoutedEventArgs e) => await Workspace.ExportBackupAsync();
    private async void OnImportMergeClick(object sender, RoutedEventArgs e) => await Workspace.ImportBackupAsync(ImportMode.Merge);
    private async void OnImportReplaceClick(object sender, RoutedEventArgs e) => await Workspace.ImportBackupAsync(ImportMode.Replace);
    private void OnBackToPlayerClick(object sender, RoutedEventArgs e) => BackToPlayerRequested?.Invoke();
    private async void OnSearchClick(object sender, RoutedEventArgs e) => await Workspace.ApplyFilterAsync();
    private async void OnResetFilterClick(object sender, RoutedEventArgs e) => await Workspace.ResetFilterAsync();
    private async void OnLoadMoreClick(object sender, RoutedEventArgs e) => await Workspace.LoadMoreAsync();
    private async void OnSaveClick(object sender, RoutedEventArgs e) => await Workspace.SaveSelectedMetadataAsync();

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
        else await Workspace.ReprobeSelectedAsync();
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e) => await Workspace.RequestDeleteSelectedAsync();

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
