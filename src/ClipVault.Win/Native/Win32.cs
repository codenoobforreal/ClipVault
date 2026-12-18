using System.Runtime.InteropServices;

namespace ClipVault.Win.Native;

/// <summary>WinUI 3 壳的 Win32 P/Invoke：子 HWND 嵌入、弹层窗口探测、显示器 DPI 与输入注入。</summary>
internal static class Win32
{
    public const uint WsChild = 0x40000000;
    public const uint WsVisible = 0x10000000;
    public const uint WsClipChildren = 0x02000000;
    public const uint WsClipSiblings = 0x04000000;

    public const uint GaRoot = 2;

    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoActivate = 0x0010;

    public const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;

    public const byte VkControl = 0x11;
    public const byte VkEscape = 0x1B;
    public const byte VkL = 0x4C;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int CbSize;
        public Rect RcMonitor;
        public Rect RcWork;
        public uint DwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mi;

        [FieldOffset(0)]
        public KeybdInput Ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion U;
    }

    public sealed class MonitorInfoRecord
    {
        public IntPtr Handle { get; init; }
        public Rect Monitor { get; init; }
        public Rect Work { get; init; }
        public uint DpiX { get; init; }
        public uint DpiY { get; init; }
        public bool Primary { get; init; }
    }

    public sealed class PopupWindowInfo
    {
        public IntPtr Hwnd { get; init; }
        public string ClassName { get; init; } = "";
        public Rect Rect { get; init; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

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

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    private delegate bool EnumMonitorsProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr param);

    public static void PositionChild(IntPtr childHwnd, int x, int y, int width, int height)
    {
        SetWindowPos(childHwnd, IntPtr.Zero, x, y, Math.Max(1, width), Math.Max(1, height), SwpShowWindow | SwpNoActivate);
    }

    /// <summary>把窗口提到最前并设为 topmost（自动化取证/输入注入时避免被其他应用窗口遮挡）。</summary>
    public static void MakeTopMost(IntPtr hwnd)
    {
        const uint swpNoSize = 0x0001;
        const uint swpNoMove = 0x0002;
        _ = SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, swpNoSize | swpNoMove | SwpNoActivate | SwpShowWindow);
        _ = SetForegroundWindow(hwnd);
    }

    public static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new char[256];
        int len = GetClassNameW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : "";
    }

    /// <summary>枚举当前进程在指定屏幕矩形内可见的顶层弹层窗口（排除主窗口）。</summary>
    public static List<PopupWindowInfo> FindProcessPopupWindows(uint processId, IntPtr excludeHwnd, Rect area)
    {
        var results = new List<PopupWindowInfo>();
        EnumWindows((hwnd, lParam) =>
        {
            if (hwnd == excludeHwnd || !IsWindowVisible(hwnd))
            {
                return true;
            }
            uint owner = 0;
            _ = GetWindowThreadProcessId(hwnd, out owner);
            if (owner != processId)
            {
                return true;
            }
            if (!GetWindowRect(hwnd, out var rect))
            {
                return true;
            }
            if (!RectIntersects(rect, area) || rect.Right - rect.Left < 40 || rect.Bottom - rect.Top < 20)
            {
                return true;
            }
            results.Add(new PopupWindowInfo
            {
                Hwnd = hwnd,
                ClassName = GetWindowClassName(hwnd),
                Rect = rect,
            });
            return true;
        }, IntPtr.Zero);
        return results;
    }

    public static bool RectIntersects(Rect a, Rect b)
        => a.Left < b.Right && a.Right > b.Left && a.Top < b.Bottom && a.Bottom > b.Top;

    public static bool IsWindowOwnedByProcess(IntPtr hwnd, uint processId)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }
        _ = GetWindowThreadProcessId(hwnd, out uint owner);
        return owner == processId;
    }

    public static List<MonitorInfoRecord> GetMonitors()
    {
        var monitors = new List<MonitorInfoRecord>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfoW(monitor, ref info))
            {
                uint dpiX = 96, dpiY = 96;
                try
                {
                    if (GetDpiForMonitor(monitor, 0, out uint x, out uint y) == 0)
                    {
                        dpiX = x;
                        dpiY = y;
                    }
                }
                catch
                {
                    // 老系统不支持时退回 96
                }
                monitors.Add(new MonitorInfoRecord
                {
                    Handle = monitor,
                    Monitor = info.RcMonitor,
                    Work = info.RcWork,
                    DpiX = dpiX,
                    DpiY = dpiY,
                    Primary = (info.DwFlags & 1) != 0,
                });
            }
            return true;
        }, IntPtr.Zero);
        return monitors;
    }

    /// <summary>当前线程 DPI 感知等级：0=Unaware 1=System 2=Per-Monitor。</summary>
    public static int GetDpiAwareness()
        => GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext());

    public static void SendUnicodeText(string text)
    {
        var inputs = new List<Input>(text.Length * 2);
        foreach (char ch in text)
        {
            inputs.Add(KeyboardInput(0, ch, KeyEventFUnicode));
            inputs.Add(KeyboardInput(0, ch, KeyEventFUnicode | KeyEventFKeyUp));
        }
        _ = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }

    public static void SendKeyWithCtrl(byte virtualKey)
    {
        var inputs = new[]
        {
            KeyboardInput(VkControl, 0, 0),
            KeyboardInput(virtualKey, 0, 0),
            KeyboardInput(virtualKey, 0, KeyEventFKeyUp),
            KeyboardInput(VkControl, 0, KeyEventFKeyUp),
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    public static void SendVirtualKey(byte virtualKey)
    {
        var inputs = new[]
        {
            KeyboardInput(virtualKey, 0, 0),
            KeyboardInput(virtualKey, 0, KeyEventFKeyUp),
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    private static Input KeyboardInput(ushort vk, ushort scan, uint flags) => new()
    {
        Type = InputKeyboard,
        U = new InputUnion
        {
            Ki = new KeybdInput { WVk = vk, WScan = scan, DwFlags = flags },
        },
    };
}
