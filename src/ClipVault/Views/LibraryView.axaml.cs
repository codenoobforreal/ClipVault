using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;

namespace ClipVault.Views;

public partial class LibraryView : UserControl
{
    public event Action? BackToPlayerRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    private readonly LibraryViewModel _vm = new();
    private LibraryStore? _store;

    /// <summary>自测可替换文件选择器来源；生产为空时使用 Avalonia 原生文件选择器。</summary>
    public Func<Task<IReadOnlyList<string>>>? FilePickerOverride { get; set; }

    public LibraryViewModel ViewModel => _vm;
    public LibraryStore? Store => _store;

    public LibraryView()
    {
        InitializeComponent();
        DataContext = _vm;
    }

    /// <summary>切换媒体库存储并重新加载列表（自测也用它注入临时库）。</summary>
    public void UseStore(LibraryStore store)
    {
        _store = store;
        Reload();
    }

    public void Reload(long? selectId = null)
    {
        if (_store == null) return;
        try
        {
            _store.RefreshFileStatuses();
            var entries = _store.GetAll();
            _vm.LoadEntries(entries, selectId);
            int online = entries.Count(e => e.IsOnline);
            _vm.CountText = $"共 {entries.Count} 条条目 · 在线 {online} · 丢失 {entries.Count - online}";
        }
        catch (Exception ex)
        {
            DiagLog.Write("library reload failed: " + ex);
            _vm.StatusText = "读取媒体库失败：" + ex.Message;
        }
    }

    public void ReloadSelecting(long? id) => Reload(id);

    /// <summary>入库一个或多个本地视频：FFprobe 回填技术参数、计算内容指纹并写入媒体库。</summary>
    public async Task<List<IngestResult>> IngestFilesAsync(IEnumerable<string> paths)
    {
        var results = new List<IngestResult>();
        if (_store == null) return results;
        var store = _store;
        _vm.IsBusy = true;
        int created = 0, existing = 0;
        var errors = new List<string>();
        long? lastId = null;
        try
        {
            foreach (var raw in paths)
            {
                var path = raw;
                try
                {
                    path = Path.GetFullPath(path);
                    if (!File.Exists(path))
                    {
                        errors.Add($"{Path.GetFileName(path)}：文件不存在");
                        continue;
                    }
                    _vm.StatusText = $"正在入库：{Path.GetFileName(path)}…";
                    MediaInfo? info = null;
                    var ffprobe = AppServices.Tools.FfprobePath;
                    if (ffprobe.Length > 0)
                    {
                        try
                        {
                            info = await MediaProbe.ProbeAsync(ffprobe, path);
                        }
                        catch (Exception ex)
                        {
                            DiagLog.Write($"library probe failed: {path}: {ex.Message}");
                            errors.Add($"{Path.GetFileName(path)}：探测失败 {ex.Message}");
                        }
                    }
                    else
                    {
                        errors.Add($"{Path.GetFileName(path)}：未找到 ffprobe.exe，技术参数未回填");
                    }

                    var fp = await Task.Run(() => Fingerprint.ComputeQuick(path));
                    var result = await Task.Run(() => store.Ingest(path, info, fp));
                    results.Add(result);
                    lastId = result.EntryId;
                    if (result.Created) created++; else existing++;
                    DiagLog.Write($"ingest {(result.Created ? "created" : "existing")}: id={result.EntryId} path={path}");
                }
                catch (Exception ex)
                {
                    DiagLog.Write($"ingest failed: {path}: {ex}");
                    errors.Add($"{Path.GetFileName(path)}：{ex.Message}");
                }
            }
        }
        finally
        {
            _vm.IsBusy = false;
        }

        Reload(lastId);
        var msg = $"入库完成：新建 {created} 条，已存在 {existing} 条";
        if (errors.Count > 0) msg += "；" + string.Join("；", errors);
        _vm.StatusText = msg;
        return results;
    }

    public void RefreshFromStore()
    {
        if (_store == null) return;
        var prevId = _vm.SelectedEntry?.Id;
        Reload(prevId);
    }

    public void SetStatus(string text) => _vm.StatusText = text;
    public void SetDetailMessage(string text) => _vm.DetailMessage = text;

    private async void OnIngestClick(object? sender, RoutedEventArgs e)
    {
        await PickAndIngestAsync();
    }

