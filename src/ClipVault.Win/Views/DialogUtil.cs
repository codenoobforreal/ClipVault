using Microsoft.UI.Xaml;
using Windows.Graphics;
using ClipVault.Win.Native;

namespace ClipVault.Win.Views;

/// <summary>独立顶层对话框的定位助手：按宿主窗口客户区居中摆放（AppWindow 尺寸与坐标为物理像素，按宿主 DPI 缩放 DIP 尺寸）。</summary>
internal static class DialogUtil
{
    public static void PositionOverOwner(Window dlg, nint ownerHwnd, int widthDip, int heightDip)
    {
        try
        {
            double scale = Win32.GetDpiForWindow(ownerHwnd) / 96.0;
            if (scale <= 0) scale = 1.0;
            int width = (int)Math.Round(widthDip * scale);
            int height = (int)Math.Round(heightDip * scale);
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
