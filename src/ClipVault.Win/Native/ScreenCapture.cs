using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ClipVault.Win.Native;

/// <summary>验证用屏幕取证：截取主窗口客户区并统计指定颜色的像素数（弹层是否盖在视频子窗口之上的程序化判断）。</summary>
internal static class ScreenCapture
{
    public static string? CaptureClient(IntPtr hwnd, string path)
    {
        if (!Win32.GetClientRect(hwnd, out var client))
        {
            return null;
        }
        int width = client.Right - client.Left;
        int height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        var origin = new Win32.Point { X = 0, Y = 0 };
        if (!Win32.ClientToScreen(hwnd, ref origin))
        {
            return null;
        }
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(origin.X, origin.Y, 0, 0, new Size(width, height));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Png);
        return path;
    }

    public static int CountColor(string imagePath, byte r, byte g, byte b, int tolerance)
    {
        using var bitmap = new Bitmap(imagePath);
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            var buffer = new byte[stride * bitmap.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            int count = 0;
            for (int y = 0; y < bitmap.Height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < bitmap.Width; x++)
                {
                    int i = row + x * 4;
                    byte bb = buffer[i];
                    byte gg = buffer[i + 1];
                    byte rr = buffer[i + 2];
                    if (Math.Abs(rr - r) <= tolerance && Math.Abs(gg - g) <= tolerance && Math.Abs(bb - b) <= tolerance)
                    {
                        count++;
                    }
                }
            }
            return count;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
