using Microsoft.UI.Xaml;

namespace ClipVault.Win.Views;

/// <summary>确认对话框：独立顶层窗口（不走根窗口弹层，避免被子 HWND 盖住），点标题栏关闭视为取消。</summary>
public sealed partial class ConfirmDialog : Window
{
    /// <summary>自测钩子：对话框打开后触发，用于在真实对话框窗口上观察文本并点击按钮；生产为 null。</summary>
    internal static Action<ConfirmDialog>? OpenedHook { get; set; }

    private bool _confirmed;

    public ConfirmDialog() => InitializeComponent();

    public string Message => MessageText.Text ?? "";
    public string ConfirmLabel => ConfirmButton.Content?.ToString() ?? "";

    public void ClickConfirm() => OnConfirmClick(this, new RoutedEventArgs());

    public void ClickCancel() => OnCancelClick(this, new RoutedEventArgs());

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _confirmed = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Close();
    }

    public static async Task<bool> ShowAsync(nint ownerHwnd, string message, string confirmText = "确认")
    {
        if (ownerHwnd == nint.Zero)
        {
            return false;
        }
        var dlg = new ConfirmDialog();
        dlg.MessageText.Text = message;
        dlg.ConfirmButton.Content = confirmText;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dlg.Closed += (_, _) => tcs.TrySetResult(dlg._confirmed);
        DialogUtil.PositionOverOwner(dlg, ownerHwnd, 460, 240);
        dlg.Activate();
        try
        {
            OpenedHook?.Invoke(dlg);
        }
        catch (Exception ex)
        {
            DiagLog.Write("confirm dialog hook failed: " + ex.Message);
        }
        return await tcs.Task;
    }
}
