using ClipVault.Playback;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace ClipVault.Win;

/// <summary>
/// Phase 1 小验证独立窗口（与生产壳隔离）：探针工具栏 + 原生视频子 HWND 嵌入。
/// 由 <c>ClipVault.exe --phase1-validate &lt;outdir&gt;</c> 启动，跑完自动落盘报告并退出。
/// </summary>
public sealed partial class Phase1ValidationWindow : Window
{
    private readonly string? _validateOutDir;
    private readonly string? _only;
    private readonly Flyout _probeFlyout;

    private IntPtr _mainHwnd;
    private IntPtr _mpvHwnd;
    private MpvPlayer? _player;
    private bool _validationStarted;
    private bool _dragOverWired;
    private bool _dropHandlerWired;
    private bool _dropConfigured;

    internal string VideoPath { get; }
    internal bool ShortcutTriggered { get; private set; }
    internal string? DroppedFilePath { get; private set; }
    internal IntPtr MainHwnd => _mainHwnd;
    internal IntPtr MpvHwnd => _mpvHwnd;
    internal MpvPlayer? Player => _player;
    internal bool DragOverWired => _dragOverWired;
    internal bool DropHandlerWired => _dropHandlerWired;
    internal bool DropConfigured => _dropConfigured;
    internal Flyout ProbeFlyout => _probeFlyout;

