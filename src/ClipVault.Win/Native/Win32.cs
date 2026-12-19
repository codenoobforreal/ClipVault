using System.Runtime.InteropServices;

namespace ClipVault.Win.Native;

internal static class Win32
{
    public const uint WsChild = 0x40000000, WsVisible = 0x10000000, WsClipChildren = 0x02000000, WsClipSiblings = 0x04000000;
    public const uint GaRoot = 2, InputKeyboard = 1;
    private const uint SwpShowWindow = 0x0040, SwpNoActivate = 0x0010, SwpNoSize = 0x0001, SwpNoMove = 0x0002;
    private const uint KeyEventFKeyUp = 0x0002, KeyEventFUnicode = 0x0004;
    public const byte VkControl = 0x11, VkEscape = 0x1B, VkL = 0x4C;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int CbSize;
        public Rect RcMonitor, RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort WVk, WScan;
        public uint DwFlags, Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx, Dy;
        public uint MouseData, DwFlags, Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mi;
        [FieldOffset(0)] public KeybdInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    public sealed record MonitorInfoRecord(IntPtr Handle, Rect Monitor, Rect Work, uint DpiX, uint DpiY, bool Primary);

    public sealed record PopupWindowInfo(IntPtr Hwnd, string ClassName, Rect Rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    private delegate bool EnumMonitorsProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool EnableWindow(IntPtr hwnd, bool enable);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool ClientToScreen(IntPtr hwnd, ref Point point);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, [Out] char[] buffer, int maxCount);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr rect, EnumMonitorsProc callback, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);

    public static void PositionChild(IntPtr childHwnd, int x, int y, int width, int height) =>
        SetWindowPos(childHwnd, IntPtr.Zero, x, y, Math.Max(1, width), Math.Max(1, height),
            SwpShowWindow | SwpNoActivate);

    public static void MakeTopMost(IntPtr hwnd)
    {
        _ = SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SwpNoSize | SwpNoMove | SwpNoActivate | SwpShowWindow);
        _ = SetForegroundWindow(hwnd);
    }

    public static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new char[256];
        return new string(buffer, 0, Math.Max(0, GetClassNameW(hwnd, buffer, buffer.Length)));
    }

    /// <summary>查找宿主下指定窗口类的子窗口（用于定位 libmpv 嵌入窗口）。</summary>
    public static IntPtr FindChildWindow(IntPtr parent, string className)
    {
        if (parent == IntPtr.Zero) return IntPtr.Zero;
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parent, (hwnd, _) =>
        {
            if (!string.Equals(GetWindowClassName(hwnd), className, StringComparison.Ordinal)) return true;
            found = hwnd;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static List<PopupWindowInfo> FindProcessPopupWindows(uint processId, IntPtr excludeHwnd, Rect area)
    {
        var results = new List<PopupWindowInfo>();
        EnumWindows((hwnd, lParam) =>
        {
            if (hwnd == excludeHwnd || !IsWindowVisible(hwnd)) return true;
            _ = GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner != processId || !GetWindowRect(hwnd, out var rect)) return true;
            if (!RectIntersects(rect, area) || rect.Right - rect.Left < 40 || rect.Bottom - rect.Top < 20)
                return true;
            results.Add(new PopupWindowInfo(hwnd, GetWindowClassName(hwnd), rect));
            return true;
        }, IntPtr.Zero);
        return results;
    }

    public static bool RectIntersects(Rect a, Rect b)
        => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    public static bool IsWindowOwnedByProcess(IntPtr hwnd, uint processId)
    {
        if (hwnd == IntPtr.Zero) return false;
        _ = GetWindowThreadProcessId(hwnd, out uint owner);
        return owner == processId;
    }

    public static List<MonitorInfoRecord> GetMonitors()
    {
        var monitors = new List<MonitorInfoRecord>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info)) return true;
            uint dpiX = 96, dpiY = 96;
            try
            {
                if (GetDpiForMonitor(monitor, 0, out uint x, out uint y) == 0)
                    (dpiX, dpiY) = (x, y);
            }
            catch
            {
                /* 老系统不支持时退回 96 */
            }
            monitors.Add(new MonitorInfoRecord(monitor, info.RcMonitor, info.RcWork, dpiX, dpiY, (info.DwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return monitors;
    }

    public static int GetDpiAwareness()
        => GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());

    public static void SendUnicodeText(string text) => Send(text.SelectMany(ch => new[]
    {
        KeyboardInput(0, ch, KeyEventFUnicode),
        KeyboardInput(0, ch, KeyEventFUnicode | KeyEventFKeyUp),
    }).ToArray());

    public static void SendKeyWithCtrl(byte virtualKey) => Send(
        KeyboardInput(VkControl, 0, 0),
        KeyboardInput(virtualKey, 0, 0),
        KeyboardInput(virtualKey, 0, KeyEventFKeyUp),
        KeyboardInput(VkControl, 0, KeyEventFKeyUp));

    public static void SendVirtualKey(byte virtualKey) => Send(
        KeyboardInput(virtualKey, 0, 0),
        KeyboardInput(virtualKey, 0, KeyEventFKeyUp));

    private static void Send(params Input[] inputs) => _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

    private static Input KeyboardInput(ushort vk, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        U = new InputUnion { Ki = new KeybdInput { WVk = vk, WScan = scan, DwFlags = flags } },
    };
}
