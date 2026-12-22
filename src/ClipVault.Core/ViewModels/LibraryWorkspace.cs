using ClipVault.Backup;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault.ViewModels;

/// <summary>媒体库工作台与界面之间的适配器接缝：文件 / 目录选择与确认对话框。</summary>
public interface ILibraryWorkspaceUi
{
    Task<IReadOnlyList<string>> PickIngestFilesAsync();
    Task<string?> PickLinkFileAsync();
    Task<string?> PickBackupExportPathAsync();
    Task<string?> PickBackupImportPathAsync();
    Task<string?> PickFolderAsync(string title);
    Task<bool> ConfirmAsync(string message, string confirmLabel);
}

/// <summary>
/// 媒体库工作台：持有视图模型并编排筛选/分页、入库、录入、重新探测、删除、备份导入导出与重定位。
/// interface 只提供异步形状：在带同步上下文的线程（UI）调用；await 返回后 ViewModel 与集合已更新；
/// module 内部把存储 IO、搜索与文件状态刷新放到 Task.Run，更新 ViewModel 前不使用 ConfigureAwait(false)。
/// </summary>
public sealed class LibraryWorkspace
{
    private readonly ILibraryWorkspaceUi _ui;
    private readonly string _ffprobePath;
    private readonly AssetStore _assets;
    private readonly Func<LibraryStore, LibraryIntake>? _intakeFactory;
    private readonly LibraryViewModel _vm = new();
    private LibraryStore? _store;
    private LibraryIntake? _intake;
    private EntryQuery _query = new();
    private BrowseScope _scope = BrowseScope.All;
    private int _pageIndex;
    private int _reloadGeneration;

    /// <summary>"全部条目"页默认每页条数；可选项见 <see cref="PageSizeOptions"/>。</summary>
    public const int DefaultPageSize = 50;

    /// <summary>界面每页条数下拉选项（25 / 50 / 100）。</summary>
    public static readonly int[] PageSizeOptions = [25, 50, 100];

    /// <summary>自测/单测可注入假媒体进程的入库 module，避免工作台流程依赖真实 ffprobe。</summary>
    internal LibraryWorkspace(ILibraryWorkspaceUi ui, string ffprobePath, AssetStore assets, Func<LibraryStore, LibraryIntake>? intakeFactory)
    {
        _ui = ui;
        _ffprobePath = ffprobePath ?? "";
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _intakeFactory = intakeFactory;
    }

    public LibraryWorkspace(ILibraryWorkspaceUi ui, string ffprobePath, AssetStore assets) : this(ui, ffprobePath, assets, null)
    {
    }
    public int PageSize { get; set; } = DefaultPageSize;
    public BrowseScope Scope => _scope;
    public LibraryViewModel ViewModel => _vm;
    public AssetStore Assets => _assets;
    private LibraryIntake? Intake => _store == null
        ? null
        : (_intake ??= _intakeFactory != null ? _intakeFactory(_store) : new LibraryIntake(_store, _ffprobePath));

    /// <summary>只挂接存储不加载（UI 启动路径：随后用异步加载避免阻塞界面线程）。</summary>
    public void AttachStore(LibraryStore store)
    {
        _store = store;
        _intake = null;
        _query = new EntryQuery();
        _scope = BrowseScope.All;
        _pageIndex = 0;
    }

    /// <summary>草稿脏时替换或重载草稿前确认；取消返回 false，确认后丢弃未保存修改。</summary>
    public async Task<bool> ConfirmDiscardDraftAsync()
    {
        var draft = _vm.EditDraft;
        if (!draft.IsDirty) return true;
        bool discard = await _ui.ConfirmAsync(
            IsCreatingEntry ? "新建的条目尚未保存，继续将放弃已填写的内容。" : "当前条目元数据有未保存的修改，继续将放弃这些修改。",
            "放弃修改");
        if (!discard) return false;
        draft.Load(IsCreatingEntry ? null : _vm.SelectedEntry);
        return true;
    }

