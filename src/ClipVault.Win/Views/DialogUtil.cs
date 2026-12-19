using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;

namespace ClipVault.Win.Views;

/// <summary>独立顶层对话框的定位与模态宿主助手：AppWindow 尺寸与坐标为物理像素，按宿主 DPI 缩放 DIP 尺寸。</summary>
internal static class DialogUtil
{
    public static void PositionOverOwner(Window dlg, nint ownerHwnd, int widthDip, int heightDip)
    {
        try
        {
            double scale = Win32.GetDpiForWindow(ownerHwnd) / 96.0;
            if (scale <= 0) scale = 1.0;
            int width = (int)Math.Round(widthDip * scale), height = (int)Math.Round(heightDip * scale);
            dlg.AppWindow.Resize(new SizeInt32(width, height));
            if (Win32.GetWindowRect(ownerHwnd, out var owner))
            {
                int x = owner.Left + Math.Max(0, (owner.Right - owner.Left - width) / 2),
                    y = owner.Top + Math.Max(0, (owner.Bottom - owner.Top - height) / 2);
                dlg.AppWindow.Move(new PointInt32(x, y));
            }
        }
        catch
        {
            /* 无 AppWindow 或句柄异常时使用系统默认位置 */
        }
    }

    public static void CloseHandled(Window dlg, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        dlg.Close();
    }

    public static async Task<TResult> ShowModalAsync<TDialog, TResult>(nint ownerHwnd, Func<TDialog> create,
        Func<TDialog, TResult> resultOf, TResult cancelResult, int widthDip, int heightDip,
        string errorTag, Action<TDialog>? opened = null) where TDialog : Window
    {
        if (ownerHwnd == nint.Zero) return cancelResult;
        TDialog dlg = create();
        if (dlg.Content is FrameworkElement dialogRoot)
            ThemeUtil.Apply(dialogRoot, AppServices.Settings.Current.ThemeMode);
        var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ownerDisabled = false;
        void RestoreOwner()
        {
            if (ownerDisabled) Win32.EnableWindow(ownerHwnd, true);
            ownerDisabled = false;
        }
        dlg.Closed += (_, _) =>
        {
            RestoreOwner();
            tcs.TrySetResult(resultOf(dlg));
        };
        PositionOverOwner(dlg, ownerHwnd, widthDip, heightDip);
        try
        {
            // 模态化宿主：对话框打开期间禁止宿主交互，避免并发触发第二个顶层对话框
            Win32.EnableWindow(ownerHwnd, false);
            ownerDisabled = true;
            dlg.Activate();
        }
        catch (Exception ex)
        {
            DiagLog.Write(errorTag + " failed: " + ex.Message);
            RestoreOwner();
            try
            {
                dlg.Close();
            }
            catch
            {
                /* 激活前窗口尚未建立时忽略 */
            }
            tcs.TrySetResult(cancelResult);
        }
        try
        {
            opened?.Invoke(dlg);
        }
        catch (Exception ex)
        {
            DiagLog.Write(errorTag + " hook failed: " + ex.Message);
        }
        return await tcs.Task;
    }
}
