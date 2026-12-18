using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault.ViewModels;

/// <summary>媒体库工作台与界面之间的适配器接缝：文件 / 目录选择与确认对话框。</summary>
public interface ILibraryWorkspaceUi
{
    Task<IReadOnlyList<string>> PickIngestFilesAsync();
    Task<ManualEntryInput?> CreateManualEntryAsync();
    Task<string?> PickLinkFileAsync();
    Task<string?> PickBackupExportPathAsync();
    Task<string?> PickBackupImportPathAsync();
    Task<string?> PickFolderAsync(string title);
    Task<bool> ConfirmAsync(string message, string confirmLabel);
}

/// <summary>
/// 媒体库工作台 module：持有媒体库视图模型并编排用例
/// （筛选 → 查询 → 分页、入库、录入、重新探测、删除、导出备份、导入重建、重定位）。
/// 文件 / 目录选择与确认对话框经 ILibraryWorkspaceUi 接缝注入；视图只做绑定、原生选择器与展示。
/// </summary>
public sealed class LibraryWorkspace
{
    private readonly ILibraryWorkspaceUi _ui;
    private readonly string _ffprobePath;
    private readonly Func<LibraryStore, LibraryIntake>? _intakeFactory;
    private readonly LibraryViewModel _vm = new();
    private LibraryStore? _store;
    private LibraryIntake? _intake;
    private EntryQuery _query = new();

    public LibraryWorkspace(ILibraryWorkspaceUi ui, string ffprobePath)
        : this(ui, ffprobePath, null)
    {
    }

    /// <summary>自测/单测可注入假媒体进程的入库 module，避免工作台流程依赖真实 ffprobe。</summary>
    internal LibraryWorkspace(ILibraryWorkspaceUi ui, string ffprobePath, Func<LibraryStore, LibraryIntake>? intakeFactory)
    {
        _ui = ui;
        _ffprobePath = ffprobePath ?? "";
        _intakeFactory = intakeFactory;
    }

    /// <summary>每页条数（默认 200；自测可调小以验证分页）。</summary>
    public int PageSize { get; set; } = 200;

    public LibraryViewModel ViewModel => _vm;
    public LibraryStore? Store => _store;
    private LibraryIntake? Intake => _store == null
        ? null
        : (_intake ??= _intakeFactory != null ? _intakeFactory(_store) : new LibraryIntake(_store, _ffprobePath));

    /// <summary>切换媒体库存储并重新加载列表（自测也用它注入临时库）。</summary>
    public void UseStore(LibraryStore store)
    {
        AttachStore(store);
        Reload();
    }

    /// <summary>只挂接存储不加载（UI 启动路径：随后用异步加载避免阻塞界面线程）。</summary>
    public void AttachStore(LibraryStore store)
    {
        _store = store;
        _intake = null;
        _query = new EntryQuery();
    }

    /// <summary>切换媒体库存储并在后台重新加载列表（UI 路径）。</summary>
    public async Task UseStoreAsync(LibraryStore store)
    {
        AttachStore(store);
        await ReloadAsync();
    }

    private int _reloadGeneration;

    public void Reload(long? selectId = null)
    {
        if (_store == null) return;
        var store = _store;
        int gen = ++_reloadGeneration;
        try
        {
            store.RefreshFileStatuses();
            var result = store.Search(_query, PageSize, 0);
            ApplyReloadResult(store, gen, _query, result, selectId);
        }
        catch (Exception ex)
        {
            DiagLog.Write("library reload failed: " + ex);
            _vm.StatusText = "读取媒体库失败：" + ex.Message;
        }
    }

    /// <summary>异步重载：文件状态刷新与查询放到后台线程，结果回到调用上下文写入视图模型。</summary>
    public async Task ReloadAsync(long? selectId = null)
    {
        if (_store == null) return;
        var store = _store;
        var query = _query;
        int gen = ++_reloadGeneration;
        try
        {
            var result = await Task.Run(() =>
            {
                store.RefreshFileStatuses();
                return store.Search(query, PageSize, 0);
            });
            ApplyReloadResult(store, gen, query, result, selectId);
        }
        catch (Exception ex)
        {
            DiagLog.Write("library reload failed: " + ex);
            _vm.StatusText = "读取媒体库失败：" + ex.Message;
        }
    }

