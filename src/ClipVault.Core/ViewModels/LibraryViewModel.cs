using System.Collections.ObjectModel;
using System.Globalization;
using ClipVault.Library;

namespace ClipVault.ViewModels;

public sealed record FilterOption(string Key, string Label);

public sealed class LibraryViewModel : ObservableObject
{
    private LibraryEntry? _selectedEntry;
    private string _statusText = "";
    private string _detailMessage = "";
    private string _countText = "";
    private string _emptyHintText = "媒体库为空。点击「入库视频…」选择本地视频，或点击「新建条目」只录入元数据；把视频拖入播放器窗口也可自动入库。";
    private bool _isBusy;
    private bool _hasMore;
    private int _totalCount;
    private int _pageIndex;
    private int _pageSize = 50;

    // 筛选条件
    private string _filterKeyword = "";
    private string _filterCode = "";
    private string _filterActor = "";
    private string _filterDirector = "";
    private string _filterCategory = "";
    private string _filterMinDuration = "";
    private string _filterMaxDuration = "";
    private FilterOption? _selectedResolution;
    private FilterOption? _selectedVideoCodec;
    private FilterOption? _selectedAudioCodec;
    private FilterOption? _selectedFileStatus;
    private FilterOption? _selectedEntryFlag;

    public IReadOnlyList<FilterOption> ResolutionOptions { get; }
    public IReadOnlyList<FilterOption> VideoCodecOptions { get; }
    public IReadOnlyList<FilterOption> AudioCodecOptions { get; }
    public IReadOnlyList<FilterOption> FileStatusOptions { get; }
    public IReadOnlyList<FilterOption> EntryFlagOptions { get; }

    public LibraryViewModel()
    {
        ResolutionOptions = new List<FilterOption>
        {
            new("", "全部"),
            new("4k", "4K（≥3840×2160）"),
            new("1080p", "1080p 及以上"),
            new("720p", "720p 及以上"),
            new("sd", "低于 720p"),
        };
        VideoCodecOptions = new List<FilterOption>
        {
            new("", "全部"),
            new("h264", "H.264"),
            new("hevc", "HEVC"),
            new("av1", "AV1"),
            new("vp9", "VP9"),
            new("mpeg4", "MPEG-4"),
        };
        AudioCodecOptions = new List<FilterOption>
        {
            new("", "全部"),
            new("aac", "AAC"),
            new("ac3", "AC3"),
            new("eac3", "E-AC3"),
            new("flac", "FLAC"),
            new("opus", "Opus"),
            new("mp3", "MP3"),
            new("none", "无音频"),
        };
        FileStatusOptions = new List<FilterOption>
        {
            new("", "全部"),
            new("online", "在线"),
            new("missing", "丢失"),
            new("pending", "待关联"),
        };
        EntryFlagOptions = new List<FilterOption>
        {
            new("", "全部"),
            new("pending", "仅看无原片"),
            new("placeholder", "仅看标题待补全"),
        };
        _selectedResolution = ResolutionOptions[0];
        _selectedVideoCodec = VideoCodecOptions[0];
        _selectedAudioCodec = AudioCodecOptions[0];
        _selectedFileStatus = FileStatusOptions[0];
        _selectedEntryFlag = EntryFlagOptions[0];
    }

    public ObservableCollection<LibraryEntry> Entries { get; } = new();

