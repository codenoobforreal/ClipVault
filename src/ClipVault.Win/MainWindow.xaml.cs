using System.ComponentModel;
using System.Diagnostics;
using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.ViewModels;
using ClipVault.Win.Native;
using ClipVault.Win.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Core;

namespace ClipVault.Win;

/// <summary>
/// WinUI 3 应用外壳（Phase 1 第 1–3 块）：工具栏、媒体库/播放器视图切换、画质档位与代理、状态与通知、拖放、快捷键、路径配置接入与 Win2D 时间轴。
/// </summary>
public sealed partial class MainWindow : Window, IDisposable
{
    /// <summary>仅接受视频扩展名的本地文件（白名单唯一来源：VideoFormats）。</summary>
    internal static bool IsVideoPath(string? path) => VideoFormats.IsVideoPath(path);

    private readonly MainViewModel _vm = new();
    private readonly MediaTools _tools;
    private readonly LibraryIntake _intake;
    private readonly DispatcherQueue _dispatcher;
    private ProxyService _proxyService;
    private readonly PlaybackSourceMachine _source;
    private string? _startupFile;
    private bool _startEdit;
    private bool _suppressQualityEvents;
    private bool _closing;
    private bool _systemFallbackAttempted;
    private IntPtr _mainHwnd;
    private IntPtr _mpvHwnd;
    private MpvPlayer? _player;
    private KeyframeSession? _keyframeSession;
    private long? _currentEntryId;
    private MediaInfo? _mediaInfo;
    private bool _syncingVolume;
    private int _volumeSaveGen;

    public MainWindow()
    {
        InitializeComponent();
        _tools = AppServices.Tools;
        _intake = new LibraryIntake(AppServices.Library, _tools.FfprobePath);
        _proxyService = new ProxyService(_tools.FfmpegPath);
        _source = new PlaybackSourceMachine(new PlaybackSourceHost(this), () => _proxyService, _tools.FfmpegPath);
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _edit = new EditWorkspace(_vm, new EditWorkspaceUi(this), _tools.FfmpegPath, _tools.FfprobePath);
        SegmentList.ItemsSource = _vm.Segments;
        Timeline.ScrubStarted += HandleTimelineScrubStarted;
        Timeline.ScrubPreview += HandleTimelineScrubPreview;
        Timeline.ScrubCompleted += HandleTimelineScrubCompleted;
        Timeline.ZoomChanged += HandleTimelineZoomChanged;
        Timeline.SegmentClicked += HandleTimelineSegmentClicked;
        var savedConfig = AppServices.Config;
        _vm.VolumePercent = savedConfig.VolumePercent;
        _vm.IsMuted = savedConfig.Muted;
        ParseCommandLine(Program.RawArgs);
        try
        {
            // AppWindow.Resize 使用物理像素：按主窗口 DPI 缩放，避免高 DPI 下窗口偏小
            double scale = Win32.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
            if (scale <= 0) scale = 1.0;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(
                (int)Math.Round(1200 * scale), (int)Math.Round(760 * scale)));
        }
        catch
        {
            // 无 AppWindow 时忽略（正常桌面会话不会走到）
        }

        _vm.PropertyChanged += OnVmPropertyChanged;
        if (AppServices.LibraryError.Length == 0)
        {
            // 只挂接存储；首次进入媒体库时异步加载，避免构造期在 UI 线程扫描文件状态
            LibraryView.Workspace.AttachStore(AppServices.Library);
        }
        LibraryView.BackToPlayerRequested += ShowPlayerView;
        LibraryView.OpenInPlayerRequested += entry => Observe(OpenEntryInPlayerAsync(entry), "open entry");
        LibraryView.EditRequested += entry => Observe(OpenEntryInEditorAsync(entry), "open entry editor");
        LibraryView.SystemOpenRequested += OpenEntryWithSystemPlayer;
        InitQualityOptions();
        var problems = new List<string>(_tools.Problems);
        if (AppServices.LibraryError.Length > 0)
        {
            problems.Add(AppServices.LibraryError);
        }
        _vm.ReportBlockingNotice(string.Join("；", problems));
        _vm.ReportStatus("点击「打开视频」或将视频文件拖入窗口");
        ApplyVmState();

        AddAccelerator(Windows.System.VirtualKey.O, Windows.System.VirtualKeyModifiers.Control, () => _ = PickAndOpenAsync());
        AddAccelerator(Windows.System.VirtualKey.L, Windows.System.VirtualKeyModifiers.Control, ToggleLibraryView);
        AddAccelerator(Windows.System.VirtualKey.S, Windows.System.VirtualKeyModifiers.Control, OnCtrlS);
        AddAccelerator(Windows.System.VirtualKey.E,
            Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift, OnCtrlShiftE);
        AddAccelerator(Windows.System.VirtualKey.E, Windows.System.VirtualKeyModifiers.Control, OnCtrlE);
        AddAccelerator(Windows.System.VirtualKey.Z, Windows.System.VirtualKeyModifiers.Control, OnCtrlZ);
        AddAccelerator(Windows.System.VirtualKey.Y, Windows.System.VirtualKeyModifiers.Control, OnCtrlY);
        AddPlayerAccelerator(Windows.System.VirtualKey.Space, TogglePlayPause);
        AddPlayerAccelerator(Windows.System.VirtualKey.Left, () => HandleRelativeSeek(-AppServices.Config.SeekStepSeconds));
        AddPlayerAccelerator(Windows.System.VirtualKey.Right, () => HandleRelativeSeek(AppServices.Config.SeekStepSeconds));
        Root.PreviewKeyDown += OnRootPreviewKeyDown;

