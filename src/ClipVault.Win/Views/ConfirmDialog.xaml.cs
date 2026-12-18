using Microsoft.UI.Xaml;
using ClipVault.Win.Native;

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
        bool ownerDisabled = false;
        dlg.Closed += (_, _) =>
        {
            if (ownerDisabled)
            {
                Win32.EnableWindow(ownerHwnd, true);
                ownerDisabled = false;
            }
            tcs.TrySetResult(dlg._confirmed);
        };
        DialogUtil.PositionOverOwner(dlg, ownerHwnd, 460, 240);
        try
        {
            // 模态化宿主：对话框打开期间禁止宿主交互，避免并发触发第二个确认框
            Win32.EnableWindow(ownerHwnd, false);
            ownerDisabled = true;
            dlg.Activate();
        }
        catch (Exception ex)
        {
            DiagLog.Write("confirm dialog failed: " + ex.Message);
            if (ownerDisabled)
            {
                Win32.EnableWindow(ownerHwnd, true);
                ownerDisabled = false;
            }
            try
            {
                dlg.Close();
            }
            catch
            {
                // 激活前窗口尚未建立时忽略
            }
            tcs.TrySetResult(false);
        }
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
