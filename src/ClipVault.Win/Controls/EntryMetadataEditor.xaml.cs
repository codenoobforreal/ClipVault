using System.Globalization;
using ClipVault.Library;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win.Controls;

/// <summary>
/// 条目元数据编辑表单：按 <see cref="EntryMetadataDraft.Fields"/> 接线 {Key}Box / {Key}Check（评分用 RatingStars，类别带建议框），
/// 详情页编辑面板与「新建条目」对话框共用这一份实现，新增字段只改字段表与本控件。
/// </summary>
public sealed partial class EntryMetadataEditor : UserControl
{
    private bool _pushing;

    public EntryMetadataEditor()
    {
        InitializeComponent();
        WireEvents();
    }

    /// <summary>类别建议来源（由宿主注入，例如工作台查询类别与别名）；为空时不提供建议。</summary>
    public Func<Task<IReadOnlyList<string>>>? CategoryNamesAsync { get; set; }

    /// <summary>文本字段被编辑（键与字段表同名，评分与类别追加也走这里）。</summary>
    public event Action<string, string?>? TextEdited;

    /// <summary>复选字段被编辑。</summary>
    public event Action<string, bool>? FlagEdited;

    /// <summary>把草稿推到控件；装载期间不触发编辑事件。</summary>
    public void PushValues(EntryMetadataDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _pushing = true;
        try
        {
            foreach (var field in EntryMetadataDraft.Fields)
            {
                if (field.Kind == MetadataFieldKind.Flag)
                {
                    if (FindName(field.Key + "Check") is CheckBox check)
                    {
                        bool flag = draft.GetFlag(field.Key);
                        if (check.IsChecked != flag) check.IsChecked = flag;
                    }
                    continue;
                }
                string value = draft.GetText(field.Key);
                if (FindName(field.Key + "Box") is TextBox box)
                {
                    if (box.Text != value) box.Text = value;
                }
                else if (FindName(field.Key + "Box") is ComboBox combo)
                {
                    SelectTaggedCombo(combo, value);
                }
            }
            int? rating = int.TryParse(draft.GetText("Rating"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? parsed : null;
            if (RatingStars.Value != rating) RatingStars.Value = rating;
            CategorySuggestBox.Text = "";
        }
        finally
        {
            _pushing = false;
        }
    }

    /// <summary>自测接缝：按控件内横坐标模拟点击评分星星（真实输入路径同一实现）。</summary>
    internal void SimulateRatingClick(double x) => RatingStars.ApplyPointerAt(x);

    /// <summary>自测接缝：控件内是否存在该 x:Name 的元素（表单控件已收进本控件）。</summary>
    internal bool HasControl(string name) => FindName(name) is not null;

    /// <summary>把焦点放到标题框（新建条目打开时直接开始录入）。</summary>
    public void FocusTitle() => _ = TitleBox.Focus(FocusState.Programmatic);

    /// <summary>自测用：按字段表统计真正接线的控件数；少一个就说明表单会静默丢掉该字段。</summary>
    internal int WiredFieldCount()
    {
        int count = 0;
        foreach (var field in EntryMetadataDraft.Fields)
        {
            bool wired = field.Key == "Rating"
                ? RatingStars is not null
                : field.Kind == MetadataFieldKind.Flag
                    ? FindName(field.Key + "Check") is CheckBox
                    : FindName(field.Key + "Box") is TextBox or ComboBox;
            if (wired) count++;
        }
        return count;
    }

    private void WireEvents()
    {
        RatingStars.ValueChanged += (_, _) =>
        {
            if (_pushing) return;
            TextEdited?.Invoke("Rating", RatingStars.Value is int value ? value.ToString(CultureInfo.InvariantCulture) : "");
        };
        foreach (var field in EntryMetadataDraft.Fields)
        {
            if (field.Kind == MetadataFieldKind.Flag)
            {
                if (FindName(field.Key + "Check") is CheckBox check)
                {
                    check.Checked += OnEditCheckChanged;
                    check.Unchecked += OnEditCheckChanged;
                }
                continue;
            }
            if (FindName(field.Key + "Box") is TextBox box) box.TextChanged += OnEditBoxTextChanged;
            else if (FindName(field.Key + "Box") is ComboBox combo) combo.SelectionChanged += OnEditComboSelectionChanged;
        }
        ReleaseDateBox.LostFocus += OnReleaseDateLostFocus;
        CategorySuggestBox.TextChanged += OnCategorySuggestTextChanged;
        CategorySuggestBox.SuggestionChosen += OnCategorySuggestionChosen;
        CategorySuggestBox.QuerySubmitted += OnCategorySuggestQuerySubmitted;
    }

    private static string FieldKeyOf(string controlName, string suffix)
        => controlName.EndsWith(suffix, StringComparison.Ordinal) ? controlName[..^suffix.Length] : "";

    private void OnEditBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_pushing || sender is not TextBox box) return;
        string key = FieldKeyOf(box.Name, "Box");
        if (key.Length > 0) TextEdited?.Invoke(key, box.Text);
    }

    private void OnEditCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_pushing || sender is not CheckBox check) return;
        string key = FieldKeyOf(check.Name, "Check");
        if (key.Length > 0) FlagEdited?.Invoke(key, check.IsChecked == true);
    }

    private void OnEditComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pushing || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string mode } } combo) return;
        string key = FieldKeyOf(combo.Name, "Box");
        if (key.Length > 0) TextEdited?.Invoke(key, mode);
    }

    /// <summary>发行日期失焦时按保存语义格式化（8 位数字 → yyyy-MM-dd）。</summary>
    private void OnReleaseDateLostFocus(object sender, RoutedEventArgs e)
    {
        if (_pushing) return;
        string text = ReleaseDateBox.Text ?? "";
        if (text.Trim().Length == 0) return;
        if (MetadataModule.TryNormalizeReleaseDate(text, out string normalized, out _) && normalized != text)
        {
            ReleaseDateBox.Text = normalized;
            TextEdited?.Invoke("ReleaseDate", normalized);
        }
    }

    private async void OnCategorySuggestTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_pushing || args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        if (CategoryNamesAsync is not { } provider) return;
        string query = (sender.Text ?? "").Trim();
        var names = await provider();
        sender.ItemsSource = query.Length == 0
            ? names.Take(20).ToList()
            : names.Where(n => n.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
    }

    private void OnCategorySuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string name) AppendCategory(name);
        sender.Text = "";
    }

    private void OnCategorySuggestQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        string name = (args.QueryText ?? sender.Text ?? "").Trim();
        if (name.Length > 0) AppendCategory(name);
        sender.Text = "";
    }

    private void AppendCategory(string name)
    {
        if (_pushing || string.IsNullOrWhiteSpace(name)) return;
        CategoriesBox.Text = NameListRules.Append(CategoriesBox.Text, name);
    }

    private static void SelectTaggedCombo(ComboBox box, string? tag)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem { Tag: string value } && value == tag)
            {
                box.SelectedIndex = i;
                return;
            }
        }
        box.SelectedIndex = 0;
    }
}
