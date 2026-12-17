using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;

namespace ClipVault.Controls;

/// <summary>
/// 承载 libmpv 的原生子窗口容器（Windows：STATIC 子 HWND）。
/// Avalonia 负责随控件布局同步其位置与尺寸，mpv 以 wid 选项把渲染子窗口嵌进来。
/// </summary>
public sealed class MpvNativeHost : NativeControlHost
{
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;

    public event Action<IntPtr>? HwndCreated;
    public event Action? HwndDestroyed;

    public IntPtr Hwnd { get; private set; }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (OperatingSystem.IsWindows())
        {
            var hwnd = CreateWindowExW(
                0,
                "STATIC",
                "",
                WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                0, 0, 16, 16,
                parent.Handle,
                IntPtr.Zero,
                GetModuleHandleW(null),
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
                return base.CreateNativeControlCore(parent);

            Hwnd = hwnd;
            HwndCreated?.Invoke(hwnd);
            return new PlatformHandle(hwnd, "HWND");
        }

        return base.CreateNativeControlCore(parent);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        HwndDestroyed?.Invoke();
        Hwnd = IntPtr.Zero;

        if (OperatingSystem.IsWindows())
        {
            if (control.Handle != IntPtr.Zero)
                DestroyWindow(control.Handle);
            return;
        }

        base.DestroyNativeControlCore(control);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