    /// <summary>异步重载：文件状态刷新与查询放到后台线程，结果回到调用上下文写入视图模型。</summary>
    public async Task ReloadAsync(long? selectId = null)
    {
        if (!await ConfirmDiscardDraftAsync()) return;
        await ReloadCoreAsync(selectId);
    }

    private async Task ReloadCoreAsync(long? selectId = null)
    {
        if (_store == null) return;
        var store = _store;
        var query = _query;
        int gen = ++_reloadGeneration;
        int pageSize = Math.Max(1, PageSize);
        int requestedPage = Math.Max(0, _pageIndex);
        try
        {
            var (result, page) = await Task.Run(() =>
            {
                store.RefreshFileStatuses();
                var r = store.Search(query, pageSize, requestedPage * pageSize);
                if (r.Entries.Count == 0 && r.TotalCount > 0 && requestedPage > 0)
                {
                    // 当前页因删除/筛选变化已越界：回到最后一页重新取
                    int last = (r.TotalCount - 1) / pageSize;
                    r = store.Search(query, pageSize, last * pageSize);
                    return (r, last);
                }
                return (r, requestedPage);
            });
            ApplyReloadResult(store, gen, query, result, page, selectId);
        }
        catch (Exception ex)
        {
            ReportError("library reload failed: ", "读取媒体库失败：", ex);
        }
    }

    private void ApplyReloadResult(LibraryStore store, int gen, EntryQuery query, SearchResult result, int pageIndex, long? selectId)
    {
        // 存储已切换或已有更新的重载请求时丢弃过期结果
        if (gen != _reloadGeneration || !ReferenceEquals(store, _store)) return;
        _pageIndex = pageIndex;
        _vm.LoadPage(result.Entries, selectId, result.TotalCount, pageIndex, Math.Max(1, PageSize));
        (_vm.CountText, _vm.EmptyHintText) = (
            FormatCount(result),
            query.IsEmpty ? "媒体库为空。点击「入库视频…」选择本地视频，或点击「新建条目」只录入元数据；把视频拖入播放器窗口也可自动入库。" : "没有匹配的条目。调整筛选条件或点击「重置」。");
    }

    private static string FormatCount(SearchResult r) => $"匹配 {r.TotalCount} 条 · 在线 {r.OnlineCount} · 丢失 {r.MissingCount} · 待关联 {r.PendingCount}";
    private void ReportError(string logPrefix, string statusPrefix, Exception ex)
    {
        DiagLog.Write(logPrefix + ex);
        _vm.StatusText = statusPrefix + ex.Message;
    }
    private void FailActivity(string logPrefix, string statusPrefix, Exception ex)
    {
        (_vm.IsBusy, _vm.HasActivity) = (false, false);
        ReportError(logPrefix, statusPrefix, ex);
    }

    public async Task<bool> ApplyFilterAsync()
    {
        if (!await ConfirmDiscardDraftAsync()) return false;
        if (!TryApplyFilter()) return false;
        await ReloadCoreAsync();
        ReportFilterApplied();
        return true;
    }
    private bool TryApplyFilter()
    {
        if (!_vm.TryBuildQuery(out var built, out var error))
        {
            _vm.StatusText = "筛选条件错误：" + error;
            return false;
        }
        _scope.ApplyTo(built);
        _query = built;
        _pageIndex = 0;
        _vm.DetailMessage = "";
        return true;
    }
    private void ReportFilterApplied() => _vm.StatusText = _query.IsEmpty ? "已显示全部条目" : "已应用筛选条件";
    public async Task ResetFilterAsync()
    {
        if (!await ConfirmDiscardDraftAsync()) return;
        // 「重置」只清筛选表单，保留当前字段范围（清除范围走范围条的「清除范围」或「全部条目」）
        ResetFilterState(true, resetScope: false);
        await ReloadCoreAsync();
        _vm.StatusText = "已重置筛选";
    }
    private void ResetFilterState(bool clearDetail, bool resetScope = true)
    {
        _vm.ResetFilters();
        if (resetScope) _scope = BrowseScope.All;
        _query = new EntryQuery();
        _scope.ApplyTo(_query);
        _pageIndex = 0;
        if (clearDetail) _vm.DetailMessage = "";
    }

