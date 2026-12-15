using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ClipVault.Views;

public partial class ConfirmDialog : Window
{
    /// <summary>自测钩子：对话框打开后触发，用于在真实对话框窗口上观察文本并点击按钮。</summary>
    /// <summary>同程序集自测观察对话框文案并驱动取消/确认；生产为 null。</summary>
    internal static Action<ConfirmDialog>? OpenedHook { get; set; }

    public ConfirmDialog()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            try
            {
                OpenedHook?.Invoke(this);
            }
            catch (Exception ex)
            {
                DiagLog.Write("confirm dialog hook failed: " + ex.Message);
            }
        };
    }

    public string Message => MessageText.Text ?? "";
    public string ConfirmLabel => ConfirmButton.Content?.ToString() ?? "";

    public static async Task<bool> ShowAsync(Window owner, string message, string confirmText = "确认")
    {
        var dialog = new ConfirmDialog();
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = confirmText;
        return await dialog.ShowDialog<bool>(owner);
    }

    public void ClickConfirm() => ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    public void ClickCancel() => CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
