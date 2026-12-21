using ClipVault.ViewModels;
using ClipVault.Win.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClipVault.Win;

/// <summary>壳层装饰模块的对外面：页面切换、尺寸变化与播放器子窗口定位经此刷新壳层显隐与布局，不直接触碰各控件。</summary>
internal interface IShellChrome
{
    void SyncShellChrome();
    void ApplyResponsiveLayout();
    void RepositionChild();
}

/// <summary>壳层装饰模块：独占播放条按页显隐、响应式三档布局与 mpv 子窗口定位。
/// 页面状态经 ShellNavigator 读取，XAML 控件与窗口句柄经构造注入，模块不回指窗口。</summary>
internal sealed class ShellChrome : IShellChrome
{
    /// <summary>壳层装饰控件集合：模块是这些控件布局与显隐的唯一写入方。</summary>
    internal sealed record ShellChromeControls(
        Grid Root,
        Border Toolbar,
        Border EditPanel,
        Border PlaybackBar,
        Border StatusBarHost,
        Border TimelineHost,
        Grid PlayerRoot,
        ListView SegmentList,
        ComboBox QualityBox,
        Button BackToLibraryButton,
        Button EditCurrentVideoButton,
        StackPanel QualityPanel,
        TextBlock PlaybackBadgeTextBlock,
        TextBlock VolumeTextBlock,
        Slider VolumeSlider,
        TextBlock EditShortcutHintTextBlock,
        TextBlock EditHeaderSubtitleTextBlock,
        TextBlock EditSourceTextBlock,
        TextBlock ToolbarQualityLabel,
        TextBlock ProxyStatusTextBlock,
        TextBlock NoticeTextBlock,
        Slider TimelineZoomSlider,
        TextBlock TimelineGestureHintTextBlock,
        TextBlock MediaInfoTextBlock);

    private readonly ShellNavigator _nav;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<IntPtr> _mainHwnd;
    private readonly Func<IntPtr> _mpvHwnd;
    private readonly ShellChromeControls _ui;

    internal ShellChrome(
        ShellNavigator nav,
        DispatcherQueue dispatcher,
        Func<IntPtr> mainHwnd,
        Func<IntPtr> mpvHwnd,
        ShellChromeControls ui)
    {
        _nav = nav;
        _dispatcher = dispatcher;
        _mainHwnd = mainHwnd;
        _mpvHwnd = mpvHwnd;
        _ui = ui;
    }

    /// <summary>播放条按页显隐：返回媒体库/剪辑当前视频只在播放页出现；画质档位只在播放页与剪辑台出现。</summary>
    public void SyncShellChrome()
    {
        if (_ui.BackToLibraryButton is null || _ui.QualityPanel is null)
            return;
        bool player = _nav.Page == ShellPage.Player;
        _ui.BackToLibraryButton.Visibility = Vis(player);
        _ui.EditCurrentVideoButton.Visibility = Vis(player);
        _ui.QualityPanel.Visibility = Vis(_nav.ShowQualityPicker);
        bool wide = (_ui.Root.ActualWidth > 0 ? _ui.Root.ActualWidth : 1200) >= 1440;
        _ui.PlaybackBadgeTextBlock.Visibility = Vis(wide && _nav.Page != ShellPage.Library);
        _ui.VolumeTextBlock.Visibility = Vis(wide || _ui.Root.ActualWidth <= 0 || _ui.Root.ActualWidth >= 1080);
    }

