using ClipVault.Library;

namespace ClipVault.ViewModels;

/// <summary>媒体库页面种类。</summary>
public enum LibraryPage
{
    Home,
    Browse,
    EntryDetail,
    /// <summary>新建条目页：与详情页共用元数据表单，保存即创建。</summary>
    EntryCreate,
    Person,
    NamedEntity,
}

/// <summary>导航目标：页面 + 目标 id + 实体种类（类别/系列/出版商）+ 可选的字段范围（仅 Browse 页）。</summary>
public sealed record LibraryNavTarget(LibraryPage Page, long Id = 0, string EntityKind = "", BrowseScope? Scope = null)
{
    public static readonly LibraryNavTarget Home = new(LibraryPage.Home);
    public static readonly LibraryNavTarget Browse = new(LibraryPage.Browse);
    public static LibraryNavTarget Entry(long id) => new(LibraryPage.EntryDetail, id);
    public static readonly LibraryNavTarget Create = new(LibraryPage.EntryCreate);
    public static LibraryNavTarget Person(long id) => new(LibraryPage.Person, id);
    public static LibraryNavTarget Entity(string kind, long id) => new(LibraryPage.NamedEntity, id, kind);
    public static LibraryNavTarget Scoped(BrowseScope scope) => new(LibraryPage.Browse, Scope: scope);
}

/// <summary>面包屑项：Label 为显示文案，Target 为可跳转目标（省略项为 null），IsCurrent 为当前页。</summary>
public sealed record LibraryBreadcrumb(string Label, LibraryNavTarget? Target, bool IsCurrent)
{
    public override string ToString() => Label;
}

/// <summary>
/// 导航快照：视图按它渲染页面可见性、标题、面包屑、编辑态与各页内容。
/// module 只负责状态与数据，视图负责控件渲染。
/// </summary>
public sealed class LibraryNavigationSnapshot
{
    public LibraryPage Page { get; init; } = LibraryPage.Home;
    public string Title { get; init; } = "";
    public bool CanGoBack { get; init; }
    public bool IsEditing { get; init; }
    /// <summary>当前页是新建条目页：表单表示尚未创建的新条目，保存即创建。</summary>
    public bool IsCreating { get; init; }
    public long CurrentEntryId { get; init; }
    public long CurrentPersonId { get; init; }
    public long CurrentEntityId { get; init; }
    public string CurrentEntityKind { get; init; } = "";
    public BrowseScope Scope { get; init; } = BrowseScope.All;
    public IReadOnlyList<LibraryBreadcrumb> Breadcrumbs { get; init; } = [];
    public LibraryEntry? Entry { get; init; }
    public HomeSummary? Home { get; init; }
    public PersonDetail? Person { get; init; }
    public NamedEntityDetail? Entity { get; init; }
}

/// <summary>
/// 媒体库导航 module：拥有页面状态机、目标 id、历史栈、面包屑、各页数据加载与编辑态转换。
/// 视图通过 <see cref="Changed"/> 订阅快照渲染；确认类交互复用工作台的 UI 接缝。
/// </summary>
public sealed class LibraryNavigator
{
    /// <summary>历史栈上限：超出丢弃最旧记录。</summary>
    public const int MaxHistory = 50;

    /// <summary>面包屑最多显示级数：超出用省略项折叠中间层级。</summary>
    public const int MaxBreadcrumbs = 8;

    private sealed record HistoryEntry(LibraryNavTarget Target, string Label);

    private readonly LibraryWorkspace _workspace;
    private readonly List<HistoryEntry> _history = new();
    private LibraryNavTarget _current = LibraryNavTarget.Home;
    private string _currentLabel = "媒体库主页";
    private bool _editing;
    private HomeSummary? _home;
    private PersonDetail? _person;
    private NamedEntityDetail? _entity;
    private LibraryNavigationSnapshot _snapshot = new();