    /// <summary>字段跳转：清空筛选表单，按给定范围（类别/系列/出版商/人员/评分/状态/编码等）加载第 1 页。</summary>
    public async Task ApplyScopeAsync(BrowseScope scope)
    {
        if (_store == null) return;
        ResetFilterState(true);
        _scope = scope ?? BrowseScope.All;
        _query = new EntryQuery();
        _scope.ApplyTo(_query);
        _pageIndex = 0;
        await ReloadCoreAsync();
        _vm.StatusText = _scope.IsAll ? "已显示全部条目" : "已按范围筛选：" + _scope.Label;
    }

    /// <summary>主页搜索：清空筛选与范围，按关键词显示第 1 页结果。</summary>
    public async Task<bool> SearchAllAsync(string keyword)
    {
        if (_store == null || !await ConfirmDiscardDraftAsync()) return false;
        ResetFilterState(true);
        _vm.FilterKeyword = (keyword ?? "").Trim();
        if (!TryApplyFilter()) return false;
        await ReloadCoreAsync();
        ReportFilterApplied();
        return true;
    }

    /// <summary>翻页：整页替换为指定页（0 起），越界钳制。</summary>
    public async Task GoToPageAsync(int pageIndex)
    {
        if (_store == null || !await ConfirmDiscardDraftAsync()) return;
        int maxPage = Math.Max(0, _vm.PageCount - 1);
        _pageIndex = Math.Clamp(pageIndex, 0, maxPage);
        await ReloadCoreAsync();
    }

    /// <summary>切换每页条数（只接受 25 / 50 / 100）：重置到第 1 页并重新加载。</summary>
    public async Task SetPageSizeAsync(int pageSize)
    {
        if (_store == null || !await ConfirmDiscardDraftAsync()) return;
        int normalized = Array.IndexOf(PageSizeOptions, pageSize) >= 0 ? pageSize : DefaultPageSize;
        if (PageSize == normalized) return;
        PageSize = normalized;
        _pageIndex = 0;
        await ReloadCoreAsync();
    }

    public async Task LoadMoreAsync()
    {
        var store = _store;
        if (store == null || !_vm.HasMore) return;
        var query = _query;
        int already = _vm.Entries.Count, gen = _reloadGeneration;
        try
        {
            ApplyLoadMoreResult(store, gen, already, await Task.Run(() => store.Search(query, PageSize, already)));
        }
        catch (Exception ex)
        {
            ReportLoadMoreFailure(ex);
        }
    }

    private void ApplyLoadMoreResult(LibraryStore store, int gen, int already, SearchResult result)
    {
        if (gen != _reloadGeneration || !ReferenceEquals(store, _store)) return;
        _vm.AppendEntries(result.Entries, already + result.Entries.Count < result.TotalCount);
        _vm.CountText = FormatCount(result);
    }

    private void ReportLoadMoreFailure(Exception ex)
    {
        DiagLog.Write("library load more failed: " + ex.Message);
        _vm.StatusText = "加载更多失败：" + ex.Message;
    }
    private void BeginActivity(string status, string activityText)
        => (_vm.IsBusy, _vm.StatusText, _vm.HasActivity, _vm.ActivityProgress, _vm.ActivityText) =
            (true, status, true, 0, activityText);
    public async Task ReloadAllAsync(long? selectId = null)
    {
        if (!await ConfirmDiscardDraftAsync()) return;
        ResetFilterState(false);
        await ReloadCoreAsync(selectId);
    }
    public async Task RefreshFromStoreAsync()
    {
        if (_store == null) return;
        if (!await ConfirmDiscardDraftAsync()) return;
        await ReloadCoreAsync(_vm.SelectedEntry?.Id);
    }

