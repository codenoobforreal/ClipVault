using ClipVault.ViewModels;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace ClipVault.Win.Views;

/// <summary>新建条目对话框：独立顶层窗口，只收集界面原文，点标题栏关闭或取消时 Result 为 null。</summary>
public sealed partial class ManualEntryDialog : Window
{
    private ManualEntryInput? _result;

    public ManualEntryDialog() => InitializeComponent();

    private void OnCreateClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Submit();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Close();
    }

    private void OnEnterKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        Submit();
        args.Handled = true;
    }

    private void OnEscapeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        args.Handled = true;
        Close();
    }

    private void Submit()
    {
        _result = new ManualEntryInput(
            CodeBox.Text ?? "",
            TitleBox.Text ?? "",
            ActorsBox.Text ?? "",
            DirectorsBox.Text ?? "",
            CategoriesBox.Text ?? "");
        Close();
    }

    public static async Task<ManualEntryInput?> ShowAsync(nint ownerHwnd)
    {
        if (ownerHwnd == nint.Zero)
        {
            return null;
        }
        var dlg = new ManualEntryDialog();
        var tcs = new TaskCompletionSource<ManualEntryInput?>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ownerDisabled = false;
        dlg.Closed += (_, _) =>
        {
            if (ownerDisabled)
            {
                Win32.EnableWindow(ownerHwnd, true);
                ownerDisabled = false;
            }
            tcs.TrySetResult(dlg._result);
        };
        DialogUtil.PositionOverOwner(dlg, ownerHwnd, 560, 500);
        try
        {
            // 模态化宿主：对话框打开期间禁止宿主交互，避免重复打开录入窗口
            Win32.EnableWindow(ownerHwnd, false);
            ownerDisabled = true;
            dlg.Activate();
        }
        catch (Exception ex)
        {
            DiagLog.Write("manual entry dialog failed: " + ex.Message);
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
            tcs.TrySetResult(null);
        }
        return await tcs.Task;
    }
}
