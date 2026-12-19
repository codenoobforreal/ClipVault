using Microsoft.UI.Xaml;

namespace ClipVault.Win.Views;

/// <summary>确认对话框：独立顶层窗口（不走根窗口弹层，避免被子 HWND 盖住），点标题栏关闭视为取消。</summary>
public sealed partial class ConfirmDialog : Window
{
    internal static Action<ConfirmDialog>? OpenedHook { get; set; }

    private bool _confirmed;

    public ConfirmDialog() => InitializeComponent();

    public string Message => MessageText.Text ?? "";
    public string ConfirmLabel => ConfirmButton.Content?.ToString() ?? "";

    public void ClickConfirm()
    {
        _confirmed = true;
        Close();
    }
    public void ClickCancel() => Close();
    private void OnConfirmClick(object sender, RoutedEventArgs e) => ClickConfirm();
    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    public static Task<bool> ShowAsync(nint ownerHwnd, string message, string confirmText = "确认") =>
        DialogUtil.ShowModalAsync<ConfirmDialog, bool>(ownerHwnd,
            () => new ConfirmDialog { MessageText = { Text = message }, ConfirmButton = { Content = confirmText } },
            dlg => dlg._confirmed, false, 460, 240, "confirm dialog", dlg => OpenedHook?.Invoke(dlg));
}
