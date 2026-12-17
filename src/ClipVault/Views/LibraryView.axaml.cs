using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.ViewModels;

namespace ClipVault.Views;

public partial class LibraryView : UserControl
{
    public event Action? BackToPlayerRequested;
    public event Action<LibraryEntry>? OpenInPlayerRequested;
    public event Action<LibraryEntry>? EditRequested;
    public event Action<LibraryEntry>? SystemOpenRequested;

    /// <summary>每页条数（默认 200；自测可调小以验证分页）。</summary>
    public int PageSize { get; set; } = 200;

    private readonly LibraryViewModel _vm = new();
    private LibraryStore? _store;
    private EntryQuery _query = new();

    /// <summary>自测可替换文件选择器来源；生产为空时使用 Avalonia 原生文件选择器。</summary>
    public Func<Task<IReadOnlyList<string>>>? FilePickerOverride { get; set; }

    /// <summary>自测可替换目录选择器来源（重定位指定目录 / 导入后扫描目录）。</summary>
    public Func<Task<string?>>? FolderPickerOverride { get; set; }

    /// <summary>自测可替换备份导出路径选择器来源。</summary>
    public Func<Task<string?>>? ExportPathOverride { get; set; }

    /// <summary>自测可替换备份导入文件选择器来源。</summary>
    public Func<Task<string?>>? ImportPathOverride { get; set; }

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

    // ---------------------------------------------------------------- 备份导出 / 导入

