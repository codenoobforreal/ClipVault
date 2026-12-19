using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ClipVault.Win.Native;

internal static class ScreenCapture
{
    public static string? CaptureClient(IntPtr hwnd, string path)
    {
        if (!Win32.GetClientRect(hwnd, out var client)) return null;
        int width = client.Right - client.Left, height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0) return null;
        var origin = new Win32.Point();
        if (!Win32.ClientToScreen(hwnd, ref origin)) return null;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(origin.X, origin.Y, 0, 0, new Size(width, height));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Png);
        return path;
    }

    public static int CountColor(string imagePath, byte r, byte g, byte b, int tolerance)
    {
        using var bitmap = new Bitmap(imagePath);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride, count = 0;
            var buffer = new byte[stride * bitmap.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            for (int i = 0; i < buffer.Length; i += 4)
                if (Math.Abs(buffer[i + 2] - r) <= tolerance && Math.Abs(buffer[i + 1] - g) <= tolerance
                    && Math.Abs(buffer[i] - b) <= tolerance)
                    count++;
            return count;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
