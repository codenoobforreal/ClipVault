using ClipVault.ViewModels;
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
        dlg.Closed += (_, _) => tcs.TrySetResult(dlg._result);
        DialogUtil.PositionOverOwner(dlg, ownerHwnd, 560, 500);
        dlg.Activate();
        return await tcs.Task;
    }
}