    public Phase1ValidationWindow()
    {
        InitializeComponent();

        string? videoOverride = null;
        var args = Program.RawArgs;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--phase1-validate" when i + 1 < args.Length:
                    _validateOutDir = Path.GetFullPath(args[++i]);
                    break;
                case "--video" when i + 1 < args.Length:
                    videoOverride = Path.GetFullPath(args[++i]);
                    break;
                case "--only" when i + 1 < args.Length:
                    _only = args[++i];
                    break;
            }
        }
        VideoPath = videoOverride ?? Path.Combine(AppPaths.BundleRoot, "testdata", "clip_4k_h264.mp4");
        try
        {
            // AppWindow.Resize 使用物理像素：按窗口 DPI 缩放，保持 1280×800 逻辑尺寸
            double scale = Win32.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
            if (scale <= 0) scale = 1.0;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(
                (int)Math.Round(1280 * scale), (int)Math.Round(800 * scale)));
        }
        catch
        {
            // 无 AppWindow 时忽略（正常桌面会话不会走到）
        }

        _probeFlyout = CreateProbeFlyout();
        FlyoutBase.SetAttachedFlyout(FlyoutButton, _probeFlyout);

        var shortcut = new KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.L,
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
        };
        shortcut.Invoked += OnShortcutInvoked;
        Root.KeyboardAccelerators.Add(shortcut);

        Root.Loaded += OnRootLoaded;
        Root.SizeChanged += (_, _) => RepositionChild();
        Toolbar.SizeChanged += (_, _) => RepositionChild();
        AppWindow.Changed += (_, _) => RepositionChild();
        Closed += OnClosed;

        _configured = Root.AllowDrop;
        Root.DragOver += OnDragOver;
        Root.Drop += OnDrop;
        _dragOverWired = true;
        _dropHandlerWired = true;
        _dropConfigured = _configured && _dragOverWired && _dropHandlerWired;
    }

    private bool _configured;

    private static Flyout CreateProbeFlyout()
    {
        var border = new Border
        {
            Width = 360,
            Height = 120,
            // 探针色：接近纯品红，用于截图像素统计判断弹层是否盖在视频子窗口之上
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 249, 0, 214)),
            Child = new TextBlock
            {
                Text = "弹层可见性探针（Flyout 位于视频子窗口之上）",
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 20, 20)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12),
            },
        };
        return new Flyout
        {
            Placement = FlyoutPlacementMode.Bottom,
            // 默认 true 会把弹层约束在主窗口 XAML 根内渲染，会被 mpv 子 HWND 盖住；false 才走独立顶层弹层窗口。
            ShouldConstrainToRootBounds = false,
            Content = border,
        };
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        _ = HandleLoadedAsync();
    }

    private async Task HandleLoadedAsync()
    {
        if (_validateOutDir is null)
        {
            return;
        }
        if (_validationStarted)
        {
            return;
        }
        _validationStarted = true;
        await EnsureMainHwndAsync();
        Win32.MakeTopMost(_mainHwnd);
        await RunPhase1ValidationAsync(_validateOutDir);
    }

    private async Task<IntPtr> EnsureMainHwndAsync()
    {
        for (int i = 0; i < 200; i++)
        {
            IntPtr handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (handle != IntPtr.Zero)
            {
                _mainHwnd = handle;
                return handle;
            }
            // 固定等待：等待 WinUI 3 顶层窗口句柄创建
            await Task.Delay(15);
        }
        return IntPtr.Zero;
    }

    internal async Task<bool> EnsureMpvAsync()
    {
        if (_player is not null)
        {
            return true;
        }
        if (_mainHwnd == IntPtr.Zero && await EnsureMainHwndAsync() == IntPtr.Zero)
        {
            return false;
        }
        for (int i = 0; i < 200 && Toolbar.ActualHeight <= 0; i++)
        {
            // 固定等待：等 XAML 布局给出工具栏实际高度
            await Task.Delay(15);
        }

        string libmpv = AppServices.Tools.LibmpvPath;
        if (libmpv.Length == 0)
        {
            return false;
        }

        MpvNative.RegisterResolver(libmpv);
        IntPtr child = Win32.CreateWindowExW(
            0, "STATIC", "ClipVaultMpvChild",
            Win32.WsChild | Win32.WsVisible | Win32.WsClipChildren | Win32.WsClipSiblings,
            0, 0, 16, 16, _mainHwnd, IntPtr.Zero, Win32.GetModuleHandleW(null), IntPtr.Zero);
        if (child == IntPtr.Zero)
        {
            return false;
        }
        _mpvHwnd = child;

        var player = new MpvPlayer();
        player.Initialize(child);
        _player = player;
        RepositionChild();
        return true;
    }

    internal void RepositionChild()
    {
        if (_mainHwnd == IntPtr.Zero || _mpvHwnd == IntPtr.Zero)
        {
            return;
        }
        if (!Win32.GetClientRect(_mainHwnd, out var client) || client.Right <= 0 || client.Bottom <= 0)
        {
            return;
        }
        // 不用 TransformToVisual(null)（WinUI 3 会抛 0x8000FFFF）：客户区 + 工具栏实际高度 × DPI 算子窗口矩形
        double scale = Win32.GetDpiForWindow(_mainHwnd) / 96.0;
        int top = (int)Math.Round(Toolbar.ActualHeight * scale);
        Win32.PositionChild(_mpvHwnd, 0, top, client.Right, client.Bottom - top);
    }

    private void OnShortcutInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        ShortcutTriggered = true;
        StatusText.Text = "快捷键 Ctrl+L 已触发";
        args.Handled = true;
    }

    internal void ResetShortcutTriggered() => ShortcutTriggered = false;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        _ = sender;
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "打开或入库视频";
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        _ = sender;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            foreach (var item in items)
            {
                if (item is Windows.Storage.StorageFile file)
                {
                    DroppedFilePath = file.Path;
                    StatusText.Text = "拖放收到：" + file.Name;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "拖放处理失败：" + ex.Message;
        }
    }

    internal Windows.Storage.Pickers.FileOpenPicker CreatePicker()
    {
        if (_mainHwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("主窗口句柄尚未就绪");
        }
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _mainHwnd);
        picker.FileTypeFilter.Add("*");
        return picker;
    }

    private async void OnPickerClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        try
        {
            var picker = CreatePicker();
            var file = await picker.PickSingleFileAsync();
            StatusText.Text = file is null ? "未选择文件" : "已选择：" + file.Name;
        }
        catch (Exception ex)
        {
            StatusText.Text = "文件选择器失败：" + ex.Message;
        }
    }

    private void OnFlyoutClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _probeFlyout.ShowAt(FlyoutButton);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _ = sender;
        _ = args;
        try
        {
            _player?.Dispose();
        }
        catch
        {
            // 关闭阶段忽略释放异常
        }
        _player = null;
        if (_mpvHwnd != IntPtr.Zero)
        {
            Win32.DestroyWindow(_mpvHwnd);
            _mpvHwnd = IntPtr.Zero;
        }
    }

    internal void FinishWindow(int exitCode)
    {
        App.ExitCode = exitCode;
        Close();
    }
}