    /// <summary>类别目录的搜索名（规范名称 + 别名），供界面输入自动补全；未挂接存储时返回空列表。</summary>
    public Task<List<string>> GetCategoryNamesWithAliasesAsync()
    {
        if (_store == null) return Task.FromResult(new List<string>());
        return Task.Run(() => _store.GetAllCategoryNamesWithAliases());
    }

    /// <summary>媒体库是否已挂接存储；界面据此判断可否刷新。</summary>
    public bool HasStore => _store != null;

    public void SetStatus(string text) => _vm.StatusText = text;
    public void SetDetailMessage(string text) => _vm.DetailMessage = text;

    public async Task<BackupExportResult?> ExportBackupAsync()
    {
        if (_store == null) return null;
        try
        {
            string? path = await _ui.PickBackupExportPathAsync();
            if (string.IsNullOrWhiteSpace(path)) return null;
            var store = _store;
            BeginActivity("正在导出备份…", $"正在导出 {store.GetStats().TotalEntries} 条条目（生成中）");
            var res = await new BackupModule(store, _assets).ExportBackupAsync(path!);
            (_vm.ActivityProgress, _vm.ActivityText, _vm.HasActivity, _vm.IsBusy) = (1, "导出完成", false, false);
            _vm.StatusText = $"备份导出成功：{res.EntryCount} 条条目，{MediaProbe.FormatSize(res.SizeBytes)} → {res.FilePath}";
            DiagLog.Write($"backup export: {res.FilePath} entries={res.EntryCount} size={res.SizeBytes}");
            return res;
        }
        catch (Exception ex)
        {
            FailActivity("backup export failed: ", "备份导出失败：", ex);
            return null;
        }
    }

    public async Task<ImportOutcome> ImportBackupAsync(ImportMode mode)
    {
        if (_store == null) return new ImportOutcome { Message = "媒体库未初始化" };
        if (!await ConfirmDiscardDraftAsync()) return new ImportOutcome { Message = "已取消导入备份" };
        var store = _store;
        try
        {
            if (mode == ImportMode.Replace)
            {
                long current = store.GetStats().TotalEntries;
                if (!await _ui.ConfirmAsync($"清空重建媒体库将删除当前 {current} 条条目、人员与类别，再导入备份包；原片视频文件不会被删除。确定继续？", "清空并导入"))
                    return new ImportOutcome { Message = "已取消重建导入" };
            }
            string? path = await _ui.PickBackupImportPathAsync();
            if (string.IsNullOrWhiteSpace(path)) return new ImportOutcome { Message = "未选择备份包" };
            BeginActivity($"正在导入备份：{Path.GetFileName(path)}…", "正在导入备份（解析中）");
            var outcome = await new BackupModule(store, _assets).ImportRebuildAsync(path!, mode, chooseRelocateDirectory: async summary =>
            {
                _vm.StatusText = BackupModule.DescribeImport(mode, summary)
                    + $"；有 {summary.MissingCreatedIds.Count} 条新导入原片缺失，请选择目标目录扫描重绑定…";
                return await _ui.PickFolderAsync("选择目标媒体目录（按内容指纹重新绑定缺失原片）");
            });
            (_vm.IsBusy, _vm.ActivityProgress, _vm.ActivityText) = (false, 1, "导入完成");
            if (!outcome.Completed)
            {
                _vm.StatusText = "备份导入失败：" + outcome.Message;
                return outcome;
            }
            var summary = outcome.Summary!;
            var hit = outcome.Relocation?.Relocated.FirstOrDefault();
            long? selectId = hit?.EntryId
                ?? (summary.CreatedIds.Count > 0 ? summary.CreatedIds[0] : summary.MergedIds.Count > 0 ? summary.MergedIds[0] : null);
            await ReloadAllAsync(selectId);
            (_vm.DetailMessage, _vm.StatusText) = (hit != null ? $"已重定位：{hit.OldPath} → {hit.NewPath}" : "", outcome.Message);
            return outcome;
        }
        catch (Exception ex)
        {
            FailActivity("backup import failed: ", "备份导入失败：", ex);
            return new ImportOutcome { Message = ex.Message };
        }
    }