    private void ApplyReloadResult(LibraryStore store, int gen, EntryQuery query, SearchResult result, long? selectId)
    {
        // 存储已切换或已有更新的重载请求时丢弃过期结果
        if (gen != _reloadGeneration || !ReferenceEquals(store, _store)) return;
        _vm.LoadEntries(result.Entries, selectId, result.HasMore);
        _vm.CountText = FormatCount(result);
        _vm.EmptyHintText = query.IsEmpty
            ? "媒体库为空。点击「入库视频…」选择本地视频，或点击「新建条目」只录入元数据；把视频拖入播放器窗口也可自动入库。"
            : "没有匹配的条目。调整筛选条件或点击「重置」。";
    }

    private static string FormatCount(SearchResult r)
        => $"匹配 {r.TotalCount} 条 · 在线 {r.OnlineCount} · 丢失 {r.MissingCount} · 待关联 {r.PendingCount}";

    /// <summary>应用筛选栏当前条件并回到第一页。</summary>
    public bool ApplyFilter()
    {
        if (!TryBuildFilterQuery(out var query)) return false;
        _query = query;
        _vm.DetailMessage = "";
        Reload();
        _vm.StatusText = _query.IsEmpty ? "已显示全部条目" : "已应用筛选条件";
        return true;
    }

    /// <summary>应用筛选栏当前条件并在后台重载（UI 路径）。</summary>
    public async Task<bool> ApplyFilterAsync()
    {
        if (!TryBuildFilterQuery(out var query)) return false;
        _query = query;
        _vm.DetailMessage = "";
        await ReloadAsync();
        _vm.StatusText = _query.IsEmpty ? "已显示全部条目" : "已应用筛选条件";
        return true;
    }

