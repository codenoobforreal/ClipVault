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

    /// <summary>每页条数（默认 200；自测可调小以验证分页）。</summary>
    public int PageSize { get; set; } = 200;

    private readonly LibraryViewModel _vm = new();
    private LibraryStore? _store;
    private EntryQuery _query = new();

    /// <summary>自测可替换文件选择器来源；生产为空时使用 Avalonia 原生文件选择器。</summary>
    public Func<Task<IReadOnlyList<string>>>? FilePickerOverride { get; set; }

    /// <summary>自测可替换目录选择器来源（重定位指定目录）。</summary>
    public Func<Task<string?>>? FolderPickerOverride { get; set; }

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
        _query = new EntryQuery();
        Reload();
    }

    public void Reload(long? selectId = null)
    {
        if (_store == null) return;
        try
        {
            _store.RefreshFileStatuses();
            var result = _store.Search(_query, PageSize, 0);
            _vm.LoadEntries(result.Entries, selectId, result.HasMore);
            _vm.CountText = FormatCount(result);
            _vm.EmptyHintText = _query.IsEmpty
                ? "媒体库为空。点击「入库视频…」选择本地视频，或把视频拖入播放器窗口，即可自动入库并回填技术参数。"
                : "没有匹配的条目。调整筛选条件或点击「重置」。";
        }
        catch (Exception ex)
        {
            DiagLog.Write("library reload failed: " + ex);
            _vm.StatusText = "读取媒体库失败：" + ex.Message;
        }
    }

    private static string FormatCount(SearchResult r)
        => $"匹配 {r.TotalCount} 条 · 在线 {r.OnlineCount} · 丢失 {r.MissingCount}";

    /// <summary>应用筛选栏当前条件并回到第一页。</summary>
    public bool ApplyFilter()
    {
        if (!_vm.TryBuildQuery(out var query, out var error))
        {
            _vm.StatusText = "筛选条件错误：" + error;
            return false;
        }
        _query = query;
        _vm.DetailMessage = "";
        Reload();
        _vm.StatusText = _query.IsEmpty ? "已显示全部条目" : "已应用筛选条件";
        return true;
    }

    public void ResetFilter()
    {
        _vm.ResetFilters();
        _query = new EntryQuery();
        _vm.DetailMessage = "";
        Reload();
        _vm.StatusText = "已重置筛选";
    }

    /// <summary>追加下一页（结果分页）。</summary>
    public void LoadMore()
    {
        if (_store == null || !_vm.HasMore) return;
        try
        {
            int already = _vm.Entries.Count;
            var result = _store.Search(_query, PageSize, already);
            bool hasMore = already + result.Entries.Count < result.TotalCount;
            _vm.AppendEntries(result.Entries, hasMore);
            _vm.CountText = FormatCount(result);
        }
        catch (Exception ex)
        {
            DiagLog.Write("library load more failed: " + ex.Message);
            _vm.StatusText = "加载更多失败：" + ex.Message;
        }
    }

    public void ReloadSelecting(long? id) => Reload(id);

    // ---------------------------------------------------------------- 重定位

    private async void OnRelocateHistoryClick(object? sender, RoutedEventArgs e)
    {
        await RelocateHistoryAsync();
    }

    private async void OnRelocateDirectoryClick(object? sender, RoutedEventArgs e)
    {
        await PickAndRelocateDirectoryAsync();
    }

    /// <summary>扫描媒体库中所有条目原片路径所在的目录（历史媒体目录），重定位全部丢失条目。</summary>
    public async Task<RelocationResult> RelocateHistoryAsync()
    {
        if (_store == null) return new RelocationResult();
        var dirs = _store.GetHistoricalDirectories();
        return await RunRelocationAsync(dirs, null, "历史媒体目录");
    }

    /// <summary>「重定位目录…」按钮路径：选择目录后重定位；若当前选中条目丢失则只重定位该条目，否则重定位全部丢失条目。</summary>
    public async Task<RelocationResult?> PickAndRelocateDirectoryAsync()
    {
        if (_store == null) return null;
        try
        {
            string? dir;
            if (FolderPickerOverride != null)
            {
                dir = await FolderPickerOverride();
            }
            else
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider == null) return null;
                var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "选择要扫描重定位的目录",
                    AllowMultiple = false,
                });
                dir = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
            }
            if (string.IsNullOrWhiteSpace(dir)) return null;
            IReadOnlyCollection<long>? only = null;
            if (_vm.SelectedEntry is { IsOnline: false } sel) only = new[] { sel.Id };
            return await RunRelocationAsync(new[] { dir! }, only, "指定目录");
        }
        catch (Exception ex)
        {
            DiagLog.Write("relocate directory failed: " + ex);
            _vm.StatusText = "重定位失败：" + ex.Message;
            return null;
        }
    }

    /// <summary>直接从指定目录重定位（可限定条目集合）。</summary>
    public async Task<RelocationResult> RelocateFromDirectoryAsync(string directory, IReadOnlyCollection<long>? onlyEntryIds = null)
    {
        if (_store == null) return new RelocationResult();
        return await RunRelocationAsync(new[] { directory }, onlyEntryIds, "指定目录");
    }

    private async Task<RelocationResult> RunRelocationAsync(IReadOnlyList<string> dirs, IReadOnlyCollection<long>? only, string label)
    {
        if (_store == null) return new RelocationResult();
        var store = _store;
        _vm.IsBusy = true;
        _vm.StatusText = $"正在重定位（{label}）…";
        var progress = new Progress<RelocationProgress>(p =>
        {
            if (!_vm.IsBusy) return;
            _vm.StatusText = $"正在扫描 {p.CurrentDirectory}：已扫描 {p.ScannedFiles} 个文件，大小候选 {p.SizeCandidates}，已重定位 {p.Relocated} 条";
        });
        RelocationResult result;
        try
        {
            result = await Task.Run(() => new RelocationService().Relocate(store, dirs, only, progress));
        }
        catch (Exception ex)
        {
            DiagLog.Write("relocate failed: " + ex);
            _vm.IsBusy = false;
            _vm.StatusText = "重定位失败：" + ex.Message;
            return new RelocationResult();
        }
        _vm.IsBusy = false;

        long? selectId = _vm.SelectedEntry?.Id;
        var hit = result.Relocated.FirstOrDefault(r => r.EntryId == selectId) ?? result.Relocated.FirstOrDefault();
        if (hit != null) selectId = hit.EntryId;
        Reload(selectId);

        var msg = $"重定位完成（{label}）：扫描 {result.ScannedFiles} 个文件，大小候选 {result.SizeCandidates}，重定位 {result.Relocated.Count} 条，仍丢失 {result.MissingRemaining} 条，耗时 {result.ElapsedMs} ms";
        if (result.Errors.Count > 0) msg += "；" + string.Join("；", result.Errors.Take(3));
        _vm.StatusText = msg;
        if (hit != null)
            _vm.DetailMessage = $"已重定位：{hit.OldPath} → {hit.NewPath}";
        else if (only != null)
            _vm.DetailMessage = "未找到匹配的内容指纹：" + (dirs.FirstOrDefault() ?? "");
        else
            _vm.DetailMessage = "";
        return result;
    }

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

    private void OnSearchClick(object? sender, RoutedEventArgs e) => ApplyFilter();

    private void OnResetFilterClick(object? sender, RoutedEventArgs e) => ResetFilter();

    private void OnLoadMoreClick(object? sender, RoutedEventArgs e) => LoadMore();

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
