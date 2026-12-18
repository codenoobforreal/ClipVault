using System.ComponentModel;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.ViewModels;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win.Views;

/// <summary>媒体库视图：只负责绑定、WinUI 选择器 / 独立顶层对话框与事件转发，用例编排在 LibraryWorkspace。</summary>
public sealed partial class LibraryView : UserControl
{
    public event Action? BackToPlayerRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? EditRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    /// <summary>视频选择器接受的扩展名（WinUI FileOpenPicker 用点前缀扩展名；MainWindow 同用）。</summary>
    internal static readonly string[] VideoExtensions =
    [
        ".mp4", ".mkv", ".mov", ".m4v", ".avi", ".ts", ".m2ts", ".mts",
        ".webm", ".flv", ".wmv", ".mpg", ".mpeg", ".vob", ".3gp",
    ];

    /// <summary>备份包选择器接受的扩展名。</summary>
    private static readonly string[] BackupExtensions = [".mblib"];

    /// <summary>媒体库工作台 module：持有视图模型并编排用例。</summary>
    public LibraryWorkspace Workspace { get; }

    private LibraryViewModel Vm => Workspace.ViewModel;

    /// <summary>宿主窗口句柄：WinUI 3 选择器与对话框需经 InitializeWithWindow 挂到顶层窗口。</summary>
    public nint OwnerHwnd { get; set; }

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
        Vm.PropertyChanged += OnVmPropertyChanged;
        SyncVmState();
    }

    // ---------------------------------------------------------------- 筛选下拉（AOT 友好：ComboBoxItem + Tag，不走 ItemsSource 托管集合绑定）

    private void InitFilterComboItems()
    {
        PopulateCombo(FilterResolutionBox, Vm.ResolutionOptions);
        PopulateCombo(FilterVideoCodecBox, Vm.VideoCodecOptions);
        PopulateCombo(FilterAudioCodecBox, Vm.AudioCodecOptions);
        PopulateCombo(FilterFileStatusBox, Vm.FileStatusOptions);
        PopulateCombo(FilterEntryFlagBox, Vm.EntryFlagOptions);
    }

    private static void PopulateCombo(ComboBox box, IReadOnlyList<FilterOption> options)
    {
        box.Items.Clear();
        foreach (FilterOption opt in options)
        {
            box.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt });
        }
    }

    private void SyncFilterComboSelection()
    {
        _syncingFilterCombos = true;
        try
        {
            SelectComboOption(FilterResolutionBox, Vm.SelectedResolution);
            SelectComboOption(FilterVideoCodecBox, Vm.SelectedVideoCodec);
            SelectComboOption(FilterAudioCodecBox, Vm.SelectedAudioCodec);
            SelectComboOption(FilterFileStatusBox, Vm.SelectedFileStatus);
            SelectComboOption(FilterEntryFlagBox, Vm.SelectedEntryFlag);
        }
        finally
        {
            _syncingFilterCombos = false;
        }
    }

    private static void SelectComboOption(ComboBox box, FilterOption? option)
    {
        int idx = 0;
        if (option is not null)
        {
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (box.Items[i] is ComboBoxItem { Tag: FilterOption opt } && opt.Key == option.Key)
                {
                    idx = i;
                    break;
                }
            }
        }
        if (box.SelectedIndex != idx)
        {
            box.SelectedIndex = idx;
        }
    }

    private void OnFilterComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = e;
        if (_syncingFilterCombos)
        {
            return;
        }
        var box = (ComboBox)sender;
        if (box.SelectedItem is not ComboBoxItem { Tag: FilterOption opt })
        {
            return;
        }
        switch (box.Name)
        {
            case nameof(FilterResolutionBox): Vm.SelectedResolution = opt; break;
            case nameof(FilterVideoCodecBox): Vm.SelectedVideoCodec = opt; break;
            case nameof(FilterAudioCodecBox): Vm.SelectedAudioCodec = opt; break;
            case nameof(FilterFileStatusBox): Vm.SelectedFileStatus = opt; break;
            case nameof(FilterEntryFlagBox): Vm.SelectedEntryFlag = opt; break;
        }
    }

    // ---------------------------------------------------------------- 视图模型 → 控件

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (string.IsNullOrEmpty(e.PropertyName))
        {
            SyncVmState();
            return;
        }
        switch (e.PropertyName)
        {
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
            case nameof(Vm.HasSelection):
            case nameof(Vm.HasNoSelection):
                SyncDetailVisibility();
                break;
            case nameof(Vm.SelectedEntry):
                SyncListSelection();
                SyncDetailVisibility();
                SyncDetail();
                break;
            case nameof(Vm.DetailMessage):
            case nameof(Vm.HasDetailMessage):
                DetailMessageText.Text = Vm.DetailMessage;
                DetailMessageText.Visibility = Vis(Vm.HasDetailMessage);
                break;
            case nameof(Vm.FilePath):
            case nameof(Vm.OriginalFileName):
            case nameof(Vm.HasOriginalFile):
            case nameof(Vm.IsPlaceholderTitle):
            case nameof(Vm.StatusTextDetail):
            case nameof(Vm.TechnicalSummary):
            case nameof(Vm.Fingerprint):
            case nameof(Vm.CreatedAtText):
            case nameof(Vm.UpdatedAtText):
            case nameof(Vm.FileModifiedText):
            case nameof(Vm.PeopleSummary):
            case nameof(Vm.IsOnline):
                SyncDetail();
                break;
            case nameof(Vm.FilterKeyword):
                PushText(FilterKeywordBox, Vm.FilterKeyword);
                break;
            case nameof(Vm.FilterCode):
                PushText(FilterCodeBox, Vm.FilterCode);
                break;
            case nameof(Vm.FilterActor):
                PushText(FilterActorBox, Vm.FilterActor);
                break;
            case nameof(Vm.FilterDirector):
                PushText(FilterDirectorBox, Vm.FilterDirector);
                break;
            case nameof(Vm.FilterCategory):
                PushText(FilterCategoryBox, Vm.FilterCategory);
                break;
            case nameof(Vm.FilterMinDuration):
                PushText(FilterMinDurationBox, Vm.FilterMinDuration);
                break;
            case nameof(Vm.FilterMaxDuration):
                PushText(FilterMaxDurationBox, Vm.FilterMaxDuration);
                break;
            case nameof(Vm.EditCode):
                PushText(CodeBox, Vm.EditCode);
                break;
            case nameof(Vm.EditTitle):
                PushText(TitleBox, Vm.EditTitle);
                break;
            case nameof(Vm.EditActors):
                PushText(ActorsBox, Vm.EditActors);
                break;
            case nameof(Vm.EditDirectors):
                PushText(DirectorsBox, Vm.EditDirectors);
                break;
            case nameof(Vm.EditCategories):
                PushText(CategoriesBox, Vm.EditCategories);
                break;
            case nameof(Vm.SelectedResolution):
            case nameof(Vm.SelectedVideoCodec):
            case nameof(Vm.SelectedAudioCodec):
            case nameof(Vm.SelectedFileStatus):
            case nameof(Vm.SelectedEntryFlag):
                SyncFilterComboSelection();
                break;
        }
    }

    private void SyncVmState()
    {
        LibraryStatusText.Text = Vm.StatusText;
        CountTextBlock.Text = Vm.CountText;
        EmptyHintTextBlock.Text = Vm.EmptyHintText;
        LoadMoreButton.Visibility = Vis(Vm.HasMore);
        ActivityPanel.Visibility = Vis(Vm.HasActivity);
        ActivityProgressBar.Value = Vm.ActivityProgress;
        ActivityTextBlock.Text = Vm.ActivityText;
        PushText(FilterKeywordBox, Vm.FilterKeyword);
        PushText(FilterCodeBox, Vm.FilterCode);
        PushText(FilterActorBox, Vm.FilterActor);
        PushText(FilterDirectorBox, Vm.FilterDirector);
        PushText(FilterCategoryBox, Vm.FilterCategory);
        PushText(FilterMinDurationBox, Vm.FilterMinDuration);
        PushText(FilterMaxDurationBox, Vm.FilterMaxDuration);
        PushText(CodeBox, Vm.EditCode);
        PushText(TitleBox, Vm.EditTitle);
        PushText(ActorsBox, Vm.EditActors);
        PushText(DirectorsBox, Vm.EditDirectors);
        PushText(CategoriesBox, Vm.EditCategories);
        SyncDetailVisibility();
        SyncDetail();
        SyncFilterComboSelection();
        SyncListSelection();
    }

    private void SyncDetailVisibility()
    {
        DetailScroll.Visibility = Vis(Vm.HasSelection);
        EmptyHintTextBlock.Visibility = Vis(Vm.HasNoSelection);
    }

    private void SyncDetail()
    {
        DetailStatusText.Text = Vm.StatusTextDetail;
        TechnicalSummaryText.Text = Vm.TechnicalSummary;
        FilePathBox.Text = Vm.FilePath;
        OriginalFileNameBox.Text = Vm.OriginalFileName;
        FingerprintBox.Text = Vm.Fingerprint;
        CreatedAtTextBlock.Text = Vm.CreatedAtText;
        UpdatedAtTextBlock.Text = Vm.UpdatedAtText;
        FileModifiedTextBlock.Text = Vm.FileModifiedText;
        bool hasFile = Vm.HasOriginalFile;
        LinkFileButton.Visibility = Vis(!hasFile);
        PlayInAppButton.Visibility = Vis(hasFile);
        EditButton.Visibility = Vis(hasFile);
        OpenSystemButton.Visibility = Vis(hasFile);
        ReprobeButton.Visibility = Vis(hasFile);
    }

    private void PushText(TextBox box, string value)
    {
        _syncingVm = true;
        try
        {
            if (box.Text != value)
            {
                box.Text = value;
            }
        }
        finally
        {
            _syncingVm = false;
        }
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------- 输入 → 视图模型

    private void OnFilterBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        _ = e;
        if (_syncingVm)
        {
            return;
        }
        var box = (TextBox)sender;
        string text = box.Text;
        switch (box.Name)
        {
            case nameof(FilterKeywordBox): Vm.FilterKeyword = text; break;
            case nameof(FilterCodeBox): Vm.FilterCode = text; break;
            case nameof(FilterActorBox): Vm.FilterActor = text; break;
            case nameof(FilterDirectorBox): Vm.FilterDirector = text; break;
            case nameof(FilterCategoryBox): Vm.FilterCategory = text; break;
            case nameof(FilterMinDurationBox): Vm.FilterMinDuration = text; break;
            case nameof(FilterMaxDurationBox): Vm.FilterMaxDuration = text; break;
        }
    }

    private void OnEditBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        _ = e;
        if (_syncingVm)
        {
            return;
        }
        var box = (TextBox)sender;
        string text = box.Text;
        switch (box.Name)
        {
            case nameof(CodeBox): Vm.EditCode = text; break;
            case nameof(TitleBox): Vm.EditTitle = text; break;
            case nameof(ActorsBox): Vm.EditActors = text; break;
            case nameof(DirectorsBox): Vm.EditDirectors = text; break;
            case nameof(CategoriesBox): Vm.EditCategories = text; break;
        }
    }

    // ---------------------------------------------------------------- 条目列表

    private void SyncListSelection()
    {
        if (ReferenceEquals(EntryList.SelectedItem, Vm.SelectedEntry))
        {
            return;
        }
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
        _ = sender;
        _ = e;
        if (_syncingList)
        {
            return;
        }
        var entry = EntryList.SelectedItem as LibraryEntry;
        if (!ReferenceEquals(Vm.SelectedEntry, entry))
        {
            Vm.SelectedEntry = entry;
        }
    }

    // ---------------------------------------------------------------- 工具栏与详情按钮

    private async void OnIngestClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.PickAndIngestAsync();
    }

    private async void OnNewEntryClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.CreateManualEntryAsync();
    }

    private async void OnLinkFileClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.LinkSelectedFileAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (Workspace.Store == null)
        {
            return;
        }
        await Workspace.RefreshFromStoreAsync();
        Workspace.SetStatus("已刷新媒体库与文件状态");
    }

    private async void OnRelocateHistoryClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.RelocateHistoryAsync();
    }

    private async void OnRelocateDirectoryClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.PickAndRelocateDirectoryAsync();
    }

    private async void OnExportBackupClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.ExportBackupAsync();
    }

    private async void OnImportMergeClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.ImportBackupAsync(ImportMode.Merge);
    }

    private async void OnImportReplaceClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.ImportBackupAsync(ImportMode.Replace);
    }

    private void OnBackToPlayerClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        BackToPlayerRequested?.Invoke();
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.ApplyFilterAsync();
    }

    private async void OnResetFilterClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.ResetFilterAsync();
    }

    private async void OnLoadMoreClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.LoadMoreAsync();
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.SaveSelectedMetadataAsync();
    }

    private void OnPlayInAppClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        var entry = Vm.SelectedEntry;
        if (entry == null)
        {
            return;
        }
        if (!entry.HasOriginalFile)
        {
            Workspace.SetDetailMessage("该条目尚未关联原片，请先点击「关联本地文件…」");
            return;
        }
        if (!File.Exists(entry.FilePath))
        {
            Workspace.SetDetailMessage("原片处于丢失状态，无法在应用内播放：" + entry.FilePath);
            return;
        }
        OpenInPlayerRequested?.Invoke(entry);
    }

    private void OnEditClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        var entry = Vm.SelectedEntry;
        if (entry == null)
        {
            return;
        }
        if (!entry.HasOriginalFile)
        {
            Workspace.SetDetailMessage("该条目尚未关联原片，请先点击「关联本地文件…」");
            return;
        }
        if (!File.Exists(entry.FilePath))
        {
            Workspace.SetDetailMessage("原片处于丢失状态，无法进入剪辑台：" + entry.FilePath);
            return;
        }
        EditRequested?.Invoke(entry);
    }

    private void OnOpenSystemClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        var entry = Vm.SelectedEntry;
        if (entry == null)
        {
            return;
        }
        if (!entry.HasOriginalFile)
        {
            Workspace.SetDetailMessage("该条目尚未关联原片，请先点击「关联本地文件…」");
            return;
        }
        SystemOpenRequested?.Invoke(entry);
    }

    private async void OnReprobeClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (Vm.SelectedEntry is { HasOriginalFile: false })
        {
            Workspace.SetDetailMessage("该条目尚未关联原片，请先点击「关联本地文件…」");
            return;
        }
        await Workspace.ReprobeSelectedAsync();
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await Workspace.RequestDeleteSelectedAsync();
    }

    // ---------------------------------------------------------------- 界面适配器：选择器与对话框

    /// <summary>界面适配器：把工作台的选择与确认请求接到 WinUI 原生选择器与独立顶层对话框。</summary>
    private sealed class LibraryViewUi : ILibraryWorkspaceUi
    {
        private readonly LibraryView _view;
        public LibraryViewUi(LibraryView view) => _view = view;

        private bool HasOwner => _view.OwnerHwnd != nint.Zero;

        public async Task<IReadOnlyList<string>> PickIngestFilesAsync()
        {
            if (!HasOwner)
            {
                return Array.Empty<string>();
            }
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _view.OwnerHwnd);
            picker.ViewMode = Windows.Storage.Pickers.PickerViewMode.List;
            foreach (string ext in VideoExtensions)
            {
                picker.FileTypeFilter.Add(ext);
            }
            var files = await picker.PickMultipleFilesAsync();
            var paths = new List<string>();
            foreach (var f in files)
            {
                if (f.Path.Length > 0)
                {
                    paths.Add(f.Path);
                }
            }
            return paths;
        }

        public async Task<ManualEntryInput?> CreateManualEntryAsync()
        {
            return HasOwner ? await ManualEntryDialog.ShowAsync(_view.OwnerHwnd) : null;
        }

        public async Task<string?> PickLinkFileAsync()
        {
            if (!HasOwner)
            {
                return null;
            }
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _view.OwnerHwnd);
            picker.ViewMode = Windows.Storage.Pickers.PickerViewMode.List;
            foreach (string ext in VideoExtensions)
            {
                picker.FileTypeFilter.Add(ext);
            }
            var file = await picker.PickSingleFileAsync();
            string path = file?.Path ?? "";
            return path.Length > 0 ? path : null;
        }

        public async Task<string?> PickBackupExportPathAsync()
        {
            if (!HasOwner)
            {
                return null;
            }
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _view.OwnerHwnd);
            picker.SuggestedFileName = $"ClipVault-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.DefaultFileExtension = BackupExtensions[0];
            picker.FileTypeChoices.Add("ClipVault 备份包", new List<string>(BackupExtensions));
            var file = await picker.PickSaveFileAsync();
            string path = file?.Path ?? "";
            return path.Length > 0 ? path : null;
        }

        public async Task<string?> PickBackupImportPathAsync()
        {
            if (!HasOwner)
            {
                return null;
            }
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _view.OwnerHwnd);
            foreach (string ext in BackupExtensions)
            {
                picker.FileTypeFilter.Add(ext);
            }
            var file = await picker.PickSingleFileAsync();
            string path = file?.Path ?? "";
            return path.Length > 0 ? path : null;
        }

        public async Task<string?> PickFolderAsync(string title)
        {
            _ = title;
            if (!HasOwner)
            {
                return null;
            }
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _view.OwnerHwnd);
            var folder = await picker.PickSingleFolderAsync();
            string path = folder?.Path ?? "";
            return path.Length > 0 ? path : null;
        }

        public async Task<bool> ConfirmAsync(string message, string confirmLabel)
        {
            return HasOwner && await ConfirmDialog.ShowAsync(_view.OwnerHwnd, message, confirmLabel);
        }
    }
}
