using ClipVault.Library;
using ClipVault.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ClipVault.Win.Views;

/// <summary>「新建条目」对话框：宿主与详情页共用的元数据编辑表单，提交前按字段表校验；校验失败留在对话框并指出字段。</summary>
public sealed partial class ManualEntryDialog : Window
{
    private readonly EntryMetadataDraft _draft = new();
    private ManualEntryInput? _result;

    public ManualEntryDialog()
    {
        InitializeComponent();
        MetadataEditor.PushValues(_draft);
        MetadataEditor.TextEdited += (key, value) =>
        {
            _draft.SetText(key, value);
            HideError();
        };
        MetadataEditor.FlagEdited += (key, flag) =>
        {
            _draft.SetFlag(key, flag);
            HideError();
        };
    }

    /// <summary>自测用：表单按字段表真正接线的控件数（与详情页共用同一份实现）。</summary>
    internal int FieldCount => MetadataEditor.WiredFieldCount();

    private void OnCreateClick(object sender, RoutedEventArgs e) => _ = Submit();
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>Enter 提交；焦点在多行文本框里时让 Enter 换行（内容描述/磁力/备注/片段映射）。</summary>
    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Content is FrameworkElement root && root.XamlRoot is { } xamlRoot
            && FocusManager.GetFocusedElement(xamlRoot) is TextBox { AcceptsReturn: true })
        {
            args.Handled = false;
            return;
        }
        args.Handled = Submit();
    }

    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => DialogUtil.CloseHandled(this, args);

    private bool Submit()
    {
        if (!_draft.TryBuildMetadata(out EntryMetadata metadata, out MetadataFieldError? error))
        {
            ShowError(FieldLabel(error?.FieldKey) + (error?.Message ?? "元数据校验失败"));
            return false;
        }
        _result = new ManualEntryInput(metadata);
        Close();
        return true;
    }

    private static string FieldLabel(string? fieldKey)
    {
        if (string.IsNullOrEmpty(fieldKey)) return "";
        foreach (var field in EntryMetadataDraft.Fields)
        {
            if (field.Key == fieldKey) return $"「{field.Label}」";
        }
        return "";
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorTextBlock.Visibility = Visibility.Collapsed;

    /// <summary>打开对话框：类别建议由宿主工作台提供；返回 null 表示取消。</summary>
    public static Task<ManualEntryInput?> ShowAsync(nint ownerHwnd, Func<Task<IReadOnlyList<string>>>? categoryNamesAsync = null) =>
        DialogUtil.ShowModalAsync<ManualEntryDialog, ManualEntryInput?>(ownerHwnd, () => new ManualEntryDialog(),
            dlg => dlg._result, null, 760, 760, "manual entry dialog",
            dlg =>
            {
                dlg.MetadataEditor.CategoryNamesAsync = categoryNamesAsync;
                dlg.MetadataEditor.FocusTitle();
            });
}
