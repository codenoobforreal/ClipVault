using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.ViewModels;

namespace ClipVault.Views;

/// <summary>媒体库视图：只负责绑定、Avalonia 原生选择器 / 确认对话框与事件转发，用例编排在 LibraryWorkspace。</summary>
public partial class LibraryView : UserControl
{
    public event Action? BackToPlayerRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? EditRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    /// <summary>视频选择器接受的扩展名（只读复用，避免每次打开对话框重新分配；MainWindow 同用）。</summary>
    internal static readonly string[] VideoPatterns =
    [
        "*.mp4", "*.mkv", "*.mov", "*.m4v", "*.avi", "*.ts", "*.m2ts", "*.mts",
        "*.webm", "*.flv", "*.wmv", "*.mpg", "*.mpeg", "*.vob", "*.3gp",
    ];

    /// <summary>备份包选择器接受的扩展名。</summary>
    private static readonly string[] BackupPatterns = ["*.mblib"];

    /// <summary>媒体库工作台 module：持有视图模型并编排用例。</summary>
    public LibraryWorkspace Workspace { get; }

    public LibraryView()
    {
        InitializeComponent();
        Workspace = new LibraryWorkspace(new LibraryViewUi(this), AppServices.Tools.FfprobePath);
        DataContext = Workspace.ViewModel;
    }

    private async void OnIngestClick(object? sender, RoutedEventArgs e) => await Workspace.PickAndIngestAsync();

    private async void OnNewEntryClick(object? sender, RoutedEventArgs e) => await Workspace.CreateManualEntryAsync();

    private async void OnLinkFileClick(object? sender, RoutedEventArgs e) => await Workspace.LinkSelectedFileAsync();

    private void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (Workspace.Store == null) return;
        Workspace.RefreshFromStore();
        Workspace.SetStatus("已刷新媒体库与文件状态");
    }

    private async void OnRelocateHistoryClick(object? sender, RoutedEventArgs e) => await Workspace.RelocateHistoryAsync();

    private async void OnRelocateDirectoryClick(object? sender, RoutedEventArgs e) => await Workspace.PickAndRelocateDirectoryAsync();

    private async void OnExportBackupClick(object? sender, RoutedEventArgs e) => await Workspace.ExportBackupAsync();

    private async void OnImportMergeClick(object? sender, RoutedEventArgs e) => await Workspace.ImportBackupAsync(ImportMode.Merge);

    private async void OnImportReplaceClick(object? sender, RoutedEventArgs e) => await Workspace.ImportBackupAsync(ImportMode.Replace);

    private void OnBackToPlayerClick(object? sender, RoutedEventArgs e) => BackToPlayerRequested?.Invoke();

    private void OnSearchClick(object? sender, RoutedEventArgs e) => Workspace.ApplyFilter();

    private void OnResetFilterClick(object? sender, RoutedEventArgs e) => Workspace.ResetFilter();

    private void OnLoadMoreClick(object? sender, RoutedEventArgs e) => Workspace.LoadMore();

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Workspace.SaveSelectedMetadata();

    private void OnPlayInAppClick(object? sender, RoutedEventArgs e)
    {
        var entry = Workspace.ViewModel.SelectedEntry;
        if (entry == null) return;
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

    private void OnEditClick(object? sender, RoutedEventArgs e)
    {
        var entry = Workspace.ViewModel.SelectedEntry;
        if (entry == null) return;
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

    private void OnOpenSystemClick(object? sender, RoutedEventArgs e)
    {
        var entry = Workspace.ViewModel.SelectedEntry;
        if (entry == null) return;
        if (!entry.HasOriginalFile)
        {
            Workspace.SetDetailMessage("该条目尚未关联原片，请先点击「关联本地文件…」");
            return;
        }
        SystemOpenRequested?.Invoke(entry);
    }

    private async void OnReprobeClick(object? sender, RoutedEventArgs e)
    {
        if (Workspace.ViewModel.SelectedEntry is { HasOriginalFile: false })
        {
            Workspace.SetDetailMessage("该条目尚未关联原片，请先点击「关联本地文件…」");
            return;
        }
        await Workspace.ReprobeSelectedAsync();
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e) => await Workspace.RequestDeleteSelectedAsync();

    /// <summary>界面适配器：把工作台的选择与确认请求接到 Avalonia 原生选择器与确认对话框。</summary>
    private sealed class LibraryViewUi : ILibraryWorkspaceUi
    {
        private readonly LibraryView _view;
        public LibraryViewUi(LibraryView view) => _view = view;

        public async Task<IReadOnlyList<string>> PickIngestFilesAsync()
        {
            var top = TopLevel.GetTopLevel(_view);
            if (top?.StorageProvider == null) return Array.Empty<string>();
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要入库的视频文件",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("视频文件")
                    {
                        Patterns = VideoPatterns,
                    },
                    FilePickerFileTypes.All,
                },
            });
            return files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        }

        public async Task<ManualEntryInput?> CreateManualEntryAsync()
        {
            var owner = TopLevel.GetTopLevel(_view) as Window;
            if (owner == null) return null;
            var dialog = new ManualEntryDialog();
            return await dialog.ShowDialog<ManualEntryInput?>(owner);
        }

        public async Task<string?> PickLinkFileAsync()
        {
            var top = TopLevel.GetTopLevel(_view);
            if (top?.StorageProvider == null) return null;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要关联到本地条目的视频文件",
                AllowMultiple = false,
                FileTypeFilter = new[] { new FilePickerFileType("视频文件") { Patterns = VideoPatterns } },
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }

        public async Task<string?> PickBackupExportPathAsync()
        {
            var top = TopLevel.GetTopLevel(_view);
            if (top?.StorageProvider == null) return null;
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出 ClipVault 备份包",
                SuggestedFileName = $"ClipVault-{DateTime.Now:yyyyMMdd-HHmmss}{BackupService.Extension}",
                DefaultExtension = "mblib",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("ClipVault 备份包") { Patterns = BackupPatterns },
                },
            });
            return file?.TryGetLocalPath();
        }

        public async Task<string?> PickBackupImportPathAsync()
        {
            var top = TopLevel.GetTopLevel(_view);
            if (top?.StorageProvider == null) return null;
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 ClipVault 备份包（.mblib）",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("ClipVault 备份包") { Patterns = BackupPatterns },
                    FilePickerFileTypes.All,
                },
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }

        public async Task<string?> PickFolderAsync(string title)
        {
            var top = TopLevel.GetTopLevel(_view);
            if (top?.StorageProvider == null) return null;
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
            });
            return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        }

        public async Task<bool> ConfirmAsync(string message, string confirmLabel)
        {
            var owner = TopLevel.GetTopLevel(_view) as Window;
            return owner == null || await ConfirmDialog.ShowAsync(owner, message, confirmLabel);
        }
    }
}