    /// <summary>响应式三档：紧凑 &lt;1080（收起说明、收窄剪辑面板与播放条）、标准 1080–1439、宽屏 ≥1440（展开徽标/说明/宽面板）。</summary>
    public void ApplyResponsiveLayout()
    {
        if (_ui.Root is null || _ui.EditPanel is null)
            return;
        double width = _ui.Root.ActualWidth > 0 ? _ui.Root.ActualWidth : 1200;
        bool compact = width < 1080, wide = width >= 1440, tightBar = width < 1200;
        _ui.EditPanel.Width = compact ? 288 : wide ? 400 : 344;
        if (_ui.SegmentList is not null)
            _ui.SegmentList.MaxHeight = compact ? 180 : wide ? 400 : 280;
        if (_ui.EditShortcutHintTextBlock is not null)
            _ui.EditShortcutHintTextBlock.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (_ui.EditHeaderSubtitleTextBlock is not null)
            _ui.EditHeaderSubtitleTextBlock.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (_ui.EditSourceTextBlock is not null)
            _ui.EditSourceTextBlock.MaxLines = compact ? 1 : 2;
        if (_ui.ToolbarQualityLabel is not null)
            _ui.ToolbarQualityLabel.Visibility = tightBar ? Visibility.Collapsed : Visibility.Visible;
        if (_ui.QualityBox is not null)
            _ui.QualityBox.Width = compact ? 150 : wide ? 210 : 176;
        if (_ui.ProxyStatusTextBlock is not null)
            _ui.ProxyStatusTextBlock.MaxWidth = compact ? 80 : wide ? 240 : 140;
        if (_ui.NoticeTextBlock is not null)
            _ui.NoticeTextBlock.MaxWidth = compact ? 180 : wide ? 480 : 360;
        if (_ui.Toolbar is not null)
            _ui.Toolbar.Padding = compact ? new Thickness(12, 6, 12, 6) : new Thickness(16, 8, 16, 8);
        if (_ui.PlaybackBar is not null)
            _ui.PlaybackBar.Padding = compact ? new Thickness(12, 4, 12, 8) : new Thickness(16, 6, 16, 10);
        if (_ui.TimelineZoomSlider is not null)
            _ui.TimelineZoomSlider.Width = compact ? 96 : 140;
        if (_ui.TimelineGestureHintTextBlock is not null)
            _ui.TimelineGestureHintTextBlock.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (_ui.MediaInfoTextBlock is not null)
            _ui.MediaInfoTextBlock.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        if (_ui.PlaybackBadgeTextBlock is not null)
            _ui.PlaybackBadgeTextBlock.Visibility = Vis(wide && _nav.Page != ShellPage.Library);
        if (_ui.VolumeTextBlock is not null)
            _ui.VolumeTextBlock.Visibility = Vis(!compact);
        if (_ui.VolumeSlider is not null)
            _ui.VolumeSlider.Width = compact ? 86 : 110;
        RepositionChild();
        _dispatcher.TryEnqueue(RepositionChild);
    }

    public void RepositionChild()
    {
        IntPtr main = _mainHwnd();
        IntPtr mpv = _mpvHwnd();
        if (main == IntPtr.Zero || mpv == IntPtr.Zero || _ui.PlayerRoot.Visibility != Visibility.Visible)
            return;
        if (!Win32.GetClientRect(main, out var client) || client.Right <= 0 || client.Bottom <= 0)
            return;
        // 不用 TransformToVisual(null)（WinUI 3 会抛 0x8000FFFF）：客户区 + 工具栏/底部各栏（时间轴、播控、状态栏）实际高度 × DPI 算子窗口矩形
        double scale = Win32.GetDpiForWindow(main) / 96.0;
        int top = (int)Math.Round(_ui.Toolbar.ActualHeight * scale);
        int bottomReserve = (int)Math.Round(
            (_ui.StatusBarHost.ActualHeight + _ui.TimelineHost.ActualHeight + _ui.PlaybackBar.ActualHeight) * scale);
        int panelReserve = _ui.EditPanel.Visibility == Visibility.Visible ? (int)Math.Round(_ui.EditPanel.ActualWidth * scale) : 0;
        Win32.PositionChild(mpv, 0, top, Math.Max(1, client.Right - panelReserve), client.Bottom - top - bottomReserve);
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}