    public LibraryEntry? SelectedEntry
    {
        get => _selectedEntry;
        set
        {
            if (Set(ref _selectedEntry, value))
            {
                LoadDetailFromSelection();
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(HasNoSelection));
            }
        }
    }

    public bool HasSelection => _selectedEntry != null;
    public bool HasNoSelection => _selectedEntry == null;

    public bool HasMore
    {
        get => _hasMore;
        set => Set(ref _hasMore, value);
    }

    public int TotalCount => _totalCount;
    public int PageIndex => _pageIndex;
    public int PageSize => _pageSize;
    public int PageCount => Math.Max(1, (int)Math.Ceiling(_totalCount / (double)Math.Max(1, _pageSize)));
    public bool HasPrev => _pageIndex > 0;
    public string PageInfoText => $"第 {_pageIndex + 1} / {PageCount} 页 · 共 {_totalCount} 条";

    public EntryMetadataDraft EditDraft { get; } = new();

    public void SetEditField(string key, string? value)
    {
        EditDraft.SetText(key, value);
        ClearDetailOnEdit();
    }

    public void SetEditFlag(string key, bool value)
    {
        EditDraft.SetFlag(key, value);
        ClearDetailOnEdit();
    }

    private void ClearDetailOnEdit()
    {
        if (HasDetailMessage) DetailMessage = "";
    }

    // ---------------------------------------------------------------- 筛选绑定

    public string FilterKeyword { get => _filterKeyword; set => Set(ref _filterKeyword, value); }
    public string FilterCode { get => _filterCode; set => Set(ref _filterCode, value); }
    public string FilterActor { get => _filterActor; set => Set(ref _filterActor, value); }
    public string FilterDirector { get => _filterDirector; set => Set(ref _filterDirector, value); }
    public string FilterCategory { get => _filterCategory; set => Set(ref _filterCategory, value); }
    public string FilterMinDuration { get => _filterMinDuration; set => Set(ref _filterMinDuration, value); }
    public string FilterMaxDuration { get => _filterMaxDuration; set => Set(ref _filterMaxDuration, value); }

    public FilterOption? SelectedResolution { get => _selectedResolution; set => Set(ref _selectedResolution, value); }
    public FilterOption? SelectedVideoCodec { get => _selectedVideoCodec; set => Set(ref _selectedVideoCodec, value); }
    public FilterOption? SelectedAudioCodec { get => _selectedAudioCodec; set => Set(ref _selectedAudioCodec, value); }
    public FilterOption? SelectedFileStatus { get => _selectedFileStatus; set => Set(ref _selectedFileStatus, value); }
    public FilterOption? SelectedEntryFlag { get => _selectedEntryFlag; set => Set(ref _selectedEntryFlag, value); }

    /// <summary>把界面筛选字段转换成查询；时长输入非法时返回 false 并给出错误。</summary>
    public bool TryBuildQuery(out EntryQuery query, out string? error)
    {
        query = new EntryQuery
        {
            Keyword = FilterKeyword ?? "",
            Code = FilterCode ?? "",
            Actor = FilterActor ?? "",
            Director = FilterDirector ?? "",
            Category = FilterCategory ?? "",
            Resolution = SelectedResolution?.Key ?? "",
            VideoCodec = SelectedVideoCodec?.Key ?? "",
            AudioCodec = SelectedAudioCodec?.Key ?? "",
            FileStatus = SelectedFileStatus?.Key ?? "",
            EntryFlag = SelectedEntryFlag?.Key ?? "",
        };
        error = null;

        double? min = null, max = null;
        if (!string.IsNullOrWhiteSpace(FilterMinDuration))
        {
            if (!double.TryParse(FilterMinDuration.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0)
            {
                error = "时长下限需为非负数字（秒）";
                return false;
            }
            min = v;
        }
        if (!string.IsNullOrWhiteSpace(FilterMaxDuration))
        {
            if (!double.TryParse(FilterMaxDuration.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0)
            {
                error = "时长上限需为非负数字（秒）";
                return false;
            }
            max = v;
        }
        if (min != null && max != null && min > max)
        {
            error = "时长下限不能大于上限";
            return false;
        }
        query.MinDuration = min;
        query.MaxDuration = max;
        return true;
    }

    public void ResetFilters()
    {
        FilterKeyword = "";
        FilterCode = "";
        FilterActor = "";
        FilterDirector = "";
        FilterCategory = "";
        FilterMinDuration = "";
        FilterMaxDuration = "";
        SelectedResolution = ResolutionOptions[0];
        SelectedVideoCodec = VideoCodecOptions[0];
        SelectedAudioCodec = AudioCodecOptions[0];
        SelectedFileStatus = FileStatusOptions[0];
        SelectedEntryFlag = EntryFlagOptions[0];
    }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public string DetailMessage
    {
        get => _detailMessage;
        set
        {
            if (Set(ref _detailMessage, value)) OnPropertyChanged(nameof(HasDetailMessage));
        }
    }

    // ---- 长操作进度（入库 / 备份 / 重定位）：determinate 进度条 + 百分比文案 ----
    private bool _hasActivity;
    private double _activityProgress;
    private string _activityText = "";

    public bool HasActivity
    {
        get => _hasActivity;
        set => Set(ref _hasActivity, value);
    }

    public double ActivityProgress
    {
        get => _activityProgress;
        set => Set(ref _activityProgress, Math.Clamp(value, 0, 1));
    }

    public string ActivityText
    {
        get => _activityText;
        set => Set(ref _activityText, value);
    }

    public bool HasDetailMessage => !string.IsNullOrEmpty(_detailMessage);

    public string CountText
    {
        get => _countText;
        set => Set(ref _countText, value);
    }

    public string EmptyHintText
    {
        get => _emptyHintText;
        set => Set(ref _emptyHintText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => Set(ref _isBusy, value);
    }

    /// <summary>整页加载：替换列表并更新分页状态（HasMore 表示是否还有下一页）。</summary>
    public void LoadPage(IEnumerable<LibraryEntry> entries, long? selectId, int totalCount, int pageIndex, int pageSize)
    {
        var list = entries.ToList();
        Entries.Clear();
        foreach (var e in list) Entries.Add(e);
        _pageSize = Math.Max(1, pageSize);
        _totalCount = Math.Max(0, totalCount);
        _pageIndex = Math.Max(0, pageIndex);
        HasMore = (_pageIndex + 1) * _pageSize < _totalCount;
        LibraryEntry? selected = null;
        if (selectId is long id) selected = list.FirstOrDefault(e => e.Id == id);
        selected ??= _selectedEntry != null ? list.FirstOrDefault(e => e.Id == _selectedEntry.Id) : null;
        selected ??= list.FirstOrDefault();
        _selectedEntry = selected;
        OnPropertyChanged(nameof(SelectedEntry));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        RaisePaginationProps();
        LoadDetailFromSelectionInternal();
    }

    private void RaisePaginationProps()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(PageIndex));
        OnPropertyChanged(nameof(PageSize));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(HasPrev));
        OnPropertyChanged(nameof(PageInfoText));
    }

    /// <summary>兼容旧调用的整页/追加混合装载：按当前总条数推断分页状态。</summary>
    public void LoadEntries(IEnumerable<LibraryEntry> entries, long? selectId, bool hasMore = false)
    {
        var list = entries.ToList();
        Entries.Clear();
        foreach (var e in list) Entries.Add(e);
        HasMore = hasMore;
        _totalCount = hasMore ? Math.Max(list.Count + 1, _totalCount) : list.Count;
        _pageIndex = 0;
        LibraryEntry? selected = null;
        if (selectId is long id) selected = list.FirstOrDefault(e => e.Id == id);
        selected ??= _selectedEntry != null ? list.FirstOrDefault(e => e.Id == _selectedEntry.Id) : null;
        selected ??= list.FirstOrDefault();
        _selectedEntry = selected;
        OnPropertyChanged(nameof(SelectedEntry));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        RaisePaginationProps();
        LoadDetailFromSelectionInternal();
    }

    /// <summary>分页追加：保留当前选中项。</summary>
    public void AppendEntries(IEnumerable<LibraryEntry> entries, bool hasMore)
    {
        foreach (var e in entries) Entries.Add(e);
        HasMore = hasMore;
    }

    private void LoadDetailFromSelection()
    {
        DetailMessage = "";
        LoadDetailFromSelectionInternal();
    }

    private void LoadDetailFromSelectionInternal()
    {
        EditDraft.Load(_selectedEntry);
        RaiseDetailReadProps();
        OnPropertyChanged(nameof(EditDraft));
    }

    private void RaiseDetailReadProps()
    {
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(OriginalFileName));
        OnPropertyChanged(nameof(HasOriginalFile));
        OnPropertyChanged(nameof(IsPlaceholderTitle));
        OnPropertyChanged(nameof(StatusTextDetail));
        OnPropertyChanged(nameof(TechnicalSummary));
        OnPropertyChanged(nameof(Fingerprint));
        OnPropertyChanged(nameof(CreatedAtText));
        OnPropertyChanged(nameof(UpdatedAtText));
        OnPropertyChanged(nameof(FileModifiedText));
        OnPropertyChanged(nameof(PeopleSummary));
        OnPropertyChanged(nameof(IsOnline));
    }

    public void RefreshDetailFromStore(LibraryEntry entry)
    {
        _selectedEntry = entry;
        OnPropertyChanged(nameof(SelectedEntry));
        LoadDetailFromSelection();
    }

    /// <summary>图片等非元数据变更后更新选中条目并刷新只读详情，不重载元数据草稿。</summary>
    public void RefreshSelectedEntryKeepDraft(LibraryEntry entry)
    {
        _selectedEntry = entry;
        OnPropertyChanged(nameof(SelectedEntry));
        RaiseDetailReadProps();
    }

    public void RaiseDetailReadProps2() => RaiseDetailReadProps();

    // 只读详情（直接读当前选中条目）
    public string FilePath => _selectedEntry?.FilePath ?? "";
    public string OriginalFileName => _selectedEntry?.OriginalFileName ?? "";
    public bool HasOriginalFile => _selectedEntry?.HasOriginalFile ?? false;
    public bool IsPlaceholderTitle => _selectedEntry?.TitleIsPlaceholder ?? false;
    public string StatusTextDetail => _selectedEntry == null ? "" : $"文件状态：{_selectedEntry.StatusText}";
    public string TechnicalSummary => _selectedEntry?.TechnicalSummary ?? "";
    public string Fingerprint => _selectedEntry?.Fingerprint ?? "";
    public string CreatedAtText => FormatLocal(_selectedEntry?.CreatedAt);
    public string UpdatedAtText => FormatLocal(_selectedEntry?.UpdatedAt);
    public string FileModifiedText => FormatLocal(_selectedEntry?.FileModifiedUtc);
    public string PeopleSummary => _selectedEntry?.PeopleSummary ?? "";
    public bool IsOnline => _selectedEntry?.IsOnline ?? false;

    private static string FormatLocal(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            return dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
        return iso;
    }
}
