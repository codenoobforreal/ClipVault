using System.Collections.ObjectModel;
using System.Globalization;
using ClipVault.Library;

namespace ClipVault.ViewModels;

public sealed class LibraryViewModel : ObservableObject
{
    private LibraryEntry? _selectedEntry;
    private string _editCode = "";
    private string _editTitle = "";
    private string _editActors = "";
    private string _editDirectors = "";
    private string _editCategories = "";
    private string _statusText = "";
    private string _detailMessage = "";
    private string _countText = "";
    private bool _isBusy;
    private bool _hasChanges;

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
            }
        }
    }

    public bool HasSelection => _selectedEntry != null;
    public bool HasNoSelection => _selectedEntry == null;

    public string EditCode { get => _editCode; set { if (Set(ref _editCode, value)) MarkDirty(); } }
    public string EditTitle { get => _editTitle; set { if (Set(ref _editTitle, value)) MarkDirty(); } }
    public string EditActors { get => _editActors; set { if (Set(ref _editActors, value)) MarkDirty(); } }
    public string EditDirectors { get => _editDirectors; set { if (Set(ref _editDirectors, value)) MarkDirty(); } }
    public string EditCategories { get => _editCategories; set { if (Set(ref _editCategories, value)) MarkDirty(); } }

    public bool HasChanges
    {
        get => _hasChanges;
        private set => Set(ref _hasChanges, value);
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

    public bool HasDetailMessage => !string.IsNullOrEmpty(_detailMessage);

    public string CountText
    {
        get => _countText;
        set => Set(ref _countText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => Set(ref _isBusy, value);
    }

    private bool _suppressDirty;

    public void LoadEntries(IEnumerable<LibraryEntry> entries, long? selectId)
    {
        var list = entries.ToList();
        _suppressDirty = true;
        try
        {
            Entries.Clear();
            foreach (var e in list) Entries.Add(e);
            CountText = $"共 {list.Count} 条条目";
            LibraryEntry? selected = null;
            if (selectId is long id) selected = list.FirstOrDefault(e => e.Id == id);
            selected ??= _selectedEntry != null ? list.FirstOrDefault(e => e.Id == _selectedEntry.Id) : null;
            selected ??= list.FirstOrDefault();
            _selectedEntry = selected;
            OnPropertyChanged(nameof(SelectedEntry));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasNoSelection));
            LoadDetailFromSelectionInternal();
        }
        finally
        {
            _suppressDirty = false;
        }
    }

    private void LoadDetailFromSelection()
    {
        DetailMessage = "";
        _suppressDirty = true;
        try
        {
            LoadDetailFromSelectionInternal();
        }
        finally
        {
            _suppressDirty = false;
        }
        HasChanges = false;
    }

    private void LoadDetailFromSelectionInternal()
    {
        var e = _selectedEntry;
        if (e == null)
        {
            EditCode = ""; EditTitle = ""; EditActors = ""; EditDirectors = ""; EditCategories = "";
            OnPropertyChanged(nameof(FilePath));
            OnPropertyChanged(nameof(StatusTextDetail));
            OnPropertyChanged(nameof(TechnicalSummary));
            OnPropertyChanged(nameof(Fingerprint));
            OnPropertyChanged(nameof(CreatedAtText));
            OnPropertyChanged(nameof(UpdatedAtText));
            OnPropertyChanged(nameof(FileModifiedText));
            OnPropertyChanged(nameof(PeopleSummary));
            OnPropertyChanged(nameof(IsOnline));
            return;
        }
        EditCode = e.Code;
        EditTitle = e.Title;
        EditActors = string.Join("、", e.Actors);
        EditDirectors = string.Join("、", e.Directors);
        EditCategories = string.Join("、", e.Categories);
        OnPropertyChanged(nameof(FilePath));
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

    private void MarkDirty()
    {
        if (_suppressDirty) return;
        HasChanges = true;
        if (HasDetailMessage) DetailMessage = "";
    }

    // 只读详情（直接读当前选中条目）
    public string FilePath => _selectedEntry?.FilePath ?? "";
    public string StatusTextDetail => _selectedEntry == null ? "" : $"文件状态：{_selectedEntry.StatusText}";
    public string TechnicalSummary => _selectedEntry?.TechnicalSummary ?? "";
    public string Fingerprint => _selectedEntry?.Fingerprint ?? "";
    public string CreatedAtText => FormatLocal(_selectedEntry?.CreatedAt);
    public string UpdatedAtText => FormatLocal(_selectedEntry?.UpdatedAt);
    public string FileModifiedText => FormatLocal(_selectedEntry?.FileModifiedUtc);
    public string PeopleSummary => _selectedEntry?.PeopleSummary ?? "";
    public bool IsOnline => _selectedEntry?.IsOnline ?? false;

    public void RaiseDetailReadProps()
    {
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(StatusTextDetail));
        OnPropertyChanged(nameof(TechnicalSummary));
        OnPropertyChanged(nameof(Fingerprint));
        OnPropertyChanged(nameof(CreatedAtText));
        OnPropertyChanged(nameof(UpdatedAtText));
        OnPropertyChanged(nameof(FileModifiedText));
        OnPropertyChanged(nameof(PeopleSummary));
        OnPropertyChanged(nameof(IsOnline));
    }

    private static string FormatLocal(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            return dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        return iso;
    }
}