    public LibraryNavigator(LibraryWorkspace workspace)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
    }

    /// <summary>快照变化：视图按新快照重新渲染。</summary>
    public event Action<LibraryNavigationSnapshot>? Changed;

    public LibraryNavigationSnapshot Snapshot => _snapshot;

    public LibraryWorkspace Workspace => _workspace;

    public LibraryPage CurrentPage => _current.Page;

    public static string EntityLabel(string kind) => kind switch
    {
        LibraryStore.EntitySeries => "系列",
        LibraryStore.EntityPublisher => "出版商",
        _ => "类别",
    };

    // ---------------------------------------------------------------- 导航

    /// <summary>导航到目标页面：草稿脏时先确认；record=false 表示不压历史。</summary>
    public async Task GoAsync(LibraryNavTarget target, bool record = true)
    {
        if (!await _workspace.ConfirmDiscardDraftAsync()) return;
        if (record && _current.Page != LibraryPage.Home)
            PushHistory(new HistoryEntry(_current, _currentLabel));
        await ShowAsync(target);
    }

    /// <summary>按目标切换页面并加载该页数据（不记录历史）。</summary>
    public async Task ShowAsync(LibraryNavTarget target)
    {
        if (target.Page != LibraryPage.EntryCreate)
            _workspace.EndCreateEntry();
        switch (target.Page)
        {
            case LibraryPage.Home:
                _current = LibraryNavTarget.Home;
                _editing = false;
                _currentLabel = "媒体库主页";
                await LoadHomeAsync();
                break;
            case LibraryPage.Browse:
                {
                    _current = target;
                    _editing = false;
                    BrowseScope scope = target.Scope is { IsAll: false } s ? s : BrowseScope.All;
                    _currentLabel = scope.Label;
                    await _workspace.ApplyScopeAsync(scope);
                    Publish();
                    break;
                }
            case LibraryPage.EntryDetail:
                await LoadEntryAsync(target.Id);
                break;
            case LibraryPage.Person:
                await LoadPersonAsync(target.Id);
                break;
            case LibraryPage.NamedEntity:
                await LoadEntityAsync(target.EntityKind, target.Id);
                break;
            case LibraryPage.EntryCreate:
                _current = target;
                _editing = true;
                _currentLabel = "新建条目";
                _workspace.BeginCreateEntry();
                Publish();
                break;
        }
    }

    private void PushHistory(HistoryEntry entry)
    {
        _history.Add(entry);
        if (_history.Count > MaxHistory)
            _history.RemoveRange(0, _history.Count - MaxHistory);
    }

    /// <summary>回到主页：清空历史栈。</summary>
    public async Task HomeAsync()
    {
        if (!await _workspace.ConfirmDiscardDraftAsync()) return;
        _history.Clear();
        await ShowAsync(LibraryNavTarget.Home);
    }

    /// <summary>进入全部条目页：清空历史栈并重置筛选与范围。</summary>
    public async Task BrowseAsync()
    {
        if (!await _workspace.ConfirmDiscardDraftAsync()) return;
        _history.Clear();
        _current = LibraryNavTarget.Browse;
        _editing = false;
        _currentLabel = "全部条目";
        await _workspace.ApplyScopeAsync(BrowseScope.All);
        Publish();
    }

    /// <summary>返回：历史栈非空时弹栈，否则回主页。</summary>
    public async Task BackAsync()
    {
        if (!await _workspace.ConfirmDiscardDraftAsync()) return;
        if (_history.Count > 0)
        {
            var entry = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            await ShowAsync(entry.Target);
            return;
        }
        await ShowAsync(LibraryNavTarget.Home);
    }

    /// <summary>面包屑跳转：截断到目标层级并显示该页；省略项（null 目标）忽略。</summary>
    public async Task GoToBreadcrumbAsync(LibraryNavTarget target)
    {
        if (target == _current) return;
        if (!await _workspace.ConfirmDiscardDraftAsync()) return;
        if (target.Page == LibraryPage.Home)
        {
            _history.Clear();
            await ShowAsync(LibraryNavTarget.Home);
            return;
        }
        int index = -1;
        for (int i = _history.Count - 1; i >= 0; i--)
        {
            if (_history[i].Target == target)
            {
                index = i;
                break;
            }
        }
        if (index < 0) return;
        _history.RemoveRange(index, _history.Count - index);
        await ShowAsync(target);
    }

    /// <summary>主页搜索：跳到全部条目页并套用关键词（清空范围与历史）。</summary>
    public async Task SearchAsync(string keyword)
    {
        if (!await _workspace.ConfirmDiscardDraftAsync()) return;
        _history.Clear();
        _current = LibraryNavTarget.Browse;
        _editing = false;
        _currentLabel = "全部条目";
        await _workspace.SearchAllAsync(keyword);
        Publish();
    }

    /// <summary>刷新当前页数据（切换到媒体库视图、增删图片后）。</summary>
    public async Task RefreshCurrentAsync()
    {
        switch (_current.Page)
        {
            case LibraryPage.Home:
                await LoadHomeAsync();
                break;
            case LibraryPage.EntryDetail:
                await ReloadEntryAsync();
                break;
            case LibraryPage.Person:
                await ReloadPersonAsync();
                break;
            case LibraryPage.NamedEntity:
                await ReloadEntityAsync();
                break;
            case LibraryPage.EntryCreate:
                Publish();
                break;
        }
    }

    // ---------------------------------------------------------------- 各页加载

    private async Task LoadHomeAsync()
    {
        _home = await _workspace.LoadHomeSummaryAsync();
        Publish();
    }

    private async Task LoadEntryAsync(long id)
    {
        var entry = await _workspace.LoadEntryAsync(id);
        if (entry == null)
        {
            _workspace.SetDetailMessage("条目不存在或已被删除");
            return;
        }
        _current = LibraryNavTarget.Entry(entry.Id);
        _editing = false;
        _currentLabel = EntryCrumbLabel(entry);
        _workspace.ViewModel.SelectedEntry = entry;
        Publish();
    }

    private async Task LoadPersonAsync(long id)
    {
        var detail = await _workspace.LoadPersonDetailAsync(id);
        if (detail == null)
        {
            _workspace.SetDetailMessage("人员不存在或已被删除");
            return;
        }
        _current = LibraryNavTarget.Person(id);
        _person = detail;
        _editing = false;
        _currentLabel = "人员：" + detail.Person.Name;
        Publish();
    }

    private async Task LoadEntityAsync(string kind, long id)
    {
        var detail = await _workspace.LoadNamedEntityDetailAsync(kind, id);
        if (detail == null)
        {
            _workspace.SetDetailMessage("分类实体不存在或已被删除");
            return;
        }
        _current = LibraryNavTarget.Entity(kind, id);
        _entity = detail;
        _editing = false;
        _currentLabel = EntityCrumbLabel(kind, detail.Name);
        Publish();
    }

    private async Task ReloadEntryAsync()
    {
        var entry = await _workspace.LoadEntryAsync(_current.Id);
        if (entry == null) return;
        _currentLabel = EntryCrumbLabel(entry);
        _workspace.ViewModel.SelectedEntry = entry;
        Publish();
    }

    private async Task ReloadPersonAsync()
    {
        var detail = await _workspace.LoadPersonDetailAsync(_current.Id);
        if (detail == null) return;
        _person = detail;
        _currentLabel = "人员：" + detail.Person.Name;
        Publish();
    }

    private async Task ReloadEntityAsync()
    {
        var detail = await _workspace.LoadNamedEntityDetailAsync(_current.EntityKind, _current.Id);
        if (detail == null) return;
        _entity = detail;
        _currentLabel = EntityCrumbLabel(_current.EntityKind, detail.Name);
        Publish();
    }

    private static string EntityCrumbLabel(string kind, string name) => EntityLabel(kind) + "：" + name + "（资料）";

    private static string EntryCrumbLabel(LibraryEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Code)) return entry.TitleDisplay;
        return entry.Code + " · " + entry.TitleDisplay;
    }

    // ---------------------------------------------------------------- 编辑态

    /// <summary>进入编辑态：条目页先重载草稿，保证看到的是最新条目值。</summary>
    public async Task SetEditingAsync(bool editing)
    {
        if (editing && _current.Page == LibraryPage.EntryDetail)
        {
            var entry = _workspace.ViewModel.SelectedEntry;
            if (entry != null && !_workspace.ViewModel.EditDraft.IsDirty)
                _workspace.ViewModel.RefreshDetailFromStore(entry);
        }
        _editing = editing;
        Publish();
    }

    /// <summary>保存条目元数据：新建页走创建，详情页走保存；成功后进该条目详情查看态。</summary>
    public async Task<bool> SaveEntryMetadataAsync()
    {
        if (_current.Page == LibraryPage.EntryCreate)
        {
            if (!await _workspace.CreateManualEntryAsync()) return false;
            if (_workspace.ViewModel.SelectedEntry?.Id is not long id || id <= 0) return false;
            _editing = false;
            await ShowAsync(LibraryNavTarget.Entry(id));
            return true;
        }
        if (!await _workspace.SaveSelectedMetadataAsync()) return false;
        _editing = false;
        await ReloadEntryAsync();
        return true;
    }

    /// <summary>保存人员资料：成功后退回查看态并重载详情。</summary>
    public async Task<bool> SavePersonAsync(PersonUpdateInput input)
    {
        if (!await _workspace.UpdatePersonAsync(_current.Id, input)) return false;
        _editing = false;
        await ReloadPersonAsync();
        return true;
    }

    /// <summary>保存类别/系列/出版商：成功后退回查看态并重载详情。</summary>
    public async Task<bool> SaveEntityAsync(string name, string description)
        => await SaveEntityAsync(name, description, []);

    public async Task<bool> SaveEntityAsync(string name, string description, IReadOnlyList<string> aliases)
    {
        if (!await _workspace.UpdateNamedEntityAsync(_current.EntityKind, _current.Id, name, description, aliases)) return false;
        _editing = false;
        await ReloadEntityAsync();
        return true;
    }

    /// <summary>取消编辑：新建页放弃草稿并弹栈返回，详情页重载回到查看态。</summary>
    public async Task CancelEditAsync()
    {
        if (_current.Page == LibraryPage.EntryCreate)
        {
            if (!await _workspace.ConfirmDiscardDraftAsync()) return;
            _workspace.EndCreateEntry();
            await BackAsync();
            return;
        }
        _editing = false;
        await RefreshCurrentAsync();
    }

    // ---------------------------------------------------------------- 快照

    private void Publish()
    {
        _snapshot = new LibraryNavigationSnapshot
        {
            Page = _current.Page,
            Title = TitleOf(_current),
            CanGoBack = _history.Count > 0,
            IsEditing = _editing,
            IsCreating = _current.Page == LibraryPage.EntryCreate,
            CurrentEntryId = _current.Page == LibraryPage.EntryDetail ? _current.Id : 0,
            CurrentPersonId = _current.Page == LibraryPage.Person ? _current.Id : 0,
            CurrentEntityId = _current.Page == LibraryPage.NamedEntity ? _current.Id : 0,
            CurrentEntityKind = _current.Page == LibraryPage.NamedEntity ? _current.EntityKind : "",
            Scope = _current.Page == LibraryPage.Browse ? _current.Scope ?? BrowseScope.All : BrowseScope.All,
            Breadcrumbs = BuildBreadcrumbs(),
            Entry = _current.Page == LibraryPage.EntryDetail ? _workspace.ViewModel.SelectedEntry : null,
            Home = _current.Page == LibraryPage.Home ? _home : null,
            Person = _current.Page == LibraryPage.Person ? _person : null,
            Entity = _current.Page == LibraryPage.NamedEntity ? _entity : null,
        };
        Changed?.Invoke(_snapshot);
    }

    private List<LibraryBreadcrumb> BuildBreadcrumbs()
    {
        var trail = new List<(string Label, LibraryNavTarget Target)>
        {
            ("媒体库主页", LibraryNavTarget.Home),
        };
        foreach (var item in _history)
            trail.Add((item.Label, item.Target));
        if (_current.Page != LibraryPage.Home)
            trail.Add((_currentLabel.Length > 0 ? _currentLabel : TitleOf(_current), _current));
        if (trail.Count > MaxBreadcrumbs)
        {
            var collapsed = new List<LibraryBreadcrumb>
            {
                new(trail[0].Label, trail[0].Target, false),
                new("…", null, false),
            };
            int tail = MaxBreadcrumbs - 2;
            for (int i = trail.Count - tail; i < trail.Count; i++)
                collapsed.Add(new LibraryBreadcrumb(trail[i].Label, trail[i].Target, i == trail.Count - 1));
            return collapsed;
        }
        var crumbs = new List<LibraryBreadcrumb>(trail.Count);
        for (int i = 0; i < trail.Count; i++)
            crumbs.Add(new LibraryBreadcrumb(trail[i].Label, trail[i].Target, i == trail.Count - 1));
        return crumbs;
    }

    private static string TitleOf(LibraryNavTarget target) => target.Page switch
    {
        LibraryPage.Home => "媒体库主页",
        LibraryPage.Browse => target.Scope is { IsAll: false } scope ? scope.Label : "全部条目",
        LibraryPage.EntryDetail => "条目详情",
        LibraryPage.EntryCreate => "新建条目",
        LibraryPage.Person => "人员详情",
        LibraryPage.NamedEntity => EntityLabel(target.EntityKind) + "详情",
        _ => "",
    };
}