        Root.Loaded += OnRootLoaded;
        Root.SizeChanged += (_, _) => RepositionChild();
        Toolbar.SizeChanged += (_, _) => RepositionChild();
        TimelineHost.SizeChanged += (_, _) => RepositionChild();
        EditPanel.SizeChanged += (_, _) => RepositionChild();
        PlaybackBar.SizeChanged += (_, _) => RepositionChild();
        StatusBarHost.SizeChanged += (_, _) => RepositionChild();
        AppWindow.Changed += (_, _) =>
        {
            // AppWindow.Changed 不保证在 UI 线程触发；访问 XAML 控件前切回 UI 线程
            if (_dispatcher.HasThreadAccess) RepositionChild();
            else _dispatcher.TryEnqueue(RepositionChild);
        };
        Root.DragOver += OnDragOver;
        Root.Drop += OnDrop;
        Closed += OnClosed;
    }

    // ---------------------------------------------------------------- 启动参数与初始化

    private void ParseCommandLine(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (TryParseValueFlag(args, ref i, "--selftest", out string? selftest))
            {
                _selfTestVideo = selftest;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-report", out string? selftestReport))
            {
                _selfTestReportPath = selftestReport;
                continue;
            }
            if (a == "--selftest-proxy-failure")
            {
                _selfTestProxyFailure = true;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-library", out string? selftestLibrary))
            {
                _selfTestLibraryVideo = selftestLibrary;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-m2", out string? selftestM2))
            {
                _selfTestM2Video = selftestM2;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-m3", out string? selftestM3))
            {
                _selfTestM3Video = selftestM3;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-m4", out string? selftestM4))
            {
                _selfTestM4Video = selftestM4;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-m5", out string? selftestM5))
            {
                _selfTestM5Video = selftestM5;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-media", out string? selftestMedia))
            {
                _selfTestMediaVideo = selftestMedia;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-eof", out string? selftestEof))
            {
                _selfTestEofVideo = selftestEof;
                continue;
            }
            if (a == "--selftest-m5-count" && i + 1 < args.Length && int.TryParse(args[++i], out int m5Count))
            {
                _selfTestM5Count = m5Count;
                continue;
            }
            if (TryParseValueFlag(args, ref i, "--selftest-proxy-height", out string? proxyHeightText)
                && int.TryParse(proxyHeightText, out int proxyHeight))
            {
                _selfTestProxyHeight = proxyHeight is 480 or 720 or 1080 ? proxyHeight : 720;
                continue;
            }
            if (a == "--start-edit")
            {
                _startEdit = true;
                continue;
            }
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }
            if (_startupFile is null && File.Exists(a))
            {
                _startupFile = Path.GetFullPath(a);
            }
        }
    }

    /// <summary>解析「--flag value」与「--flag=value」两种传参形式；命中时推进索引。</summary>
    private static bool TryParseValueFlag(string[] args, ref int index, string flag, out string? value)
    {
        string a = args[index];
        if (a == flag && index + 1 < args.Length)
        {
            value = args[++index];
            return true;
        }
        if (a.StartsWith(flag + "=", StringComparison.Ordinal))
        {
            value = a[(flag.Length + 1)..];
            return true;
        }
        value = null;
        return false;
    }

    private void InitQualityOptions()
    {
        _vm.QualityOptions = new List<QualityOption>
        {
            new("source", "原始（原片 · 硬解）"),
            new("1080p", "代理 1080p"),
            new("720p", "代理 720p"),
            new("480p", "代理 480p"),
        };
        _suppressQualityEvents = true;
        try
        {
            QualityBox.Items.Clear();
            int selectedIndex = 0;
            for (int i = 0; i < _vm.QualityOptions.Count; i++)
            {
                QualityOption opt = _vm.QualityOptions[i];
                QualityBox.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt });
                if (opt.Key == AppServices.Config.DefaultQuality)
                {
                    selectedIndex = i;
                }
            }
            _vm.SelectedQuality = _vm.QualityOptions[selectedIndex];
            QualityBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _suppressQualityEvents = false;
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        Observe(InitializeShellAsync(), "shell init");
    }

    private async Task InitializeShellAsync()
    {
        await EnsureMainHwndAsync();
        await WaitUntilAsync(() => Toolbar.ActualHeight > 0, 3000);
        if (TryDispatchSelfTest())
        {
            return;
        }
        if (_startupFile is not null)
        {
            ShowPlayerView();
            await OpenWhenReadyAsync(_startupFile);
            if (_startEdit)
            {
                await WaitUntilAsync(
                    () => _vm.HasFile && _player is not null && PathEquals(_player.CurrentPath, Path.GetFullPath(_startupFile)),
                    15000, 30);
                if (_vm.HasFile)
                {
                    await EnterEditModeAsync();
                }
            }
        }
        else
        {
            ShowLibraryView();
        }
        DiagLog.Write($"win shell ready: root={AppPaths.Root}; ffmpeg={_tools.FfmpegPath}; libmpv={_tools.LibmpvPath}");
    }

    // ---------------------------------------------------------------- 视图模型 → 控件

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (_closing)
        {
            return;
        }
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.StatusText):
                if (StatusTextBlock is not null)
                {
                    StatusTextBlock.Text = _vm.StatusText;
                }
                break;
            case nameof(MainViewModel.NoticeText):
            case nameof(MainViewModel.HasNotice):
                if (NoticeTextBlock is not null)
                {
                    NoticeTextBlock.Text = _vm.NoticeText;
                    NoticeTextBlock.Visibility = _vm.HasNotice ? Visibility.Visible : Visibility.Collapsed;
                }
                break;
            case nameof(MainViewModel.ProxyStatusText):
                if (ProxyStatusTextBlock is not null)
                {
                    ProxyStatusTextBlock.Text = _vm.ProxyStatusText;
                }
                break;
            case nameof(MainViewModel.PlayPauseLabel):
                if (PlayPauseButton is not null)
                {
                    PlayPauseButton.Content = _vm.PlayPauseLabel;
                }
                break;
            case nameof(MainViewModel.HasFile):
                if (PlayPauseButton is not null)
                {
                    PlayPauseButton.IsEnabled = _vm.HasFile;
                }
                break;
            case nameof(MainViewModel.TimeText):
                if (TimeTextBlock is not null)
                {
                    TimeTextBlock.Text = _vm.TimeText;
                }
                break;
            case nameof(MainViewModel.PlaybackBadge):
                if (PlaybackBadgeTextBlock is not null)
                {
                    PlaybackBadgeTextBlock.Text = _vm.PlaybackBadge;
                }
                break;
            case nameof(MainViewModel.MediaInfoText):
                if (MediaInfoTextBlock is not null)
                {
                    MediaInfoTextBlock.Text = _vm.MediaInfoText;
                }
                break;
            case nameof(MainViewModel.EditButtonLabel):
                if (EditToggleButton is not null)
                {
                    EditToggleButton.Content = _vm.EditButtonLabel;
                }
                break;
            case nameof(MainViewModel.DurationSeconds):
                if (Timeline is not null)
                {
                    Timeline.Duration = _vm.DurationSeconds;
                }
                break;
            case nameof(MainViewModel.PositionSeconds):
                if (Timeline is not null)
                {
                    Timeline.Position = _vm.PositionSeconds;
                }
                break;
            case nameof(MainViewModel.Keyframes):
                if (Timeline is not null)
                {
                    Timeline.Keyframes = _vm.Keyframes;
                }
                break;
            case nameof(MainViewModel.IsEditing):
            case nameof(MainViewModel.KeyframesReady):
            case nameof(MainViewModel.EditSourceText):
            case nameof(MainViewModel.EditKeyframeText):
            case nameof(MainViewModel.EditStartText):
            case nameof(MainViewModel.EditEndText):
            case nameof(MainViewModel.EditModeText):
            case nameof(MainViewModel.EditMessage):
            case nameof(MainViewModel.HasEditMessage):
            case nameof(MainViewModel.EditMessageSeverity):
            case nameof(MainViewModel.CanUndo):
            case nameof(MainViewModel.CanRedo):
            case nameof(MainViewModel.UndoLabel):
            case nameof(MainViewModel.RedoLabel):
            case nameof(MainViewModel.SegmentCountText):
            case nameof(MainViewModel.HasSegments):
            case nameof(MainViewModel.SelectedSegment):
            case nameof(MainViewModel.IsExporting):
            case nameof(MainViewModel.ExportProgress):
            case nameof(MainViewModel.ExportProgressText):
            case nameof(MainViewModel.ExportStatusText):
                SyncEditState();
                break;
            case nameof(MainViewModel.VolumeText):
            case nameof(MainViewModel.IsEffectivelyMuted):
            case nameof(MainViewModel.MuteTooltip):
                SyncVolumeUi();
                break;
        }
    }

    private void ApplyVmState()
    {
        StatusTextBlock.Text = _vm.StatusText;
        NoticeTextBlock.Text = _vm.NoticeText;
        NoticeTextBlock.Visibility = _vm.HasNotice ? Visibility.Visible : Visibility.Collapsed;
        ProxyStatusTextBlock.Text = _vm.ProxyStatusText;
        PlayPauseButton.Content = _vm.PlayPauseLabel;
        PlayPauseButton.IsEnabled = _vm.HasFile;
        TimeTextBlock.Text = _vm.TimeText;
        PlaybackBadgeTextBlock.Text = _vm.PlaybackBadge;
        MediaInfoTextBlock.Text = _vm.MediaInfoText;
        EditToggleButton.Content = _vm.EditButtonLabel;
        Timeline.Duration = _vm.DurationSeconds;
        Timeline.Position = _vm.PositionSeconds;
        Timeline.Keyframes = _vm.Keyframes;
        Timeline.ShowKeyframes = _edit.IsEditing || _editAwaitingVideo;
        SyncEditState();
        SyncVolumeUi();
    }

    // ---------------------------------------------------------------- 快捷键

    private void AddAccelerator(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            action();
            args.Handled = true;
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private void AddPlayerAccelerator(Windows.System.VirtualKey key, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key };
        accelerator.Invoked += (_, args) =>
        {
            if (IsTextInputFocused() || QualityBox.IsDropDownOpen)
            {
                return;
            }
            if (PlayerRoot.Visibility != Visibility.Visible || _player is null || !_vm.HasFile)
            {
                return;
            }
            action();
            args.Handled = true;
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private bool IsTextInputFocused()
    {
        if (Root.XamlRoot is null)
        {
            return false;
        }
        return FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox;
    }

    private void OnCtrlS()
    {
        if (LibraryRoot.Visibility == Visibility.Visible)
        {
            Observe(LibraryView.Workspace.SaveSelectedMetadataAsync(), "save metadata");
        }
    }

    // ---------------------------------------------------------------- 视图切换

    private void ShowPlayerView()
    {
        LibraryRoot.Visibility = Visibility.Collapsed;
        PlayerRoot.Visibility = Visibility.Visible;
        if (_mpvHwnd != IntPtr.Zero)
        {
            _ = Win32.ShowWindow(_mpvHwnd, 5);
        }
        RepositionChild();
    }

    private void ShowLibraryView()
    {
        if (_edit.IsEditing)
        {
            ExitEditMode();
        }
        if (_player is { IsInitialized: true } && !string.IsNullOrEmpty(_player.CurrentPath))
        {
            try
            {
                _player.SetPaused(true);
                ApplyPlaybackUi(true, _player.EofReached);
            }
            catch
            {
                // 切换视图时播放器已释放则忽略
            }
        }
        if (_mpvHwnd != IntPtr.Zero)
        {
            _ = Win32.ShowWindow(_mpvHwnd, 0);
        }
        PlayerRoot.Visibility = Visibility.Collapsed;
        LibraryRoot.Visibility = Visibility.Visible;
        Observe(RefreshLibraryAsync(), "library refresh");
    }

    private async Task RefreshLibraryAsync()
    {
        await LibraryView.Workspace.RefreshFromStoreAsync();
        DiagLog.Write($"library ready: entries={LibraryView.Workspace.ViewModel.Entries.Count}; root={AppPaths.Root}");
    }

    private void ToggleLibraryView()
    {
        if (LibraryRoot.Visibility == Visibility.Visible)
        {
            ShowPlayerView();
        }
        else
        {
            ShowLibraryView();
        }
    }

    private void OnShowLibraryClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ToggleLibraryView();
    }

    private void OnEditToggleClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ToggleEditMode();
    }

    // ---------------------------------------------------------------- 打开文件与拖放

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await PickAndOpenAsync();
    }

    private async Task PickAndOpenAsync()
    {
        try
        {
            string? path;
            if (PlayerFilePickerOverride is not null)
            {
                path = await PlayerFilePickerOverride();
            }
            else
            {
                var picker = CreatePicker();
                var file = await picker.PickSingleFileAsync();
                path = file?.Path;
            }
            if (!string.IsNullOrEmpty(path))
            {
                await OpenWhenReadyAsync(path!);
            }
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("打开文件失败：" + ex.Message);
        }
    }

    private Windows.Storage.Pickers.FileOpenPicker CreatePicker()
    {
        if (_mainHwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("主窗口句柄尚未就绪");
        }
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _mainHwnd);
        foreach (string ext in VideoFormats.Extensions)
        {
            picker.FileTypeFilter.Add(ext);
        }
        return picker;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        _ = sender;
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "打开视频";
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
            var paths = new List<string>();
            foreach (var item in items)
            {
                // 只收视频文件：非视频（.exe/.bat/.lnk 等）不得进入打开与系统播放器兜底链路
                if (item is Windows.Storage.StorageFile file && file.Path.Length > 0 && IsVideoPath(file.Path))
                {
                    paths.Add(file.Path);
                }
            }
            await HandleDroppedPathsAsync(paths);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("拖放处理失败：" + ex.Message);
        }
    }

    /// <summary>拖放落点处理器：取首个本地视频路径在播放器中打开（OnDrop 与自测共用）。</summary>
    private async Task HandleDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        var videos = paths.Where(IsVideoPath).ToList();
        if (videos.Count == 0)
        {
            _vm.ReportStatus("仅支持拖入视频文件（" + string.Join("、", VideoFormats.Extensions) + "）");
            return;
        }
        if (paths.Count > videos.Count)
        {
            _vm.ReportStatus("已忽略非视频文件，仅打开首个视频：" + Path.GetFileName(videos[0]));
        }
        await OpenWhenReadyAsync(videos[0]);
    }

    private async Task OpenWhenReadyAsync(string path)
    {
        ShowPlayerView();
        // 空剪辑态下拖入/打开视频：HasFile 在 mpv 文件加载完成后才置位，必须等加载完成再自动进入剪辑会话
        bool enterEditAfterOpen = _editAwaitingVideo;
        long seqBefore = _source.FileLoadedSeq;
        if (await EnsureMpvAsync())
        {
            await OpenFileAsync(path);
            if (enterEditAfterOpen && _editAwaitingVideo)
            {
                bool loaded = await WaitUntilAsync(
                    () => _source.FileLoadedSeq > seqBefore
                          && _vm.HasFile
                          && _player is not null
                          && PathEquals(_player.CurrentPath, Path.GetFullPath(path))
                          && PathEquals(_source.LastLoadedPath, Path.GetFullPath(path)),
                    15000, 30);
                if (loaded && _editAwaitingVideo)
                {
                    await EnterEditModeAsync();
                }
                else if (_editAwaitingVideo)
                {
                    _vm.ReportStatus("视频已打开但加载未完成，请稍后点击「剪辑」进入剪辑台");
                }
            }
        }
        else
        {
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
        }
    }

    private async Task OpenFileAsync(string path)
    {
        if (_closing)
        {
            return;
        }
        if (!IsVideoPath(path))
        {
            _vm.ReportStatus("不支持的文件类型：" + Path.GetFileName(path));
            return;
        }
        if (_edit.IsEditing)
        {
            ExitEditMode();
        }
        _systemFallbackAttempted = false;
        if (_player is not { IsInitialized: true })
        {
            _vm.ReportStatus(_tools.LibmpvPath.Length == 0
                ? "未找到 libmpv-2.dll，无法播放（请检查 runtime/libmpv/win-x64 或 config.json）"
                : "播放器尚未就绪，请稍后重试");
            return;
        }
        if (!File.Exists(path))
        {
            _vm.ReportStatus("文件不存在：" + path);
            return;
        }
        path = Path.GetFullPath(path);

        int seq = _source.BeginOpen();
        _vm.ReportStatus($"正在读取媒体信息：{Path.GetFileName(path)}");

        MediaInfo? info = null;
        string fp = "";
        _currentEntryId = null;
        try
        {
            var outcome = await _intake.IngestAsync(new[] { path });
            var item = outcome.Items.Count > 0 ? outcome.Items[0] : null;
            if (item != null)
            {
                info = item.MediaInfo;
                fp = item.Fingerprint;
                if (item.Ingested)
                {
                    _currentEntryId = item.EntryId;
                    DiagLog.Write($"shell open ingest {(item.Created ? "created" : "existing")}: id={item.EntryId} path={path}");
                }
                else
                {
                    DiagLog.Write("shell open ingest skipped: " + (item.Error.Length > 0 ? item.Error : path));
                }
            }
        }
        catch (Exception ex)
        {
            DiagLog.Write("shell open ingest failed: " + ex.Message);
        }
        if (string.IsNullOrEmpty(fp))
        {
            // 内容指纹计算失败仍允许播放：仅为代理命名提供兜底标识，本次不入库
            try
            {
                fp = $"size{new FileInfo(path).Length:x}";
            }
            catch
            {
                fp = $"size{path.Length:x}";
            }
        }
        if (!_source.IsCurrentOpen(seq) || _closing)
        {
            return;
        }

        _mediaInfo = info;
        double duration = info?.Duration ?? 0;
        _source.SetOpenedMedia(path, fp, duration, info?.Video?.Height ?? 0);

        _vm.ResetForNewFile(duration);
        _vm.MediaInfoText = MediaProbe.BuildSummary(info);
        _vm.ReportStatus($"正在加载：{Path.GetFileName(path)}");
        UpdatePlaybackBadge();

        _source.LoadOriginal();
        FocusPlayerSurface();
    }

    /// <summary>
    /// 打开文件后把键盘焦点从工具栏按钮移到播放区域（时间轴）：
    /// 空间键等播放快捷键不再被仍持有焦点的「打开视频」按钮截走。
    /// </summary>
    private void FocusPlayerSurface()
    {
        try
        {
            Timeline.Focus(FocusState.Programmatic);
        }
        catch
        {
            // 焦点切换失败不影响播放；空格键仍由 Root.PreviewKeyDown 兜底
        }
    }

    /// <summary>打开设置窗口；保存后写回 config.json 并热更新缓存参数（工具路径与默认画质下次启动生效）。</summary>
    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_mainHwnd == IntPtr.Zero)
        {
            return;
        }
        try
        {
            var updated = await SettingsDialog.ShowAsync(
                _mainHwnd,
                AppServices.Config,
                AppServices.Keyframes.Count(),
                () =>
                {
                    AppServices.Keyframes.Clear();
                    return AppServices.Keyframes.Count();
                });
            if (updated is not null)
            {
                ApplySettings(updated);
            }
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("打开设置失败：" + ex.Message);
            DiagLog.Write("settings dialog failed: " + ex);
        }
    }

    private void ApplySettings(AppConfig updated)
    {
        var cfg = AppServices.Config;
        cfg.FfmpegPath = updated.FfmpegPath;
        cfg.FfprobePath = updated.FfprobePath;
        cfg.LibmpvPath = updated.LibmpvPath;
        cfg.DefaultQuality = updated.DefaultQuality;
        cfg.KeyframeWindowSeconds = updated.KeyframeWindowSeconds;
        cfg.KeyframeThreads = updated.KeyframeThreads;
        cfg.KeyframeCacheCapacity = updated.KeyframeCacheCapacity;
        cfg.KeyframeCacheTtlDays = updated.KeyframeCacheTtlDays;
        cfg.SeekStepSeconds = updated.SeekStepSeconds;
        cfg.ShowThumbnails = updated.ShowThumbnails;
        cfg.ShowWaveform = updated.ShowWaveform;
        cfg.Normalize();
        bool saved = cfg.TrySave(AppPaths.ConfigPath);
        AppServices.Keyframes.ApplySettings(cfg.KeyframeCacheCapacity, cfg.KeyframeCacheTtlDays);
        ApplyEditDisplayFromConfig();
        _vm.ReportStatus(saved
            ? "设置已保存（关键帧/缓存/快进步长/剪辑台缩略图与声波开关立即生效；默认画质与工具路径下次启动生效）"
            : "设置已应用，但写入 config.json 失败（只读介质？）");
        DiagLog.Write($"settings saved={saved}: window={cfg.KeyframeWindowSeconds}s threads={cfg.KeyframeThreads} cache={cfg.KeyframeCacheCapacity}/{cfg.KeyframeCacheTtlDays}d seek={cfg.SeekStepSeconds}s quality={cfg.DefaultQuality} thumbnails={cfg.ShowThumbnails} waveform={cfg.ShowWaveform}");
    }

    /// <summary>播放头移动/跳转时请求解析其附近窗口；已覆盖或已完成时内部直接忽略。</summary>
    private void RequestKeyframeWindow(double seconds)
    {
        _keyframeSession?.RequestWindow(seconds);
    }

    /// <summary>
    /// 播放器视图内键盘快捷键统一入口（在路由到聚焦控件之前拦截）：
    ///  - 空格：播放/暂停（焦点在按钮自身时交给按钮原生处理，避免双触发）
    ///  - M：静音开关；↑/↓：音量 ±5%（焦点在滑块/列表/下拉/文本框时让位给控件自身）
    ///  - 剪辑台内：I 设起点、O 设终点、Esc 取消选中/待定起点、Delete 删除选中片段
    /// 文本框输入与画质下拉展开时一律让位。
    /// </summary>
    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        _ = sender;
        if (IsTextInputFocused() || QualityBox.IsDropDownOpen)
        {
            return;
        }
        if (PlayerRoot.Visibility != Visibility.Visible || _player is null || !_vm.HasFile)
        {
            return;
        }
        if (e.Key == Windows.System.VirtualKey.Space)
        {
            if (Root.XamlRoot is not null && ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), PlayPauseButton))
            {
                return;
            }
            TogglePlayPause();
            e.Handled = true;
            return;
        }
        bool ctrl = IsKeyDown(Windows.System.VirtualKey.Control);
        bool alt = IsKeyDown(Windows.System.VirtualKey.Menu);
        if (alt || ctrl)
        {
            return;
        }
        switch (e.Key)
        {
            case Windows.System.VirtualKey.M:
                ToggleMute();
                e.Handled = true;
                return;
            case Windows.System.VirtualKey.Up:
            case Windows.System.VirtualKey.Down:
                if (IsVolumeStepBlockedByFocus())
                {
                    return;
                }
                StepVolume(e.Key == Windows.System.VirtualKey.Up ? 5 : -5);
                e.Handled = true;
                return;
        }
        if (!_edit.IsEditing)
        {
            return;
        }
        switch (e.Key)
        {
            case Windows.System.VirtualKey.I:
                if (!_vm.IsExporting)
                {
                    _edit.SetStartFromPlayhead();
                }
                e.Handled = true;
                return;
            case Windows.System.VirtualKey.O:
                if (!_vm.IsExporting)
                {
                    _edit.SetEndFromPlayhead();
                }
                e.Handled = true;
                return;
            case Windows.System.VirtualKey.Escape:
                if (_edit.ClearSelection())
                {
                    e.Handled = true;
                }
                return;
            case Windows.System.VirtualKey.Delete:
                if (!_vm.IsExporting)
                {
                    _edit.RemoveSelectedSegment();
                }
                e.Handled = true;
                return;
            case Windows.System.VirtualKey.S:
                if (!_vm.IsExporting)
                {
                    _edit.SplitAtPlayhead();
                }
                e.Handled = true;
                return;
        }
    }

    private static bool IsKeyDown(Windows.System.VirtualKey key)
        => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    /// <summary>焦点在滑块 / 列表 / 下拉 / 滚动条时 ↑/↓ 让位给控件自身（否则会抢走列表导航与滑块调节）。</summary>
    private bool IsVolumeStepBlockedByFocus()
    {
        if (Root.XamlRoot is null)
        {
            return false;
        }
        object? focused = FocusManager.GetFocusedElement(Root.XamlRoot);
        return focused is Slider or ListView or ListViewItem or ComboBox or TextBox or ScrollBar;
    }

    // ---------------------------------------------------------------- 监听音量（播放与剪辑共用）

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ToggleMute();
    }

    private void OnVolumeSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _ = sender;
        if (_syncingVolume)
        {
            return;
        }
        SetVolumePercent((int)Math.Round(e.NewValue), persist: true);
    }

    private void ToggleMute() => SetMuted(!_vm.IsMuted);

    private void SetMuted(bool muted)
    {
        _vm.IsMuted = muted;
        _player?.SetMute(muted);
        SyncVolumeUi();
        PersistVolumeSoon();
        DiagLog.Write($"volume mute={muted}");
    }

    private void SetVolumePercent(int percent, bool persist)
    {
        percent = Math.Clamp(percent, 0, 100);
        _vm.VolumePercent = percent;
        _player?.SetVolume(percent);
        SyncVolumeUi();
        if (persist)
        {
            PersistVolumeSoon();
        }
        DiagLog.Write($"volume percent={percent}");
    }

    private void StepVolume(int delta)
    {
        int current = (int)Math.Round(_vm.VolumePercent);
        int next = Math.Clamp(current + delta, 0, 100);
        if (next == current)
        {
            return;
        }
        SetVolumePercent(next, persist: true);
    }

    /// <summary>把 VM 音量状态同步到播放条控件（滑块、百分比、静音按钮图标与提示）。</summary>
    private void SyncVolumeUi()
    {
        if (VolumeSlider is null || _syncingVolume)
        {
            return;
        }
        _syncingVolume = true;
        try
        {
            double v = Math.Round(_vm.VolumePercent);
            if (Math.Abs(VolumeSlider.Value - v) > 0.01)
            {
                VolumeSlider.Value = v;
            }
            VolumeTextBlock.Text = _vm.VolumeText;
            bool muted = _vm.IsEffectivelyMuted;
            if (MuteButton.IsChecked != muted)
            {
                MuteButton.IsChecked = muted;
            }
            string glyph = muted ? "\uE74F" : "\uE767";
            if (MuteIcon.Text != glyph)
            {
                MuteIcon.Text = glyph;
            }
            ToolTipService.SetToolTip(MuteButton, _vm.MuteTooltip);
            AutomationProperties.SetName(MuteButton, _vm.MuteTooltip);
        }
        finally
        {
            _syncingVolume = false;
        }
    }

    /// <summary>音量/静音变更防抖 400ms 后写入 config.json（滑块拖动过程中不反复写盘）。</summary>
    private void PersistVolumeSoon()
    {
        int gen = ++_volumeSaveGen;
        _ = PersistVolumeAfterAsync(gen);
    }

    private async Task PersistVolumeAfterAsync(int generation)
    {
        try
        {
            await Task.Delay(400);
        }
        catch
        {
            // 忽略
        }
        if (generation != _volumeSaveGen || _closing)
        {
            return;
        }
        var cfg = AppServices.Config;
        cfg.VolumePercent = (int)Math.Round(_vm.VolumePercent);
        cfg.Muted = _vm.IsMuted;
        bool saved = cfg.TrySave(AppPaths.ConfigPath);
        DiagLog.Write($"volume saved={saved} percent={cfg.VolumePercent} muted={cfg.Muted}");
    }

    // ---------------------------------------------------------------- 媒体库条目 → 播放器 / 系统播放器

    private async Task OpenEntryInPlayerAsync(LibraryEntry entry)
    {
        ShowPlayerView();
        if (await EnsureMpvAsync())
        {
            await OpenFileAsync(entry.FilePath);
        }
        else
        {
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
        }
    }

    private void OpenEntryWithSystemPlayer(LibraryEntry entry)
    {
        LastSystemPlayerProcess = null;
        if (!IsVideoPath(entry.FilePath))
        {
            LibraryView.Workspace.SetDetailMessage("仅支持用系统播放器打开视频文件：" + entry.FilePath);
            return;
        }
        string? err = SystemPlayer.Open(entry.FilePath, null, p => LastSystemPlayerProcess = p);
        if (err is null)
        {
            LibraryView.Workspace.SetDetailMessage("");
            LibraryView.Workspace.SetStatus($"已用系统默认播放器打开：{Path.GetFileName(entry.FilePath)}");
        }
        else
        {
            LibraryView.Workspace.SetDetailMessage("系统播放器打开失败：" + err);
        }
    }

    // ---------------------------------------------------------------- mpv 宿主与播放控制

    private async Task<IntPtr> EnsureMainHwndAsync()
    {
        for (int i = 0; i < 200; i++)
        {
            IntPtr handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (handle != IntPtr.Zero)
            {
                _mainHwnd = handle;
                LibraryView.OwnerHwnd = handle;
                return handle;
            }
            // 固定等待：等待 WinUI 3 顶层窗口句柄创建
            await Task.Delay(15);
        }
        return IntPtr.Zero;
    }

    private async Task<bool> EnsureMpvAsync()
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
        if (_tools.LibmpvPath.Length == 0)
        {
            return false;
        }
        try
        {
            MpvNative.RegisterResolver(_tools.LibmpvPath);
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
            WirePlayerEvents(player);
            player.Initialize(child);
            player.SetVolume((int)Math.Round(_vm.VolumePercent));
            player.SetMute(_vm.IsMuted);
            _player = player;
            _source.Player = player;
            RepositionChild();
            // libmpv 嵌入模式会把自己的子窗口设为 WS_DISABLED，Windows 会把悬停在该区域的指针显示为忙碌转圈；
            // 子窗口在首个文件开始加载后才由 mpv 创建：不阻塞打开流程，后台等它出现后重新启用，
            // 让 mpv 自己处理指针（箭头 / 播放时自动隐藏）。mpv 已禁用输入绑定，且点击不会夺走焦点。
            _ = EnableMpvChildWhenReadyAsync(child);
            DiagLog.Write($"win mpv initialized: clientApi={player.ApiVersionText}, hwnd=0x{child.ToInt64():X}");
            return true;
        }
        catch (Exception ex)
        {
            DiagLog.Write("win mpv init failed: " + ex);
            _vm.ReportStatus("播放器初始化失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>等待 mpv 嵌入子窗口创建后重新启用（消除悬停视频区的系统忙碌转圈），只执行一次，不阻塞播放。</summary>
    private async Task EnableMpvChildWhenReadyAsync(IntPtr host)
    {
        try
        {
            for (int i = 0; i < 300 && !_closing; i++)
            {
                if (host != _mpvHwnd)
                {
                    return;
                }
                IntPtr mpvChild = Win32.FindChildWindow(host, "mpv");
                if (mpvChild != IntPtr.Zero)
                {
                    bool ok = Win32.EnableWindow(mpvChild, true);
                    DiagLog.Write($"win mpv child enabled: hwnd=0x{mpvChild.ToInt64():X} ok={ok}");
                    return;
                }
                await Task.Delay(20);
            }
            if (!_closing) DiagLog.Write("win mpv child not found within wait window");
        }
        catch (Exception ex)
        {
            DiagLog.Write("win mpv child enable failed: " + ex.Message);
        }
    }

    private void RepositionChild()
    {
        if (_mainHwnd == IntPtr.Zero || _mpvHwnd == IntPtr.Zero)
        {
            return;
        }
        if (PlayerRoot.Visibility != Visibility.Visible)
        {
            return;
        }
        if (!Win32.GetClientRect(_mainHwnd, out var client) || client.Right <= 0 || client.Bottom <= 0)
        {
            return;
        }
        // 不用 TransformToVisual(null)（WinUI 3 会抛 0x8000FFFF）：客户区 + 工具栏/底部各栏（时间轴、播控、状态栏）实际高度 × DPI 算子窗口矩形
        double scale = Win32.GetDpiForWindow(_mainHwnd) / 96.0;
        int top = (int)Math.Round(Toolbar.ActualHeight * scale);
        int bottomReserve = (int)Math.Round((StatusBarHost.ActualHeight + TimelineHost.ActualHeight + PlaybackBar.ActualHeight) * scale);
        int panelReserve = EditPanel.Visibility == Visibility.Visible ? (int)Math.Round(EditPanel.ActualWidth * scale) : 0;
        Win32.PositionChild(_mpvHwnd, 0, top, Math.Max(1, client.Right - panelReserve), client.Bottom - top - bottomReserve);
    }

    private void WirePlayerEvents(MpvPlayer player)
    {
        player.FileLoaded += _ => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player)) return;
            _source.OnFileLoaded();
        });
        player.FileLoadFailed += message => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player)) return;
            OnFileLoadFailed(message);
        });
        player.PositionChanged += seconds => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player)) return;
            if (_vm.IsEnded && player.EofReached)
            {
                // 片尾停帧时保持进度条与时间显示在完整时长（mpv 最后一条 time-pos 常为 11.99）
                _vm.PositionSeconds = _source.Duration > 0 ? _source.Duration : seconds;
                RequestKeyframeWindow(_vm.PositionSeconds);
                return;
            }
            _vm.SetPosition(seconds);
            RequestKeyframeWindow(seconds);
        });
        player.DurationChanged += duration => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player)) return;
            if (_source.UpdateDurationIfUnset(duration))
            {
                _vm.DurationSeconds = duration;
            }
        });
        player.PausedChanged += paused => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player)) return;
            ApplyPlaybackUi(paused, player.EofReached);
        });
        player.EofChanged += eof => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player)) return;
            ApplyPlaybackUi(player.IsPaused, eof, eof && _source.Duration > 0 ? _source.Duration : null);
        });
        player.HwdecChanged += _ => _dispatcher.TryEnqueue(() =>
        {
            if (!_closing && ReferenceEquals(_player, player)) UpdatePlaybackBadge();
        });
        player.VideoCodecChanged += _ => _dispatcher.TryEnqueue(() =>
        {
            if (!_closing && ReferenceEquals(_player, player)) UpdatePlaybackBadge();
        });
        player.DimensionsChanged += _ => _dispatcher.TryEnqueue(() =>
        {
            if (!_closing && ReferenceEquals(_player, player)) UpdatePlaybackBadge();
        });
    }

    private void OnFileLoadFailed(string message)
    {
        if (_source.OnFileLoadFailed(message))
        {
            return;
        }
        _vm.HasFile = false;
        // libmpv 应用内播放失败：兜底用系统默认播放器打开原片（每次打开文件只尝试一次）
        if (!_systemFallbackAttempted && !_closing && _source.OriginalPath != null)
        {
            _systemFallbackAttempted = true;
            _ = TrySystemFallback(message);
            return;
        }
        _vm.ReportStatus("加载失败：" + message);
    }

    private bool TrySystemFallback(string reason, Action<string>? launcher = null, Action<Process>? started = null, string? pathOverride = null)
    {
        var path = pathOverride ?? _source.OriginalPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            _vm.ReportStatus($"应用内播放失败（{reason}），未找到原片，无法用系统播放器兜底");
            return false;
        }
        if (!IsVideoPath(path))
        {
            _vm.ReportStatus($"应用内播放失败（{reason}），非视频文件不调用系统播放器兜底：{Path.GetFileName(path)}");
            return false;
        }
        var err = SystemPlayer.Open(path, launcher ?? SystemOpenLauncherOverride, started);
        if (err != null)
        {
            _vm.ReportStatus($"应用内播放失败（{reason}），系统播放器兜底失败：{err}");
            DiagLog.Write($"system fallback failed: reason={reason} err={err}");
            return false;
        }
        _vm.ReportStatus($"应用内播放失败（{reason}），已用系统默认播放器打开：{Path.GetFileName(path)}");
        DiagLog.Write($"system player fallback: reason={reason} path={path}");
        return true;
    }

    private void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
    {
        _vm.ApplyPlaybackState(paused, ended, positionSeconds);
        UpdatePlaybackBadge();
    }

    private void UpdatePlaybackBadge()
    {
        if (_player is null || !_vm.HasFile)
        {
            _vm.PlaybackBadge = "";
            return;
        }
        var parts = new List<string> { _source.CurrentSourceLabel };
        long w = _player.VideoWidth, h = _player.VideoHeight;
        if (w > 0 && h > 0)
        {
            parts.Add($"{w}×{h}");
        }
        if (_player.VideoCodec.Length > 0)
        {
            parts.Add(ShortCodecName(_player.VideoCodec));
        }
        string hw = _player.HwdecCurrent;
        parts.Add(hw switch
        {
            "" => "解码信息…",
            "no" => "软件解码",
            _ => $"{hw.ToUpperInvariant()} 硬解",
        });
        if (_vm.IsEnded)
        {
            parts.Add("已播放完毕");
        }
        _vm.PlaybackBadge = string.Join(" · ", parts);
    }

    private static string ShortCodecName(string codec)
    {
        if (string.IsNullOrEmpty(codec)) return "";
        int idx = codec.IndexOf(" / ", StringComparison.Ordinal);
        if (idx > 0) codec = codec[..idx];
        idx = codec.IndexOf(" (", StringComparison.Ordinal);
        if (idx > 0) codec = codec[..idx];
        return codec.Trim();
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        TogglePlayPause();
    }

    private void TogglePlayPause()
    {
        if (_player is null || !_vm.HasFile)
        {
            return;
        }
        if (_player.IsPaused)
        {
            // 片尾重播判定同时看 eof-reached、界面结束态与近似片尾位置，避免属性事件先后竞争导致“点了没反应”
            bool atEnd = _player.EofReached || _vm.IsEnded
                         || (_source.Duration > 0 && _player.Position >= _source.Duration - 0.05);
            if (atEnd)
            {
                _player.SeekExact(0);
            }
            _player.SetPaused(false);
            ApplyPlaybackUi(false, false, atEnd ? 0 : null);
        }
        else
        {
            _player.SetPaused(true);
            ApplyPlaybackUi(true, false);
        }
    }

    private void HandleRelativeSeek(double delta)
    {
        if (_player is null || !_vm.HasFile)
        {
            return;
        }
        double target = _player.Position + delta;
        if (target < 0)
        {
            target = 0;
        }
        if (_source.Duration > 0 && target > _source.Duration - 0.05)
        {
            target = Math.Max(0, _source.Duration - 0.05);
        }
        MarkSeekedAwayFromEnd(target);
        RequestKeyframeWindow(target);
        _player.SeekExact(target);
    }

    private void MarkSeekedAwayFromEnd(double target)
    {
        if (!_vm.IsEnded && !_player!.EofReached)
        {
            return;
        }
        if (_source.Duration > 0 && target >= _source.Duration - 0.02)
        {
            return;
        }
        ApplyPlaybackUi(_player!.IsPaused, false);
    }

    // ---------------------------------------------------------------- 时间轴拖拽（与 Avalonia 版一致）

    private void HandleTimelineScrubStarted(double seconds)
    {
        if (_closing || _player == null || !_vm.HasFile)
        {
            return;
        }
        // 单击任意位置：精确 seek；播放页恢复播放，剪辑台保持暂停（暂停点进度条只 seek）
        MarkSeekedAwayFromEnd(seconds);
        RequestKeyframeWindow(seconds);
        _player.SeekExact(seconds);
        if (!_edit.IsEditing && (_player.IsPaused || _player.EofReached))
        {
            _player.SetPaused(false);
            ApplyPlaybackUi(false, _source.Duration > 0 && seconds >= _source.Duration - 0.02);
        }
    }

    private void HandleTimelineScrubPreview(double seconds)
    {
        if (_closing || _player == null || !_vm.HasFile)
        {
            return;
        }
        // 拖拽中：关键帧快速 seek
        MarkSeekedAwayFromEnd(seconds);
        _player.SeekKeyframe(seconds);
    }

    private void HandleTimelineScrubCompleted(double seconds)
    {
        if (_closing || _player == null || !_vm.HasFile)
        {
            return;
        }
        // 松手：精确 seek
        MarkSeekedAwayFromEnd(seconds);
        RequestKeyframeWindow(seconds);
        _player.SeekExact(seconds);
    }

    // ---------------------------------------------------------------- 画质档位与代理

    private void OnQualitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_suppressQualityEvents)
        {
            return;
        }
        if (QualityBox.SelectedItem is ComboBoxItem { Tag: QualityOption option })
        {
            _vm.SelectedQuality = option;
            _source.SelectQuality(option.Key);
        }
    }

    private void SetSelectedQualitySilently(string key)
    {
        var opt = _vm.QualityOptions.FirstOrDefault(o => o.Key == key);
        if (opt == null)
        {
            return;
        }
        _suppressQualityEvents = true;
        try
        {
            for (int i = 0; i < QualityBox.Items.Count; i++)
            {
                if (QualityBox.Items[i] is ComboBoxItem { Tag: QualityOption item } && item.Key == key)
                {
                    QualityBox.SelectedIndex = i;
                    break;
                }
            }
            _vm.SelectedQuality = opt;
        }
        finally
        {
            _suppressQualityEvents = false;
        }
    }

    // ---------------------------------------------------------------- 关闭清理

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _ = sender;
        _ = args;
        _closing = true;
        _source.CancelProxyJob();
        StopKeyframeSession();
        try
        {
            ExitEditMode();
        }
        catch
        {
            // 关闭阶段忽略剪辑台退出异常
        }
        Dispose();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        Timeline.Detach();
        var player = _player;
        _player = null;
        _source.Player = null;
        if (player is not null)
        {
            // 限时等待 mpv 销毁：实测“外部系统播放器刚被终止”的时序下 mpv_terminate_destroy 可能长期阻塞，
            // 超时后放弃等待（后台线程随进程退出回收），避免关闭时窗口“未响应”卡死。
            try
            {
                var disposeTask = Task.Run(() => player.Dispose());
                if (!disposeTask.Wait(TimeSpan.FromMilliseconds(1500)))
                {
                    DiagLog.Write("win closed: mpv dispose timed out (1500 ms); continue shutdown");
                    _ = disposeTask.ContinueWith(
                        t => DiagLog.Write("win closed: late mpv dispose failed: " + (t.Exception?.GetBaseException().Message ?? "faulted")),
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            catch (Exception ex)
            {
                DiagLog.Write("win closed: mpv dispose failed: " + ex.Message);
            }
        }
        if (_mpvHwnd != IntPtr.Zero)
        {
            _ = Win32.DestroyWindow(_mpvHwnd);
            _mpvHwnd = IntPtr.Zero;
        }
    }

    /// <summary>播放源状态机宿主适配器：把状态机回调接到窗口视图模型、画质下拉框与播控状态。</summary>
    private sealed class PlaybackSourceHost : IPlaybackSourceHost
    {
        private readonly MainWindow _w;
        public PlaybackSourceHost(MainWindow window) => _w = window;

        public bool IsClosing => _w._closing;
        public bool HasFile => _w._vm.HasFile;
        public string SelectedQualityKey => _w._vm.SelectedQuality?.Key ?? PlaybackSourceMachine.SourceKey;

        public void PostToUi(Action action) => _w._dispatcher.TryEnqueue(() => action());
        public void SetSelectedQualitySilently(string key) => _w.SetSelectedQualitySilently(key);
        public void SetProxyStatus(string text) => _w._vm.ReportProxyStatus(text);
        public void SetStatus(string text) => _w._vm.ReportStatus(text);
        public void SetHasFile(bool hasFile) => _w._vm.HasFile = hasFile;
        public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
            => _w.ApplyPlaybackUi(paused, ended, positionSeconds);
        public void RefreshPlaybackBadge() => _w.UpdatePlaybackBadge();
        public void Log(string message) => DiagLog.Write(message);
    }

    /// <summary>观察后台任务：失败时写入诊断日志，避免异常被静默丢弃。</summary>
    private static void Observe(Task task, string context)
    {
        _ = task.ContinueWith(
            t => DiagLog.Write($"{context}: " + (t.Exception?.GetBaseException().Message ?? "faulted")),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition())
                {
                    return true;
                }
            }
            catch
            {
                // 忽略瞬时异常
            }
            await Task.Delay(pollMs);
        }
        try
        {
            return condition();
        }
        catch
        {
            return false;
        }
    }
}