    /// <summary>「入库视频…」按钮路径：选择文件（或自测提供的路径）后入库。</summary>
    public async Task<List<IngestResult>> PickAndIngestAsync()
    {
        if (_store == null) return new List<IngestResult>();
        try
        {
            IReadOnlyList<string> paths;
            if (FilePickerOverride != null)
            {
                paths = await FilePickerOverride();
            }
            else
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider == null) return new List<IngestResult>();
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择要入库的视频文件",
                    AllowMultiple = true,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("视频文件")
                        {
                            Patterns = new[]
                            {
                                "*.mp4", "*.mkv", "*.mov", "*.m4v", "*.avi", "*.ts", "*.m2ts", "*.mts",
                                "*.webm", "*.flv", "*.wmv", "*.mpg", "*.mpeg", "*.vob", "*.3gp",
                            },
                        },
                        FilePickerFileTypes.All,
                    },
                });
                paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
            }
            if (paths.Count > 0) return await IngestFilesAsync(paths);
            return new List<IngestResult>();
        }
        catch (Exception ex)
        {
            _vm.StatusText = "入库失败：" + ex.Message;
            return new List<IngestResult>();
        }
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (_store == null) return;
        RefreshFromStore();
        _vm.StatusText = "已刷新媒体库与文件状态";
    }

    private void OnBackToPlayerClick(object? sender, RoutedEventArgs e) => BackToPlayerRequested?.Invoke();

    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveSelectedMetadata();

    /// <summary>把当前编辑框内容保存到选中条目，返回是否成功。</summary>
    public bool SaveSelectedMetadata()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var entry = _vm.SelectedEntry;
        try
        {
            _store.UpdateMetadata(
                entry.Id,
                _vm.EditCode,
                _vm.EditTitle,
                LibraryStore.ParseNameList(_vm.EditActors),
                LibraryStore.ParseNameList(_vm.EditDirectors),
                LibraryStore.ParseNameList(_vm.EditCategories));
            _vm.DetailMessage = "";
            Reload(entry.Id);
            _vm.StatusText = $"已保存条目元数据：{_vm.SelectedEntry?.TitleDisplay ?? entry.Title}";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            return false;
        }
    }

    private void OnPlayInAppClick(object? sender, RoutedEventArgs e)
    {
        var entry = _vm.SelectedEntry;
        if (entry == null) return;
        if (!File.Exists(entry.FilePath))
        {
            _vm.DetailMessage = "原片处于丢失状态，无法在应用内播放：" + entry.FilePath;
            return;
        }
        OpenInPlayerRequested?.Invoke(entry);
    }

    private void OnOpenSystemClick(object? sender, RoutedEventArgs e)
    {
        var entry = _vm.SelectedEntry;
        if (entry == null) return;
        SystemOpenRequested?.Invoke(entry);
    }

    private async void OnReprobeClick(object? sender, RoutedEventArgs e)
    {
        await ReprobeSelectedAsync();
    }

    /// <summary>重新探测原片并回填技术参数。</summary>
    public async Task<bool> ReprobeSelectedAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var store = _store;
        var entry = _vm.SelectedEntry;
        if (!File.Exists(entry.FilePath))
        {
            _vm.DetailMessage = "原片不存在，无法重新探测：" + entry.FilePath;
            return false;
        }
        var ffprobe = AppServices.Tools.FfprobePath;
        if (ffprobe.Length == 0)
        {
            _vm.DetailMessage = "未找到 ffprobe.exe，无法重新探测";
            return false;
        }
        try
        {
            _vm.StatusText = "正在重新探测：" + Path.GetFileName(entry.FilePath);
            var info = await MediaProbe.ProbeAsync(ffprobe, entry.FilePath);
            var fp = await Task.Run(() => Fingerprint.ComputeQuick(entry.FilePath));
            await Task.Run(() => store.UpdateTechnical(entry.Id, entry.FilePath, info, fp));
            _vm.DetailMessage = "";
            Reload(entry.Id);
            _vm.StatusText = "已重新探测并回填技术参数：" + Path.GetFileName(entry.FilePath);
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = "重新探测失败：" + ex.Message;
            return false;
        }
    }

    private async void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        await RequestDeleteSelectedAsync();
    }

    /// <summary>「删除条目」按钮路径：弹出真实确认对话框，确认后删除，取消则保留。</summary>
    public async Task<bool> RequestDeleteSelectedAsync()
    {
        var entry = _vm.SelectedEntry;
        if (entry == null || _store == null) return false;
        var owner = TopLevel.GetTopLevel(this) as Window;
        bool confirmed = owner == null || await ConfirmDialog.ShowAsync(
            owner,
            $"确定删除条目「{entry.TitleDisplay}」？只删除媒体库记录，不会删除原片文件。",
            "删除");
        return confirmed && DeleteSelectedCore();
    }

    /// <summary>删除选中条目（级联清理关联、孤儿人员和类别、FTS 行）。</summary>
    public bool DeleteSelectedCore()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var entry = _vm.SelectedEntry;
        try
        {
            _store.Delete(entry.Id);
            _vm.DetailMessage = "";
            Reload(null);
            _vm.StatusText = $"已删除条目：{entry.TitleDisplay}（原片文件保留）";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = "删除失败：" + ex.Message;
            return false;
        }
    }
}