    private bool TryBuildFilterQuery(out EntryQuery query)
    {
        query = _query;
        if (!_vm.TryBuildQuery(out var built, out var error))
        {
            _vm.StatusText = "筛选条件错误：" + error;
            return false;
        }
        query = built;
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

    /// <summary>重置筛选并在后台重载（UI 路径）。</summary>
    public async Task ResetFilterAsync()
    {
        _vm.ResetFilters();
        _query = new EntryQuery();
        _vm.DetailMessage = "";
        await ReloadAsync();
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

    /// <summary>在后台追加下一页（UI 路径）。</summary>
    public async Task LoadMoreAsync()
    {
        if (_store == null || !_vm.HasMore) return;
        var store = _store;
        var query = _query;
        int already = _vm.Entries.Count;
        int gen = _reloadGeneration;
        try
        {
            var result = await Task.Run(() => store.Search(query, PageSize, already));
            if (gen != _reloadGeneration || !ReferenceEquals(store, _store)) return;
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

    /// <summary>重置筛选并重新加载全部条目，可选中指定条目。</summary>
    public void ReloadAll(long? selectId = null)
    {
        _vm.ResetFilters();
        _query = new EntryQuery();
        Reload(selectId);
    }

    /// <summary>重置筛选并在后台重新加载全部条目（UI 路径）。</summary>
    public async Task ReloadAllAsync(long? selectId = null)
    {
        _vm.ResetFilters();
        _query = new EntryQuery();
        await ReloadAsync(selectId);
    }

    public void RefreshFromStore()
    {
        if (_store == null) return;
        var prevId = _vm.SelectedEntry?.Id;
        Reload(prevId);
    }

    /// <summary>在后台从存储刷新当前列表并保留选中项（UI 路径）。</summary>
    public async Task RefreshFromStoreAsync()
    {
        if (_store == null) return;
        var prevId = _vm.SelectedEntry?.Id;
        await ReloadAsync(prevId);
    }

    public void SetStatus(string text) => _vm.StatusText = text;
    public void SetDetailMessage(string text) => _vm.DetailMessage = text;

    // ---------------------------------------------------------------- 备份导出 / 导入

    /// <summary>把当前媒体库导出为 .mblib 备份包（不含原片视频文件）。</summary>
    public async Task<BackupExportResult?> ExportBackupAsync()
    {
        if (_store == null) return null;
        try
        {
            string? path = await _ui.PickBackupExportPathAsync();
            if (string.IsNullOrWhiteSpace(path)) return null;

            var store = _store;
            var target = path!;
            _vm.IsBusy = true;
            _vm.StatusText = "正在导出备份…";
            _vm.HasActivity = true;
            _vm.ActivityProgress = 0;
            _vm.ActivityText = $"正在导出 {store.GetStats().TotalEntries} 条条目（生成中）";
            var backup = new BackupModule(store);
            var res = await backup.ExportBackupAsync(target);
            _vm.ActivityProgress = 1;
            _vm.ActivityText = "导出完成";
            _vm.HasActivity = false;
            _vm.IsBusy = false;
            _vm.StatusText = $"备份导出成功：{res.EntryCount} 条条目，{MediaProbe.FormatSize(res.SizeBytes)} → {res.FilePath}";
            DiagLog.Write($"backup export: {res.FilePath} entries={res.EntryCount} size={res.SizeBytes}");
            return res;
        }
        catch (Exception ex)
        {
            _vm.IsBusy = false;
            _vm.HasActivity = false;
            DiagLog.Write("backup export failed: " + ex);
            _vm.StatusText = "备份导出失败：" + ex.Message;
            return null;
        }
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
                long current = store.GetStats().TotalEntries;
                bool confirmed = await _ui.ConfirmAsync(
                    $"清空重建媒体库将删除当前 {current} 条条目、人员与类别，再导入备份包；原片视频文件不会被删除。确定继续？",
                    "清空并导入");
                if (!confirmed) return new ImportOutcome { Message = "已取消重建导入" };
            }

            string? path = await _ui.PickBackupImportPathAsync();
            if (string.IsNullOrWhiteSpace(path))
                return new ImportOutcome { Message = "未选择备份包" };

            _vm.IsBusy = true;
            _vm.StatusText = $"正在导入备份：{Path.GetFileName(path)}…";
            _vm.HasActivity = true;
            _vm.ActivityProgress = 0;
            _vm.ActivityText = "正在导入备份（解析中）";
            var backup = new BackupModule(store);
            var outcome = await backup.ImportRebuildAsync(
                path!,
                mode,
                chooseRelocateDirectory: async summary =>
                {
                    _vm.StatusText = BackupModule.DescribeImport(mode, summary)
                        + $"；有 {summary.MissingCreatedIds.Count} 条新导入原片缺失，请选择目标目录扫描重绑定…";
                    return await _ui.PickFolderAsync("选择目标媒体目录（按内容指纹重新绑定缺失原片）");
                });
            _vm.IsBusy = false;
            _vm.ActivityProgress = 1;
            _vm.ActivityText = "导入完成";

            if (!outcome.Completed)
            {
                _vm.StatusText = "备份导入失败：" + outcome.Message;
                return outcome;
            }

            var summary = outcome.Summary!;
            var hit = outcome.Relocation?.Relocated.FirstOrDefault();
            long? selectId = hit?.EntryId
                ?? (summary.CreatedIds.Count > 0 ? summary.CreatedIds[0]
                    : summary.MergedIds.Count > 0 ? summary.MergedIds[0] : null);
            await ReloadAllAsync(selectId);
            _vm.DetailMessage = hit != null ? $"已重定位：{hit.OldPath} → {hit.NewPath}" : "";
            _vm.StatusText = outcome.Message;
            return outcome;
        }
        catch (Exception ex)
        {
            _vm.IsBusy = false;
            _vm.HasActivity = false;
            DiagLog.Write("backup import failed: " + ex);
            _vm.StatusText = "备份导入失败：" + ex.Message;
            return new ImportOutcome { Message = ex.Message };
        }
    }

    // ---------------------------------------------------------------- 重定位

    /// <summary>扫描媒体库中所有条目原片路径所在的目录（历史媒体目录），重定位全部丢失条目。</summary>
    public async Task<RelocationResult> RelocateHistoryAsync()
    {
        if (_store == null) return new RelocationResult();
        return await RunRelocationAsync(null, null, "历史媒体目录");
    }

    /// <summary>「重定位目录…」按钮路径：选择目录后重定位；若当前选中条目丢失则只重定位该条目，否则重定位全部丢失条目。</summary>
    public async Task<RelocationResult?> PickAndRelocateDirectoryAsync()
    {
        if (_store == null) return null;
        try
        {
            string? dir = await _ui.PickFolderAsync("选择要扫描重定位的目录");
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

    private async Task<RelocationResult> RunRelocationAsync(string[]? dirs, IReadOnlyCollection<long>? only, string label)
    {
        if (_store == null) return new RelocationResult();
        var store = _store;
        _vm.IsBusy = true;
        _vm.StatusText = $"正在重定位（{label}）…";
        _vm.HasActivity = true;
        _vm.ActivityProgress = 0;
        _vm.ActivityText = "正在重定位 0%";
        var progress = new Progress<RelocationProgress>(p =>
        {
            if (!_vm.IsBusy) return;
            _vm.ActivityText = $"扫描 {p.ScannedFiles} 个文件 · 大小候选 {p.SizeCandidates} · 已重定位 {p.Relocated} 条";
            _vm.StatusText = $"正在扫描 {p.CurrentDirectory}：已扫描 {p.ScannedFiles} 个文件，大小候选 {p.SizeCandidates}，已重定位 {p.Relocated} 条";
        });
        RelocationResult result;
        try
        {
            result = await Task.Run(() => store.RelocateMissing(dirs, only, progress));
        }
        catch (Exception ex)
        {
            DiagLog.Write("relocate failed: " + ex);
            _vm.IsBusy = false;
            _vm.HasActivity = false;
            _vm.StatusText = "重定位失败：" + ex.Message;
            return new RelocationResult();
        }
        _vm.IsBusy = false;
        _vm.ActivityProgress = 1;
        _vm.ActivityText = "重定位完成";
        _vm.HasActivity = false;

        long? selectId = _vm.SelectedEntry?.Id;
        var hit = result.Relocated.FirstOrDefault(r => r.EntryId == selectId) ?? result.Relocated.FirstOrDefault();
        if (hit != null) selectId = hit.EntryId;
        await ReloadAsync(selectId);

        var msg = $"重定位完成（{label}）：扫描 {result.ScannedFiles} 个文件，大小候选 {result.SizeCandidates}，重定位 {result.Relocated.Count} 条，仍丢失 {result.MissingRemaining} 条，耗时 {result.ElapsedMs} ms";
        if (result.Errors.Count > 0) msg += "；" + string.Join("；", result.Errors.Take(3));
        _vm.StatusText = msg;
        if (hit != null)
            _vm.DetailMessage = $"已重定位：{hit.OldPath} → {hit.NewPath}";
        else if (only != null)
            _vm.DetailMessage = "未找到匹配的内容指纹：" + (dirs is { Length: > 0 } ? dirs[0] : "历史媒体目录");
        else
            _vm.DetailMessage = "";
        return result;
    }

    // ---------------------------------------------------------------- 入库

    /// <summary>入库一个或多个本地视频：校验原片、探测技术参数、计算内容指纹并写入媒体库。</summary>
    public async Task<List<IngestResult>> IngestFilesAsync(IEnumerable<string> paths)
    {
        var results = new List<IngestResult>();
        var intake = Intake;
        if (intake == null) return results;
        _vm.IsBusy = true;
        var inputList = paths.ToList();
        try
        {
            _vm.StatusText = "正在入库：并行探测文件…";
            _vm.HasActivity = true;
            _vm.ActivityProgress = 0;
            _vm.ActivityText = $"正在入库 {inputList.Count} 个文件 0%";
            var outcome = await intake.IngestAsync(inputList);
            _vm.ActivityProgress = 1;
            _vm.ActivityText = $"入库处理完成 {inputList.Count}/{inputList.Count}";
            results = outcome.ToIngestResults();
            foreach (var r in results)
            {
                DiagLog.Write($"ingest {(r.Created ? "created" : "existing")}: id={r.EntryId} path={r.Entry.FilePath}");
            }
            long? lastId = results.Count > 0 ? results[^1].EntryId : null;
            await ReloadAsync(lastId);
            var msg = $"入库完成：新建 {outcome.CreatedCount} 条，已存在 {outcome.ExistingCount} 条";
            var errors = outcome.Errors;
            if (errors.Count > 0) msg += "；" + string.Join("；", errors);
            _vm.StatusText = msg;
        }
        catch (Exception ex)
        {
            DiagLog.Write("ingest batch failed: " + ex);
            await ReloadAsync(null);
            _vm.StatusText = "入库完成：新建 0 条，已存在 0 条；" + ex.Message;
        }
        finally
        {
            _vm.HasActivity = false;
            _vm.IsBusy = false;
        }
        return results;
    }

    /// <summary>「入库视频…」按钮路径：选择文件后入库。</summary>
    public async Task<List<IngestResult>> PickAndIngestAsync()
    {
        if (_store == null) return new List<IngestResult>();
        try
        {
            IReadOnlyList<string> paths = await _ui.PickIngestFilesAsync();
            if (paths.Count > 0) return await IngestFilesAsync(paths);
            return new List<IngestResult>();
        }
        catch (Exception ex)
        {
            _vm.StatusText = "入库失败：" + ex.Message;
            return new List<IngestResult>();
        }
    }

    /// <summary>「新建条目」按钮路径：无原片也能建条目，标题留空时由存储层分配占位标题。</summary>
    public async Task CreateManualEntryAsync()
    {
        var store = _store;
        if (store == null) return;
        try
        {
            var input = await _ui.CreateManualEntryAsync();
            if (input == null) return;
            var actors = LibraryStore.ParseNameList(input.Actors);
            var directors = LibraryStore.ParseNameList(input.Directors);
            var categories = LibraryStore.ParseNameList(input.Categories);
            var entry = await Task.Run(() => store.CreateManual(
                input.Code,
                input.Title,
                actors,
                directors,
                categories));
            await ReloadAsync(entry.Id);
            _vm.StatusText = $"已新建条目：{entry.TitleDisplay}（待关联原片）";
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "新建条目失败：" + ex.Message;
        }
    }

    /// <summary>把本地文件关联到选中条目（占位条目拿到原片后回填技术参数）。</summary>
    public async Task<bool> LinkSelectedFileAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var entry = _vm.SelectedEntry;
        try
        {
            string? path = await _ui.PickLinkFileAsync();
            if (string.IsNullOrWhiteSpace(path)) return false;
            var intake = Intake;
            if (intake == null) return false;
            _vm.IsBusy = true;
            _vm.StatusText = "正在关联原片并回填技术参数…";
            var result = await intake.AttachAsync(entry.Id, path!);
            _vm.IsBusy = false;
            if (result.Error.Length > 0)
            {
                _vm.DetailMessage = result.Error;
                _vm.StatusText = result.Error;
                return false;
            }
            _vm.DetailMessage = "";
            await ReloadAsync(entry.Id);
            _vm.StatusText = $"已关联原片：{Path.GetFileName(result.Path)}";
            return true;
        }
        catch (Exception ex)
        {
            _vm.IsBusy = false;
            _vm.DetailMessage = "关联原片失败：" + ex.Message;
            _vm.StatusText = "关联原片失败：" + ex.Message;
            return false;
        }
    }

    // ---------------------------------------------------------------- 录入 / 重新探测 / 删除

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

    /// <summary>把当前编辑框内容保存到选中条目（UI 路径）：数据库更新与重载放到后台线程。</summary>
    public async Task<bool> SaveSelectedMetadataAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var store = _store;
        var entry = _vm.SelectedEntry;
        try
        {
            string code = _vm.EditCode;
            string title = _vm.EditTitle;
            var actors = LibraryStore.ParseNameList(_vm.EditActors);
            var directors = LibraryStore.ParseNameList(_vm.EditDirectors);
            var categories = LibraryStore.ParseNameList(_vm.EditCategories);
            await Task.Run(() => store.UpdateMetadata(entry.Id, code, title, actors, directors, categories));
            _vm.DetailMessage = "";
            await ReloadAsync(entry.Id);
            _vm.StatusText = $"已保存条目元数据：{_vm.SelectedEntry?.TitleDisplay ?? entry.Title}";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            return false;
        }
    }

    /// <summary>重新探测原片并回填技术参数。</summary>
    public async Task<bool> ReprobeSelectedAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var intake = Intake!;
        var entry = _vm.SelectedEntry;
        _vm.StatusText = "正在重新探测：" + Path.GetFileName(entry.FilePath);
        var res = await intake.ReprobeAsync(entry.Id, entry.FilePath);
        if (res.Error.Length > 0)
        {
            _vm.DetailMessage = res.Error;
            return false;
        }
        _vm.DetailMessage = "";
        await ReloadAsync(entry.Id);
        _vm.StatusText = "已重新探测并回填技术参数：" + Path.GetFileName(entry.FilePath);
        return true;
    }

    /// <summary>「删除条目」按钮路径：经确认后删除选中条目，取消则保留。</summary>
    public async Task<bool> RequestDeleteSelectedAsync()
    {
        var entry = _vm.SelectedEntry;
        if (entry == null || _store == null) return false;
        bool confirmed = await _ui.ConfirmAsync(
            $"确定删除条目「{entry.TitleDisplay}」？只删除媒体库记录，不会删除原片文件。",
            "删除");
        return confirmed && await DeleteSelectedCoreAsync();
    }

    /// <summary>异步删除选中条目（UI 路径）：数据库删除与重载放到后台线程。</summary>
    public async Task<bool> DeleteSelectedCoreAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var store = _store;
        var entry = _vm.SelectedEntry;
        try
        {
            await Task.Run(() => store.Delete(entry.Id));
            _vm.DetailMessage = "";
            await ReloadAsync(null);
            _vm.StatusText = $"已删除条目：{entry.TitleDisplay}（原片文件保留）";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = "删除失败：" + ex.Message;
            return false;
        }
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