    public async Task<RelocationResult> RelocateHistoryAsync()
    {
        if (_store == null || !await ConfirmDiscardDraftAsync()) return new RelocationResult();
        return await RunRelocationAsync(null, null, "历史媒体目录");
    }

    public async Task<RelocationResult?> PickAndRelocateDirectoryAsync()
    {
        if (_store == null) return null;
        try
        {
            if (!await ConfirmDiscardDraftAsync()) return null;
            string? dir = await _ui.PickFolderAsync("选择要扫描重定位的目录");
            if (string.IsNullOrWhiteSpace(dir)) return null;
            IReadOnlyCollection<long>? only = _vm.SelectedEntry is { IsOnline: false } sel ? [sel.Id] : null;
            return await RunRelocationAsync([dir!], only, "指定目录");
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
        BeginActivity($"正在重定位（{label}）…", "正在重定位 0%");
        var progress = new Progress<RelocationProgress>(p =>
        {
            if (_vm.IsBusy)
            {
                (_vm.ActivityText, _vm.StatusText) = (
                    $"扫描 {p.ScannedFiles} 个文件 · 大小候选 {p.SizeCandidates} · 已重定位 {p.Relocated} 条",
                    $"正在扫描 {p.CurrentDirectory}：已扫描 {p.ScannedFiles} 个文件，大小候选 {p.SizeCandidates}，已重定位 {p.Relocated} 条");
            }
        });
        RelocationResult result;
        try
        {
            result = await Task.Run(() => store.RelocateMissing(dirs, only, progress));
        }
        catch (Exception ex)
        {
            DiagLog.Write("relocate failed: " + ex);
            (_vm.IsBusy, _vm.HasActivity, _vm.StatusText) = (false, false, "重定位失败：" + ex.Message);
            return new RelocationResult();
        }
        (_vm.IsBusy, _vm.ActivityProgress, _vm.ActivityText, _vm.HasActivity) = (false, 1, "重定位完成", false);
        long? selectId = _vm.SelectedEntry?.Id;
        var hit = result.Relocated.FirstOrDefault(r => r.EntryId == selectId) ?? result.Relocated.FirstOrDefault();
        if (hit != null) selectId = hit.EntryId;
        await ReloadCoreAsync(selectId);
        var msg = $"重定位完成（{label}）：扫描 {result.ScannedFiles} 个文件，大小候选 {result.SizeCandidates}，"
            + $"重定位 {result.Relocated.Count} 条，仍丢失 {result.MissingRemaining} 条，耗时 {result.ElapsedMs} ms";
        if (result.Errors.Count > 0) msg += "；" + string.Join("；", result.Errors.Take(3));
        (_vm.StatusText, _vm.DetailMessage) = (
            msg,
            hit != null ? $"已重定位：{hit.OldPath} → {hit.NewPath}"
                : only != null ? "未找到匹配的内容指纹：" + (dirs is { Length: > 0 } ? dirs[0] : "历史媒体目录")
                : "");
        return result;
    }

    public async Task<List<IngestResult>> IngestFilesAsync(IEnumerable<string> paths)
    {
        var results = new List<IngestResult>();
        var intake = Intake;
        if (intake == null) return results;
        if (!await ConfirmDiscardDraftAsync()) return results;
        _vm.IsBusy = true;
        var inputList = paths.ToList();
        try
        {
            BeginActivity("正在入库：并行探测文件…", $"正在入库 {inputList.Count} 个文件 0%");
            var outcome = await intake.IngestAsync(inputList);
            (_vm.ActivityProgress, _vm.ActivityText) = (1, $"入库处理完成 {inputList.Count}/{inputList.Count}");
            results = outcome.ToIngestResults();
            foreach (var r in results) DiagLog.Write($"ingest {(r.Created ? "created" : "existing")}: id={r.EntryId} path={r.Entry.FilePath}");
            await ReloadCoreAsync(results.Count > 0 ? results[^1].EntryId : null);
            var errors = outcome.Errors;
            _vm.StatusText = $"入库完成：新建 {outcome.CreatedCount} 条，已存在 {outcome.ExistingCount} 条"
                + (errors.Count > 0 ? "；" + string.Join("；", errors) : "");
        }
        catch (Exception ex)
        {
            DiagLog.Write("ingest batch failed: " + ex);
            await ReloadCoreAsync(null);
            _vm.StatusText = "入库完成：新建 0 条，已存在 0 条；" + ex.Message;
        }
        finally
        {
            (_vm.HasActivity, _vm.IsBusy) = (false, false);
        }
        return results;
    }

    public async Task<List<IngestResult>> PickAndIngestAsync()
    {
        if (_store == null) return [];
        try
        {
            if (!await ConfirmDiscardDraftAsync()) return [];
            IReadOnlyList<string> paths = await _ui.PickIngestFilesAsync();
            return paths.Count > 0 ? await IngestFilesAsync(paths) : [];
        }
        catch (Exception ex)
        {
            _vm.StatusText = "入库失败：" + ex.Message;
            return [];
        }
    }

    /// <summary>是否处于「新建条目」页面态：草稿表示尚未创建的新条目，取消或离开即丢弃。</summary>
    public bool IsCreatingEntry { get; private set; }

    /// <summary>进入新建条目态：清空草稿（与详情页共用同一份表单），由导航模块切到新建页。</summary>
    public void BeginCreateEntry()
    {
        IsCreatingEntry = true;
        _vm.DetailMessage = "";
        _vm.EditDraft.Load(null);
    }

    /// <summary>离开新建条目态（保存成功或取消）：草稿回到当前条目，避免空白草稿串到详情页。</summary>
    public void EndCreateEntry()
    {
        if (!IsCreatingEntry) return;
        IsCreatingEntry = false;
        _vm.EditDraft.Load(_vm.SelectedEntry);
    }

    /// <summary>按新建页草稿创建条目（单事务落库），成功后选中新条目并返回 true。</summary>
    public async Task<bool> CreateManualEntryAsync()
    {
        var store = _store;
        if (store == null || !IsCreatingEntry) return false;
        if (!TryReadEditMetadata(out EntryMetadata meta, out string error))
        {
            _vm.DetailMessage = error;
            return false;
        }
        try
        {
            var entry = await Task.Run(() => store.CreateManual(meta));
            IsCreatingEntry = false;
            await ReloadCoreAsync(entry.Id);
            _vm.StatusText = $"已新建条目：{entry.TitleDisplay}（待关联原片）";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "新建条目失败：" + ex.Message;
            return false;
        }
    }

    public async Task<bool> LinkSelectedFileAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var entry = _vm.SelectedEntry;
        try
        {
            if (!await ConfirmDiscardDraftAsync()) return false;
            string? path = await _ui.PickLinkFileAsync();
            if (string.IsNullOrWhiteSpace(path)) return false;
            var intake = Intake;
            if (intake == null) return false;
            (_vm.IsBusy, _vm.StatusText) = (true, "正在关联原片并回填技术参数…");
            var result = await intake.AttachAsync(entry.Id, path!);
            _vm.IsBusy = false;
            if (result.Error.Length > 0)
            {
                (_vm.DetailMessage, _vm.StatusText) = (result.Error, result.Error);
                return false;
            }
            _vm.DetailMessage = "";
            await ReloadCoreAsync(entry.Id);
            _vm.StatusText = $"已关联原片：{Path.GetFileName(result.Path)}";
            return true;
        }
        catch (Exception ex)
        {
            string message = "关联原片失败：" + ex.Message;
            (_vm.IsBusy, _vm.DetailMessage, _vm.StatusText) = (false, message, message);
            return false;
        }
    }