    /// <summary>把当前媒体库导出为 .mblib 备份包（不含原片视频文件）。</summary>
    public async Task<BackupExportResult?> ExportBackupAsync()
    {
        if (_store == null) return null;
        try
        {
            string? path;
            if (ExportPathOverride != null)
            {
                path = await ExportPathOverride();
            }
            else
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider == null) return null;
                var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "导出 ClipVault 备份包",
                    SuggestedFileName = $"ClipVault-{DateTime.Now:yyyyMMdd-HHmmss}{BackupService.Extension}",
                    DefaultExtension = "mblib",
                    FileTypeChoices = new[]
                    {
                        new FilePickerFileType("ClipVault 备份包") { Patterns = new[] { "*.mblib" } },
                    },
                });
                path = file?.TryGetLocalPath();
            }
            if (string.IsNullOrWhiteSpace(path)) return null;

            var store = _store;
            var target = path!;
            _vm.IsBusy = true;
            _vm.StatusText = "正在导出备份…";
            var res = await Task.Run(() => BackupService.Export(store, target));
            _vm.IsBusy = false;
            _vm.StatusText = $"备份导出成功：{res.EntryCount} 条条目，{MediaProbe.FormatSize(res.SizeBytes)} → {res.FilePath}";
            DiagLog.Write($"backup export: {res.FilePath} entries={res.EntryCount} size={res.SizeBytes}");
            return res;
        }
        catch (Exception ex)
        {
            _vm.IsBusy = false;
            DiagLog.Write("backup export failed: " + ex);
            _vm.StatusText = "备份导出失败：" + ex.Message;
            return null;
        }
    }

    private async void OnExportBackupClick(object? sender, RoutedEventArgs e)
    {
        await ExportBackupAsync();
    }

    private async void OnImportMergeClick(object? sender, RoutedEventArgs e)
    {
        await ImportBackupAsync(ImportMode.Merge);
    }

    private async void OnImportReplaceClick(object? sender, RoutedEventArgs e)
    {
        await ImportBackupAsync(ImportMode.Replace);
    }

    /// <summary>导入 .mblib 备份包：合并进现有库，或清空现有库后重建。导入后有缺失新条目时提示选择目录自动扫描重绑定。</summary>
    public async Task<ImportOutcome> ImportBackupAsync(ImportMode mode)
    {
        if (_store == null) return new ImportOutcome { Message = "媒体库未初始化" };
        var store = _store;
        try
        {
            if (mode == ImportMode.Replace)
            {
                var owner = TopLevel.GetTopLevel(this) as Window;
                long current = store.CountEntries();
                bool confirmed = owner == null || await ConfirmDialog.ShowAsync(
                    owner,
                    $"清空重建媒体库将删除当前 {current} 条条目、人员与类别，再导入备份包；原片视频文件不会被删除。确定继续？",
                    "清空并导入");
                if (!confirmed) return new ImportOutcome { Message = "已取消重建导入" };
            }

            string? path;
            if (ImportPathOverride != null)
            {
                path = await ImportPathOverride();
            }
            else
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.StorageProvider == null) return new ImportOutcome { Message = "文件选择器不可用" };
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择 ClipVault 备份包（.mblib）",
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("ClipVault 备份包") { Patterns = new[] { "*.mblib" } },
                        FilePickerFileTypes.All,
                    },
                });
                path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            }
            if (string.IsNullOrWhiteSpace(path))
                return new ImportOutcome { Message = "未选择备份包" };

            _vm.IsBusy = true;
            _vm.StatusText = $"正在导入备份：{Path.GetFileName(path)}…";
            var p = path!;
            var summary = await Task.Run(() => BackupService.Import(store, p, new ImportOptions { Mode = mode }));
            _vm.IsBusy = false;

            long? selectId = summary.CreatedIds.Count > 0 ? summary.CreatedIds[0]
                : summary.MergedIds.Count > 0 ? summary.MergedIds[0] : null;
            ReloadAll(selectId);

            string modeLabel = mode == ImportMode.Replace ? "重建" : "合并";
            var msg = $"备份导入完成（{modeLabel}）：备份 {summary.TotalInBackup} 条，新增 {summary.Created} 条，合并 {summary.Merged} 条";
            if (mode == ImportMode.Replace) msg += $"，已清空 {summary.ReplacedCleared} 条旧条目";
            msg += $"，当前缺失 {store.CountMissing()} 条";

            RelocationResult? relocation = null;
            var missingNew = store.GetMissingEntries(summary.CreatedIds);
            if (missingNew.Count > 0)
            {
                _vm.StatusText = msg + $"；有 {missingNew.Count} 条新导入原片缺失，请选择目标目录扫描重绑定…";
                string? scanDir = await PickFolderPathAsync("选择目标媒体目录（按内容指纹重新绑定缺失原片）");
                if (!string.IsNullOrWhiteSpace(scanDir))
                {
                    relocation = await RelocateFromDirectoryAsync(scanDir!, summary.CreatedIds);
                    msg += $"；扫描目录重绑定 {relocation.Relocated.Count} 条，仍丢失 {relocation.MissingRemaining} 条";
                }
                else
                {
                    msg += "；未选择扫描目录，缺失条目可稍后使用重定位按钮";
                }
            }

            _vm.StatusText = msg;
            DiagLog.Write($"backup import mode={mode} archive={p} created={summary.Created} merged={summary.Merged} cleared={summary.ReplacedCleared} relocated={relocation?.Relocated.Count ?? 0}");
            return new ImportOutcome
            {
                Completed = true,
                Summary = summary,
                Relocation = relocation,
                Message = msg,
            };
        }
        catch (Exception ex)
        {
            _vm.IsBusy = false;
            DiagLog.Write("backup import failed: " + ex);
            _vm.StatusText = "备份导入失败：" + ex.Message;
            return new ImportOutcome { Message = ex.Message };
        }
    }

    /// <summary>重置筛选并重新加载全部条目，可选中指定条目。</summary>
    public void ReloadAll(long? selectId = null)
    {
        _vm.ResetFilters();
        _query = new EntryQuery();
        Reload(selectId);
    }

    private async Task<string?> PickFolderPathAsync(string title)
    {
        if (FolderPickerOverride != null) return await FolderPickerOverride();
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider == null) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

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
            string? dir = await PickFolderPathAsync("选择要扫描重定位的目录");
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
            var input = paths.ToList();
            var validPaths = new List<string>();
            foreach (var raw in input)
            {
                try
                {
                    var path = Path.GetFullPath(raw);
                    if (!File.Exists(path)) errors.Add($"{Path.GetFileName(path)}：文件不存在");
                    else validPaths.Add(path);
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(raw)}：{ex.Message}");
                }
            }
            if (validPaths.Count == 0)
            {
                Reload(null);
                _vm.StatusText = "入库完成：新建 0 条，已存在 0 条；" + string.Join("；", errors);
                return results;
            }

            _vm.StatusText = $"正在入库：并行探测 {validPaths.Count} 个文件…";
            var probes = new MediaInfo?[validPaths.Count];
            var fingerprints = new string[validPaths.Count];
            var perFileErrors = new string?[validPaths.Count];
            var ffprobe = AppServices.Tools.FfprobePath;
            using var gate = new SemaphoreSlim(4);
            var probeTasks = validPaths.Select(async (path, index) =>
            {
                await gate.WaitAsync();
                try
                {
                    if (ffprobe.Length > 0)
                    {
                        try
                        {
                            probes[index] = await MediaProbe.ProbeAsync(ffprobe, path);
                        }
                        catch (Exception ex)
                        {
                            DiagLog.Write($"library probe failed: {path}: {ex.Message}");
                            perFileErrors[index] = $"{Path.GetFileName(path)}：探测失败 {ex.Message}";
                        }
                    }
                    else
                    {
                        perFileErrors[index] = $"{Path.GetFileName(path)}：未找到 ffprobe.exe，技术参数未回填";
                    }
                    fingerprints[index] = await Task.Run(() => Fingerprint.ComputeQuick(path));
                }
                catch (Exception ex)
                {
                    DiagLog.Write($"ingest prepare failed: {path}: {ex}");
                    perFileErrors[index] = $"{Path.GetFileName(path)}：{ex.Message}";
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();
            await Task.WhenAll(probeTasks);

            var candidates = new List<IngestBatchItem>();
            for (int i = 0; i < validPaths.Count; i++)
            {
                if (perFileErrors[i] != null) errors.Add(perFileErrors[i]!);
                if (string.IsNullOrEmpty(fingerprints[i])) continue;
                candidates.Add(new IngestBatchItem
                {
                    Path = validPaths[i],
                    Info = probes[i],
                    Fingerprint = fingerprints[i],
                });
            }

            if (candidates.Count > 0)
            {
                _vm.StatusText = $"正在写入媒体库：{candidates.Count} 条…";
                results = await Task.Run(() => store.IngestBatch(candidates));
                foreach (var result in results)
                {
                    lastId = result.EntryId;
                    if (result.Created) created++; else existing++;
                    DiagLog.Write($"ingest {(result.Created ? "created" : "existing")}: id={result.EntryId} path={result.Entry.FilePath}");
                }
            }
        }
        catch (Exception ex)
        {
            DiagLog.Write("ingest batch failed: " + ex);
            errors.Add(ex.Message);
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

    private void OnEditClick(object? sender, RoutedEventArgs e)
    {
        var entry = _vm.SelectedEntry;
        if (entry == null) return;
        if (!File.Exists(entry.FilePath))
        {
            _vm.DetailMessage = "原片处于丢失状态，无法进入剪辑台：" + entry.FilePath;
            return;
        }
        EditRequested?.Invoke(entry);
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

public sealed class ImportOutcome
{
    public bool Completed { get; init; }
    public BackupImportSummary? Summary { get; init; }
    public RelocationResult? Relocation { get; init; }
    public string Message { get; init; } = "";
}
