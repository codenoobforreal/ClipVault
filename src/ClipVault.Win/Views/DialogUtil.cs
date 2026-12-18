using Microsoft.UI.Xaml;
using Windows.Graphics;
using ClipVault.Win.Native;

namespace ClipVault.Win.Views;

/// <summary>独立顶层对话框的定位助手：按宿主窗口客户区居中摆放。</summary>
internal static class DialogUtil
{
    public static void PositionOverOwner(Window dlg, nint ownerHwnd, int width, int height)
    {
        try
        {
            dlg.AppWindow.Resize(new SizeInt32(width, height));
            if (Win32.GetWindowRect(ownerHwnd, out var owner))
            {
                int x = owner.Left + Math.Max(0, (owner.Right - owner.Left - width) / 2);
                int y = owner.Top + Math.Max(0, (owner.Bottom - owner.Top - height) / 2);
                dlg.AppWindow.Move(new PointInt32(x, y));
            }
        }
        catch
        {
            // 无 AppWindow 或句柄异常时使用系统默认位置
        }
    }
}