    private bool TryReadEditMetadata(out EntryMetadata meta, out string error)
    {
        if (_vm.EditDraft.TryBuildMetadata(out meta, out MetadataFieldError? fieldError))
        {
            error = "";
            return true;
        }
        error = fieldError?.Message ?? "元数据校验失败";
        return false;
    }

    public async Task<bool> SaveSelectedMetadataAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var store = _store;
        var entry = _vm.SelectedEntry;
        if (!TryReadEditMetadata(out var meta, out string error))
        {
            _vm.DetailMessage = error;
            return false;
        }
        try
        {
            await Task.Run(() => store.UpdateMetadata(entry.Id, meta));
            _vm.DetailMessage = "";
            await ReloadCoreAsync(entry.Id);
            var refreshed = await Task.Run(() => store.GetById(entry.Id));
            if (refreshed != null) _vm.RefreshDetailFromStore(refreshed);
            _vm.StatusText = $"已保存条目元数据：{_vm.SelectedEntry?.TitleDisplay ?? entry.Title}";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            return false;
        }
    }

    /// <summary>图片增删后刷新选中条目的图片与只读详情，保留编辑中的元数据草稿。</summary>
    public async Task RefreshSelectedImagesAsync(long entryId)
    {
        var store = _store;
        if (store == null) return;
        var refreshed = await Task.Run(() => store.GetById(entryId));
        if (refreshed != null && _vm.SelectedEntry?.Id == entryId)
            _vm.RefreshSelectedEntryKeepDraft(refreshed);
    }

    // ---------------------------------------------------------------- 页面/实体/图片异步操作（UI 线程安全）

    public Task<HomeSummary?> LoadHomeSummaryAsync(int activityLimit = 20, int recentLimit = 8)
    {
        var store = _store;
        return store == null
            ? Task.FromResult<HomeSummary?>(null)
            : Task.Run<HomeSummary?>(() => store.GetHomeSummary(recentLimit));
    }

    public Task<LibraryEntry?> LoadEntryAsync(long id)
    {
        var store = _store;
        return store == null ? Task.FromResult<LibraryEntry?>(null) : Task.Run(() => store.GetById(id));
    }

    public Task<PersonDetail?> LoadPersonDetailAsync(long id, int worksLimit = 500)
    {
        var store = _store;
        return store == null ? Task.FromResult<PersonDetail?>(null) : Task.Run(() => store.GetPersonDetail(id, worksLimit));
    }

    public Task<NamedEntityDetail?> LoadNamedEntityDetailAsync(string kind, long id, int worksLimit = 500)
    {
        var store = _store;
        return store == null ? Task.FromResult<NamedEntityDetail?>(null) : Task.Run(() => store.GetNamedEntityDetail(kind, id, worksLimit));
    }

    public Task<PersonRecord?> LoadPersonAsync(long id)
    {
        var store = _store;
        return store == null ? Task.FromResult<PersonRecord?>(null) : Task.Run(() => store.GetPerson(id));
    }

    public async Task<bool> UpdatePersonAsync(long id, PersonUpdateInput input)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.UpdatePerson(id, input));
            _vm.DetailMessage = "";
            _vm.StatusText = $"已保存人员资料：{input.Name}";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "保存人员资料失败：" + ex.Message;
            return false;
        }
    }

    public async Task<bool> UpdateNamedEntityAsync(string kind, long id, string name, string description)
        => await UpdateNamedEntityAsync(kind, id, name, description, []);

    public async Task<bool> UpdateNamedEntityAsync(string kind, long id, string name, string description, IReadOnlyList<string> aliases)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.UpdateNamedEntity(kind, id, name, description, aliases));
            _vm.DetailMessage = "";
            _vm.StatusText = $"已保存：{name}";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "保存失败：" + ex.Message;
            return false;
        }
    }

    public async Task<string?> AddEntryImageAsync(long entryId, string path)
    {
        var store = _store;
        if (store == null) return null;
        try
        {
            string asset = await Task.Run(() => store.AddEntryImage(entryId, path));
            _vm.DetailMessage = "";
            _vm.StatusText = "已添加条目预览图";
            return asset;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "添加预览图失败：" + ex.Message;
            return null;
        }
    }

    public async Task<bool> RemoveEntryImageAsync(long entryId, string asset)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.RemoveEntryImage(entryId, asset));
            _vm.StatusText = "已移除条目预览图";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            return false;
        }
    }

    public async Task<bool> SetPersonAvatarAsync(long personId, string path)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.SetPersonAvatar(personId, path));
            _vm.DetailMessage = "";
            _vm.StatusText = "已更新人员头像";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "设置头像失败：" + ex.Message;
            return false;
        }
    }

    public async Task<bool> AddPersonPhotoAsync(long personId, string path)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.AddPersonPhoto(personId, path));
            _vm.DetailMessage = "";
            _vm.StatusText = "已添加人员图片";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            _vm.StatusText = "添加人员图片失败：" + ex.Message;
            return false;
        }
    }

    public async Task<bool> RemovePersonImageAsync(long personId, string asset, bool avatar)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.RemovePersonImage(personId, asset, avatar));
            _vm.StatusText = avatar ? "已移除人员头像" : "已移除人员图片";
            return true;
        }
        catch (Exception ex)
        {
            _vm.DetailMessage = ex.Message;
            return false;
        }
    }

    public async Task<bool> RecordWatchAsync(long entryId)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.RecordWatch(entryId));
            return true;
        }
        catch (Exception ex)
        {
            DiagLog.Write("record watch failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>记录观看位置（秒）：原片暂停/切回媒体库/关闭时回写，详情页显示续播进度。</summary>
    public async Task<bool> RecordWatchProgressAsync(long entryId, double seconds)
    {
        var store = _store;
        if (store == null) return false;
        try
        {
            await Task.Run(() => store.RecordWatchProgress(entryId, seconds));
            return true;
        }
        catch (Exception ex)
        {
            DiagLog.Write("record watch progress failed: " + ex.Message);
            return false;
        }
    }

    public async Task<bool> ReprobeSelectedAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        var intake = Intake!;
        var entry = _vm.SelectedEntry;
        if (!await ConfirmDiscardDraftAsync()) return false;
        _vm.StatusText = "正在重新探测：" + Path.GetFileName(entry.FilePath);
        var res = await intake.ReprobeAsync(entry.Id, entry.FilePath);
        if (res.Error.Length > 0)
        {
            _vm.DetailMessage = res.Error;
            return false;
        }
        _vm.DetailMessage = "";
        await ReloadCoreAsync(entry.Id);
        _vm.StatusText = "已重新探测并回填技术参数：" + Path.GetFileName(entry.FilePath);
        return true;
    }

    public async Task<bool> RequestDeleteSelectedAsync()
    {
        var entry = _vm.SelectedEntry;
        if (entry == null || _store == null) return false;
        bool confirmed = await _ui.ConfirmAsync($"确定删除条目「{entry.TitleDisplay}」？只删除媒体库记录，不会删除原片文件。", "删除");
        if (!confirmed) return false;
        if (!await ConfirmDiscardDraftAsync()) return false;
        return await DeleteSelectedCoreAsync();
    }

    private async Task<bool> DeleteSelectedCoreAsync()
    {
        if (_store == null || _vm.SelectedEntry == null) return false;
        if (!await ConfirmDiscardDraftAsync()) return false;
        var store = _store;
        var entry = _vm.SelectedEntry;
        try
        {
            await Task.Run(() => store.Delete(entry.Id));
            _vm.DetailMessage = "";
            await ReloadCoreAsync(null);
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
