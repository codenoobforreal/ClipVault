using System.ComponentModel;
using System.Diagnostics;
using ClipVault.Config;
using ClipVault.Editing;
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

public sealed partial class MainWindow : Window, IDisposable
{
    internal static bool IsVideoPath(string? path) => VideoFormats.IsVideoPath(path);

    private static readonly Dictionary<string, Action<MainWindow>> VmBindings = new()
    {
        [nameof(MainViewModel.StatusText)] = w => SetText(w.StatusTextBlock, w._vm.StatusText),
        [nameof(MainViewModel.NoticeText)] = SyncNotice,
        [nameof(MainViewModel.HasNotice)] = SyncNotice,
        [nameof(MainViewModel.ProxyStatusText)] = w => SetText(w.ProxyStatusTextBlock, w._vm.ProxyStatusText),
        [nameof(MainViewModel.PlayPauseLabel)] = w => SetContent(w.PlayPauseButton, w._vm.PlayPauseLabel),
        [nameof(MainViewModel.HasFile)] = w => SetEnabled(w.PlayPauseButton, w._vm.HasFile),
        [nameof(MainViewModel.TimeText)] = w => SetText(w.TimeTextBlock, w._vm.TimeText),
        [nameof(MainViewModel.PlaybackBadge)] = w => SetText(w.PlaybackBadgeTextBlock, w._vm.PlaybackBadge),
        [nameof(MainViewModel.MediaInfoText)] = w => SetText(w.MediaInfoTextBlock, w._vm.MediaInfoText),
        [nameof(MainViewModel.DurationSeconds)] = w =>
        {
            if (w.Timeline is not null)
                w.Timeline.Duration = w._vm.DurationSeconds;
        },
        [nameof(MainViewModel.PositionSeconds)] = w =>
        {
            if (w.Timeline is not null)
                w.Timeline.Position = w._vm.PositionSeconds;
        },
        [nameof(MainViewModel.Keyframes)] = w =>
        {
            if (w.Timeline is not null)
                w.Timeline.Keyframes = w._vm.Keyframes;
        },
    };

    private readonly MainViewModel _vm = new();
    private readonly ShellNavigator _nav = new();
    private readonly MediaTools _tools;
    private readonly LibraryIntake _intake;
    private readonly DispatcherQueue _dispatcher;
    private ProxyService _proxyService;
    private readonly PlaybackSourceMachine _source;
    private string? _startupFile;
    private bool _startEdit, _suppressQualityEvents, _closing, _systemFallbackAttempted, _allowClose, _confirmCloseShowing;
    private bool _isSelfTestRun;
    private IntPtr _mainHwnd, _mpvHwnd;
    private IPlaybackSourcePlayer? _player;
    private KeyframeSession? _keyframeSession;
    private long? _currentEntryId;
    private MediaInfo? _mediaInfo;
    private bool _syncingVolume;
    private int _volumeSaveGen;

    public MainWindow()
    {
        InitializeComponent();
        _isSelfTestRun = Array.Exists(Program.RawArgs, a => a.StartsWith("--selftest", StringComparison.Ordinal)
            || string.Equals(a, "--phase1-validate", StringComparison.Ordinal));
        ThemeUtil.Apply(Root, AppServices.Settings.Current.ThemeMode);
        AppServices.Settings.Changed += OnSettingsChanged;
        _tools = AppServices.Tools;
        _intake = new LibraryIntake(AppServices.Library, _tools.FfprobePath);
        _proxyService = new ProxyService(_tools.FfmpegPath);
        _source = new PlaybackSourceMachine(new PlaybackSourceHost(this), () => _proxyService, _tools.FfmpegPath);
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _visuals = new TimelineVisualSession(new TimelineVisualSource(_tools.FfmpegPath), new TimelineVisualHostAdapter(this));
        _edit = new EditWorkspace(_vm, new EditWorkspaceUi(this), _tools.FfmpegPath, _tools.FfprobePath, persistProject: !_isSelfTestRun, projectsDirectory: AppServices.Layout.ProjectsDir);
        SegmentList.ItemsSource = _vm.Segments;
        Timeline.ScrubStarted += HandleTimelineScrubStarted;
        Timeline.ScrubPreview += HandleTimelineScrubPreview;
        Timeline.ScrubCompleted += HandleTimelineScrubCompleted;
        Timeline.ZoomChanged += HandleTimelineZoomChanged;
        Timeline.SegmentClicked += HandleTimelineSegmentClicked;
        Timeline.SeekRequested += HandleTimelineWheelSeek;
        var savedConfig = AppServices.Settings.Current;
        _vm.VolumePercent = savedConfig.VolumePercent;
        _vm.IsMuted = savedConfig.Muted;
        ParseCommandLine(Program.RawArgs);
        try
        {
            // AppWindow.Resize 使用物理像素：按主窗口 DPI 缩放，避免高 DPI 下窗口偏小
            double scale = Win32.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
            if (scale <= 0)
                scale = 1.0;
            AppWindow.Resize(new Windows.Graphics.SizeInt32(
                (int)Math.Round(1200 * scale),
                (int)Math.Round(760 * scale)));
        }
        catch
        {
            /* 无 AppWindow 时忽略（正常桌面会话不会走到） */
        }
        _vm.PropertyChanged += OnVmPropertyChanged;
        if (AppServices.LibraryError.Length == 0)
        {
            // 只挂接存储；首次进入媒体库时异步加载，避免构造期在 UI 线程扫描文件状态
            LibraryView.Workspace.AttachStore(AppServices.Library);
        }
        LibraryView.OpenVideoRequested += () => Observe(PickAndOpenAsync(), "open video");
        LibraryView.OpenInPlayerRequested += entry => Observe(OpenEntryInPlayerAsync(entry), "open entry");
        LibraryView.PlaySelectedRequested += entry => Observe(PlaySelectedEntryAsync(entry), "play selected");
        LibraryView.EditRequested += entry => Observe(OpenEntryInEditorAsync(entry), "open entry editor");
        LibraryView.EditSelectedRequested += entry => Observe(OpenEntryInEditorAsync(entry), "edit selected");
        LibraryView.SystemOpenRequested += OpenEntryWithSystemPlayer;
        InitQualityOptions();
        SyncShellChrome();
        var problems = new List<string>(_tools.Problems);
        if (AppServices.LibraryError.Length > 0)
            problems.Add(AppServices.LibraryError);
        _vm.ReportBlockingNotice(string.Join("；", problems));
        _vm.ReportStatus("点击「打开视频」或将视频文件拖入窗口");
        ApplyVmState();
        AddAccelerator(Windows.System.VirtualKey.O, Windows.System.VirtualKeyModifiers.Control, () => _ = PickAndOpenAsync());
        AddAccelerator(Windows.System.VirtualKey.L, Windows.System.VirtualKeyModifiers.Control, ShowLibraryView);
        AddAccelerator(Windows.System.VirtualKey.S, Windows.System.VirtualKeyModifiers.Control, OnCtrlS);
        AddAccelerator(Windows.System.VirtualKey.E,
            Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift, OnCtrlShiftE);
        AddAccelerator(Windows.System.VirtualKey.E, Windows.System.VirtualKeyModifiers.Control, OnCtrlE);
        AddAccelerator(Windows.System.VirtualKey.Z, Windows.System.VirtualKeyModifiers.Control, OnCtrlZ);
        AddAccelerator(Windows.System.VirtualKey.Y, Windows.System.VirtualKeyModifiers.Control, OnCtrlY);
        AddPlayerAccelerator(Windows.System.VirtualKey.Space, TogglePlayPause);
        AddPlayerAccelerator(Windows.System.VirtualKey.Left, () => HandleRelativeSeek(-AppServices.Settings.Current.SeekStepSeconds));
        AddPlayerAccelerator(Windows.System.VirtualKey.Right, () => HandleRelativeSeek(AppServices.Settings.Current.SeekStepSeconds));
        Root.PreviewKeyDown += OnRootPreviewKeyDown;
        Root.Loaded += OnRootLoaded;
        Root.SizeChanged += (_, _) => ApplyResponsiveLayout();
        AppWindow.Closing += OnAppWindowClosing;
        foreach (FrameworkElement element in new FrameworkElement[] { Root, Toolbar, TimelineHost, EditPanel, PlaybackBar, StatusBarHost })
            element.SizeChanged += (_, _) => RepositionChild();
        AppWindow.Changed += (_, _) =>
        {
            // AppWindow.Changed 不保证在 UI 线程触发；访问 XAML 控件前切回 UI 线程
            if (_dispatcher.HasThreadAccess)
                RepositionChild();
            else
                _dispatcher.TryEnqueue(RepositionChild);
        };
        Root.DragOver += OnDragOver;
        Root.Drop += OnDrop;
        Closed += OnClosed;
    }

    private void ParseCommandLine(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (TryParseValueFlag(args, ref i, "--selftest", out string? selftest))
                _selfTestVideo = selftest;
            else if (TryParseValueFlag(args, ref i, "--selftest-report", out string? selftestReport))
                _selfTestReportPath = selftestReport;
            else if (a == "--selftest-proxy-failure")
                _selfTestProxyFailure = true;
            else if (TryParseValueFlag(args, ref i, "--selftest-library", out string? selftestLibrary))
                _selfTestLibraryVideo = selftestLibrary;
            else if (TryParseValueFlag(args, ref i, "--selftest-m2", out string? selftestM2))
                _selfTestM2Video = selftestM2;
            else if (TryParseValueFlag(args, ref i, "--selftest-m3", out string? selftestM3))
                _selfTestM3Video = selftestM3;
            else if (TryParseValueFlag(args, ref i, "--selftest-m4", out string? selftestM4))
                _selfTestM4Video = selftestM4;
            else if (TryParseValueFlag(args, ref i, "--selftest-m5", out string? selftestM5))
                _selfTestM5Video = selftestM5;
            else if (TryParseValueFlag(args, ref i, "--selftest-media", out string? selftestMedia))
                _selfTestMediaVideo = selftestMedia;
            else if (TryParseValueFlag(args, ref i, "--selftest-eof", out string? selftestEof))
                _selfTestEofVideo = selftestEof;
            else if (a == "--selftest-m5-count" && i + 1 < args.Length && int.TryParse(args[++i], out int m5Count))
                _selfTestM5Count = m5Count;
            else if (TryParseValueFlag(args, ref i, "--selftest-proxy-height", out string? proxyHeightText)
                && int.TryParse(proxyHeightText, out int proxyHeight))
                _selfTestProxyHeight = proxyHeight is 480 or 720 or 1080 ? proxyHeight : 720;
            else if (a == "--start-edit")
                _startEdit = true;
            else if (a.StartsWith("--", StringComparison.Ordinal))
                continue;
            else if (_startupFile is null && File.Exists(a))
                _startupFile = Path.GetFullPath(a);
        }
    }

    private static bool TryParseValueFlag(string[] args, ref int index, string flag, out string? value)
    {
        string a = args[index];
        bool prefix = a.StartsWith(flag + "=", StringComparison.Ordinal);
        bool pair = a == flag && index + 1 < args.Length;
        value = prefix ? a[(flag.Length + 1)..] : pair ? args[++index] : null;
        return prefix || pair;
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
                if (_vm.QualityOptions[i].Key == AppServices.Settings.Current.DefaultQuality)
                    selectedIndex = i;
            }
            foreach (QualityOption opt in _vm.QualityOptions)
                QualityBox.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt });
            _vm.SelectedQuality = _vm.QualityOptions[selectedIndex];
            QualityBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _suppressQualityEvents = false;
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e) => Observe(InitializeShellAsync(), "shell init");

    private async Task InitializeShellAsync()
    {
        await EnsureMainHwndAsync();
        await WaitUntilAsync(() => Toolbar.ActualHeight > 0, 3000);
        if (TryDispatchSelfTest())
            return;
        if (_startupFile is not null)
        {
            // 命令行带视频启动：打开即进播放页；--start-edit 再进剪辑台
            ShowPlayerView();
            await OpenWhenReadyAsync(_startupFile);
            if (_startEdit)
            {
                await WaitUntilAsync(
                    () => _vm.HasFile && _player is not null && PathEquals(_player.CurrentPath, Path.GetFullPath(_startupFile)),
                    15000,
                    30);
                if (_vm.HasFile)
                    await EnterEditModeAsync();
            }
        }
        else
            ShowLibraryView();
        DiagLog.Write($"win shell ready: root={AppServices.Layout.Root}; ffmpeg={_tools.FfmpegPath}; libmpv={_tools.LibmpvPath}");
    }

    private static void SetText(TextBlock? block, string text)
    {
        if (block is not null)
            block.Text = text;
    }

    private static void SetContent(ContentControl? control, object content)
    {
        if (control is not null)
            control.Content = content;
    }

    private static void SetEnabled(Control? control, bool enabled)
    {
        if (control is not null)
            control.IsEnabled = enabled;
    }

    private static void SyncNotice(MainWindow w)
    {
        if (w.NoticeTextBlock is null)
            return;
        w.NoticeTextBlock.Text = w._vm.NoticeText;
        w.NoticeTextBlock.Visibility = w._vm.HasNotice ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closing)
            return;
        if (e.PropertyName is nameof(MainViewModel.IsEditing) or nameof(MainViewModel.KeyframesReady)
            or nameof(MainViewModel.EditSourceText) or nameof(MainViewModel.EditKeyframeText)
            or nameof(MainViewModel.EditStartText) or nameof(MainViewModel.EditEndText)
            or nameof(MainViewModel.EditModeText) or nameof(MainViewModel.EditMessage)
            or nameof(MainViewModel.HasEditMessage) or nameof(MainViewModel.EditMessageSeverity)
            or nameof(MainViewModel.CanUndo) or nameof(MainViewModel.CanRedo)
            or nameof(MainViewModel.UndoLabel) or nameof(MainViewModel.RedoLabel)
            or nameof(MainViewModel.SegmentCountText) or nameof(MainViewModel.HasSegments)
            or nameof(MainViewModel.SelectedSegment) or nameof(MainViewModel.IsExporting)
            or nameof(MainViewModel.ExportProgress) or nameof(MainViewModel.ExportProgressText)
            or nameof(MainViewModel.ExportStatusText))
        {
            SyncEditState();
            return;
        }
        if (e.PropertyName is nameof(MainViewModel.VolumeText)
            or nameof(MainViewModel.IsEffectivelyMuted)
            or nameof(MainViewModel.MuteTooltip))
        {
            SyncVolumeUi();
            return;
        }
        if (e.PropertyName is not null && VmBindings.TryGetValue(e.PropertyName, out var update))
            update(this);
    }

    private void ApplyVmState()
    {
        foreach (var update in VmBindings.Values)
            update(this);
        Timeline.ShowKeyframes = _edit.IsEditing || _editAwaitingVideo;
        SyncEditState();
        SyncVolumeUi();
    }

    private void AddAccelerator(Windows.System.VirtualKey key, Windows.System.VirtualKeyModifiers modifiers, Action action, bool playerOnly = false)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            if (playerOnly && (IsTextInputFocused() || QualityBox.IsDropDownOpen))
                return;
            if (playerOnly && (PlayerRoot.Visibility != Visibility.Visible || _player is null || !_vm.HasFile))
                return;
            action();
            args.Handled = true;
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private void AddPlayerAccelerator(Windows.System.VirtualKey key, Action action)
        => AddAccelerator(key, 0, action, playerOnly: true);

    private bool IsTextInputFocused()
        => Root.XamlRoot is not null && FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox;

    private void OnCtrlS()
    {
        if (LibraryRoot.Visibility == Visibility.Visible)
            Observe(LibraryView.Workspace.SaveSelectedMetadataAsync(), "save metadata");
    }

    // ---------------------------------------------------------------- 壳层导航（媒体库 / 播放页 / 剪辑台）

    /// <summary>去播放页：加载视频或从媒体库打开条目播放入口调用；先退出剪辑态，再显示播放页（不进入剪辑台）。</summary>
    private void ShowPlayerView()
    {
        if (_edit.IsEditing || _editAwaitingVideo)
            TeardownEditSession();
        _nav.OpenVideoInPlayer();
        ShowPlayerSurface();
        SyncShellChrome();
    }

    /// <summary>去媒体库：退出剪辑态、暂停并保存播放进度，显示媒体库并刷新；绝不反向跳回播放页。</summary>
    private void ShowLibraryView()
    {
        if (_edit.IsEditing || _editAwaitingVideo)
            TeardownEditSession();
        _nav.GoLibrary();
        PauseAndSaveForPlayerHidden();
        ShowLibrarySurface();
        SyncShellChrome();
        Observe(RefreshLibraryAsync(), "library refresh");
    }

    private void PauseAndSaveForPlayerHidden()
    {
        if (_player is { IsInitialized: true } && !string.IsNullOrEmpty(_player.CurrentPath))
        {
            try
            {
                _player.SetPaused(true);
                ApplyPlaybackUi(true, _player.EofReached);
            }
            catch
            {
                /* 切换视图时播放器已释放则忽略 */
            }
            SaveWatchProgressNow();
        }
    }

    private void ShowPlayerSurface()
    {
        LibraryRoot.Visibility = Visibility.Collapsed;
        PlayerRoot.Visibility = Visibility.Visible;
        if (_mpvHwnd != IntPtr.Zero)
            _ = Win32.ShowWindow(_mpvHwnd, 5);
        RepositionChild();
    }

    private void ShowLibrarySurface()
    {
        if (_mpvHwnd != IntPtr.Zero)
            _ = Win32.ShowWindow(_mpvHwnd, 0);
        PlayerRoot.Visibility = Visibility.Collapsed;
        LibraryRoot.Visibility = Visibility.Visible;
    }

    /// <summary>播放条按页显隐：返回媒体库/剪辑当前视频只在播放页出现；画质档位只在播放页与剪辑台出现。</summary>
    private void SyncShellChrome()
    {
        if (BackToLibraryButton is null || QualityPanel is null)
            return;
        bool player = _nav.Page == ShellPage.Player;
        BackToLibraryButton.Visibility = Vis(player);
        EditCurrentVideoButton.Visibility = Vis(player);
        QualityPanel.Visibility = Vis(_nav.ShowQualityPicker);
        bool wide = (Root.ActualWidth > 0 ? Root.ActualWidth : 1200) >= 1440;
        PlaybackBadgeTextBlock.Visibility = Vis(wide && _nav.Page != ShellPage.Library);
        VolumeTextBlock.Visibility = Vis(wide || Root.ActualWidth <= 0 || Root.ActualWidth >= 1080);
    }

    private async Task RefreshLibraryAsync()
    {
        await LibraryView.Workspace.RefreshFromStoreAsync();
        await LibraryView.OnLibraryShownAsync();
        DiagLog.Write($"library ready: entries={LibraryView.Workspace.ViewModel.Entries.Count}; root={AppServices.Layout.Root}");
    }

    private void OnBackToLibraryClick(object sender, RoutedEventArgs e) => ShowLibraryView();

    private void OnEditCurrentVideoClick(object sender, RoutedEventArgs e)
    {
        if (_nav.Page == ShellPage.Player)
            Observe(EnterEditModeAsync(), "enter edit");
    }

    private async Task PickAndOpenAsync()
    {
        try
        {
            string? path = PlayerFilePickerOverride is not null
                ? await PlayerFilePickerOverride()
                : (await CreatePicker().PickSingleFileAsync())?.Path;
            if (!string.IsNullOrEmpty(path))
                await OpenWhenReadyAsync(path!);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("打开文件失败：" + ex.Message);
        }
    }

    private Windows.Storage.Pickers.FileOpenPicker CreatePicker()
    {
        if (_mainHwnd == IntPtr.Zero)
            throw new InvalidOperationException("主窗口句柄尚未就绪");
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _mainHwnd);
        foreach (string ext in VideoFormats.Extensions)
            picker.FileTypeFilter.Add(ext);
        return picker;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "打开视频";
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        try
        {
            var paths = new List<string>();
            foreach (var item in await e.DataView.GetStorageItemsAsync())
            {
                // 只收视频文件：非视频（.exe/.bat/.lnk 等）不得进入打开与系统播放器兜底链路
                if (item is Windows.Storage.StorageFile file && file.Path.Length > 0 && IsVideoPath(file.Path))
                    paths.Add(file.Path);
            }
            await HandleDroppedPathsAsync(paths);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("拖放处理失败：" + ex.Message);
        }
    }

    private async Task HandleDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        var videos = paths.Where(IsVideoPath).ToList();
        if (videos.Count == 0)
        {
            _vm.ReportStatus("仅支持拖入视频文件（" + string.Join("、", VideoFormats.Extensions) + "）");
            return;
        }
        if (paths.Count > videos.Count)
            _vm.ReportStatus("已忽略非视频文件，仅打开首个视频：" + Path.GetFileName(videos[0]));
        await OpenWhenReadyAsync(videos[0]);
    }

    private async Task OpenWhenReadyAsync(string path)
    {
        // 空剪辑态下拖入/打开视频：留在剪辑台等待加载完成；其它入口打开视频去播放页
        bool enterEditAfterOpen = _editAwaitingVideo;
        if (!enterEditAfterOpen)
            ShowPlayerView();
        long seqBefore = _source.FileLoadedSeq;
        if (!await EnsureMpvAsync())
        {
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
            return;
        }
        await OpenFileAsync(path);
        if (!enterEditAfterOpen || !_editAwaitingVideo)
            return;
        bool loaded = await WaitUntilAsync(
            () => _source.FileLoadedSeq > seqBefore && _vm.HasFile && _player is not null
                  && PathEquals(_player.CurrentPath, Path.GetFullPath(path)) && PathEquals(_source.LastLoadedPath, Path.GetFullPath(path)),
            15000, 30);
        if (loaded && _editAwaitingVideo)
            await EnterEditModeAsync();
        else if (_editAwaitingVideo)
            _vm.ReportStatus("视频已打开但加载未完成，请稍后点击「剪辑」进入剪辑台");
    }

    private async Task OpenFileAsync(string path)
    {
        if (_closing)
            return;
        if (!IsVideoPath(path))
        {
            _vm.ReportStatus("不支持的文件类型：" + Path.GetFileName(path));
            return;
        }
        if (!await ConfirmOpenNewFileAsync())
            return;
        if (_edit.IsEditing)
            TeardownEditSession();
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
        SaveWatchProgressNow();
        _currentEntryId = null;
        try
        {
            var outcome = await _intake.IngestAsync(new[] { path });
            if (outcome.Items is [var item, ..])
            {
                info = item.MediaInfo;
                fp = item.Fingerprint;
                if (item.Ingested)
                {
                    _currentEntryId = item.EntryId;
                    DiagLog.Write($"shell open ingest {(item.Created ? "created" : "existing")}: id={item.EntryId} path={path}");
                }
                else
                    DiagLog.Write("shell open ingest skipped: " + (item.Error.Length > 0 ? item.Error : path));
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
            return;
        _mediaInfo = info;
        double duration = info?.Duration ?? 0;
        _source.SetOpenedMedia(path, fp, duration, info?.Video?.Height ?? 0);
        _vm.ResetForNewFile(duration);
        _vm.TimecodeDisplay = AppServices.Settings.Current.TimecodeDisplay;
        _vm.FrameRate = info?.Video?.Fps ?? 0;
        _vm.MediaInfoText = MediaProbe.BuildSummary(info);
        _vm.ReportStatus($"正在加载：{Path.GetFileName(path)}");
        UpdatePlaybackBadge();
        _source.LoadOriginal();
        FocusPlayerSurface();
    }

    private void FocusPlayerSurface()
    {
        try
        {
            Timeline.Focus(FocusState.Programmatic);
        }
        catch
        {
            /* 焦点切换失败不影响播放；空格键仍由 Root.PreviewKeyDown 兜底 */
        }
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_mainHwnd == IntPtr.Zero)
            return;
        try
        {
            var updated = await SettingsDialog.ShowAsync(_mainHwnd, AppServices.Settings.CreateDraft(), AppServices.Keyframes.Count(), () =>
            {
                AppServices.Keyframes.Clear();
                return AppServices.Keyframes.Count();
            });
            if (updated is not null)
                ApplySettings(updated);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("打开设置失败：" + ex.Message);
            DiagLog.Write("settings dialog failed: " + ex);
        }
    }

    private void ApplySettings(AppConfig updated)
    {
        bool saved = AppServices.Settings.Commit(updated);
        var cfg = AppServices.Settings.Current;
        _vm.ReportStatus(saved
            ? "设置已保存（界面主题/时间轴/键鼠/剪辑台显示/导出默认值立即生效；默认画质与工具路径下次启动生效）"
            : "设置已应用，但写入 config.json 失败（只读介质？）");
        DiagLog.Write(
            $"settings saved={saved}: window={cfg.KeyframeWindowSeconds}s threads={cfg.KeyframeThreads} " +
            $"cache={cfg.KeyframeCacheCapacity}/{cfg.KeyframeCacheTtlDays}d seek={cfg.SeekStepSeconds}s quality={cfg.DefaultQuality} " +
            $"thumbnails={cfg.ShowThumbnails} waveform={cfg.ShowWaveform} waveHeight={cfg.WaveformHeight} theme={cfg.ThemeMode} " +
            $"timecode={cfg.TimecodeDisplay} hwdec={cfg.HardwareDecode} scaling={cfg.VideoScaling}");
    }

    /// <summary>设置 module 变更订阅点：按前后快照集中应用界面/播放器/缓存；仅音量或非即时字段变化时跳过。</summary>
    private void OnSettingsChanged(AppConfig previous, AppConfig current)
    {
        bool appliedFieldChanged = previous.ThemeMode != current.ThemeMode
            || previous.WaveformHeight != current.WaveformHeight
            || previous.ShowKeyframeDensity != current.ShowKeyframeDensity
            || previous.WheelSensitivity != current.WheelSensitivity
            || previous.WheelInvert != current.WheelInvert
            || previous.WheelZoomModifierKey != current.WheelZoomModifierKey
            || previous.WheelFrameModifierKey != current.WheelFrameModifierKey
            || previous.WheelKeyframeModifierKey != current.WheelKeyframeModifierKey
            || previous.SegmentModifierKey != current.SegmentModifierKey
            || previous.ShowThumbnails != current.ShowThumbnails
            || previous.ShowWaveform != current.ShowWaveform
            || previous.TimecodeDisplay != current.TimecodeDisplay
            || previous.VideoScaling != current.VideoScaling
            || previous.HardwareDecode != current.HardwareDecode
            || previous.KeyframeCacheCapacity != current.KeyframeCacheCapacity
            || previous.KeyframeCacheTtlDays != current.KeyframeCacheTtlDays;
        if (!appliedFieldChanged) return;
        AppServices.Keyframes.ApplySettings(current.KeyframeCacheCapacity, current.KeyframeCacheTtlDays);
        ApplyThemeFromConfig();
        SyncTimelineInteractionSettings();
        ApplyEditDisplayFromConfig();
        UpdateEditTimelineHeight();
        ApplyResponsiveLayout();
        _vm.TimecodeDisplay = current.TimecodeDisplay;
        _vm.FrameRate = _mediaInfo?.Video?.Fps ?? _vm.FrameRate;
        _player?.SetPreviewScaling(current.VideoScaling);
        _player?.SetHardwareDecode(current.HardwareDecode);
    }

    private void ApplyThemeFromConfig() => ThemeUtil.Apply(Root, AppServices.Settings.Current.ThemeMode);

    private void SyncTimelineInteractionSettings()
    {
        if (Timeline is null)
            return;
        var cfg = AppServices.Settings.Current;
        Timeline.WaveformHeight = cfg.WaveformHeight;
        Timeline.ShowKeyframeDensity = cfg.ShowKeyframeDensity;
        Timeline.WheelSensitivity = cfg.WheelSensitivity;
        Timeline.WheelInvert = cfg.WheelInvert;
        Timeline.WheelZoomModifier = cfg.WheelZoomModifierKey;
        Timeline.WheelFrameModifier = cfg.WheelFrameModifierKey;
        Timeline.WheelKeyframeModifier = cfg.WheelKeyframeModifierKey;
        Timeline.SegmentSelectModifier = cfg.SegmentModifierKey;
        double fps = _mediaInfo?.Video?.Fps ?? 0;
        Timeline.FrameDurationSeconds = fps > 0 ? 1.0 / fps : 1.0 / 25.0;
        if (TimelineGestureHintTextBlock is not null)
        {
            TimelineGestureHintTextBlock.Text = $"{ModifierLabel(cfg.WheelZoomModifierKey)}+滚轮 缩放 · " +
                $"{ModifierLabel(cfg.WheelFrameModifierKey)}+滚轮 逐帧 · {ModifierLabel(cfg.WheelKeyframeModifierKey)}+滚轮 逐关键帧";
        }
    }

    internal static string ModifierLabel(string key) => key switch
    {
        "alt" => "Alt",
        "shift" => "Shift",
        _ => "Ctrl",
    };

    private void HandleTimelineWheelSeek(double target)
    {
        if (_player is null || !_vm.HasFile)
            return;
        double duration = _source.Duration > 0 ? _source.Duration : _vm.DurationSeconds;
        target = Math.Clamp(target, 0, duration > 0 ? duration : target);
        MarkSeekedAwayFromEnd(target);
        RequestKeyframeWindow(target);
        _player.SeekExact(target);
        _vm.SetPosition(target);
    }

    /// <summary>L30：已有文件打开时再打开新文件，若当前剪辑有未导出片段则询问；自测不弹窗。</summary>
    private async Task<bool> ConfirmOpenNewFileAsync()
    {
        if (_isSelfTestRun || !_edit.IsEditing || !_edit.HasUnexportedChanges || !AppServices.Settings.Current.AskOnOpenNewFile
            || Root.XamlRoot is null)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "打开新文件？",
            Content = $"当前剪辑有 {_vm.Segments.Count} 个未导出的片段。继续将关闭当前剪辑（剪辑进度已自动保存到项目文件，可稍后重新打开原视频恢复）。",
            PrimaryButtonText = "继续打开",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>L29：关闭应用前确认（有未导出片段或正在导出；可在设置中关闭）；自测直接放行。</summary>
    private void OnAppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (_allowClose || _closing || _isSelfTestRun)
            return;
        bool exporting = _vm.IsExporting;
        bool dirty = _edit.IsEditing && _edit.HasUnexportedChanges;
        bool draftDirty = LibraryView.Workspace.ViewModel.EditDraft.IsDirty;
        if (!AppServices.Settings.Current.ConfirmOnClose || (!exporting && !dirty && !draftDirty))
            return;
        args.Cancel = true;
        if (_confirmCloseShowing)
            return;
        _confirmCloseShowing = true;
        _dispatcher.TryEnqueue(() => _ = ConfirmCloseAsync(exporting, dirty, draftDirty));
    }

    private async Task ConfirmCloseAsync(bool exporting, bool dirty, bool draftDirty)
    {
        try
        {
            string message = exporting
                ? "正在导出，确定要退出 ClipVault 吗？未完成的导出将被取消。"
                : draftDirty && dirty
                    ? $"有 {_vm.Segments.Count} 个未导出的片段，且当前条目元数据有未保存的修改，确定退出 ClipVault 吗？"
                    : draftDirty
                        ? "当前条目元数据有未保存的修改，确定退出 ClipVault 吗？"
                        : $"有 {_vm.Segments.Count} 个未导出的片段，确定退出 ClipVault 吗？剪辑进度已自动保存，可稍后重新打开原视频恢复。";
            bool confirmed = await ConfirmDialog.ShowAsync(_mainHwnd, message, "退出");
            if (!confirmed)
                return;
            _allowClose = true;
            Close();
        }
        catch (Exception ex)
        {
            DiagLog.Write("close confirm failed: " + ex.Message);
        }
        finally
        {
            _confirmCloseShowing = false;
        }
    }

    private void RequestKeyframeWindow(double seconds) => _keyframeSession?.RequestWindow(seconds);

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsTextInputFocused() || QualityBox.IsDropDownOpen)
            return;
        if (PlayerRoot.Visibility != Visibility.Visible || _player is null || !_vm.HasFile)
            return;
        if (e.Key == Windows.System.VirtualKey.Space)
        {
            if (Root.XamlRoot is not null && ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), PlayPauseButton))
                return;
            RunKey(e, TogglePlayPause);
            return;
        }
        if (IsKeyDown(Windows.System.VirtualKey.Control) || IsKeyDown(Windows.System.VirtualKey.Menu))
            return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.M:
                RunKey(e, ToggleMute);
                return;
            case Windows.System.VirtualKey.Up when !IsVolumeStepBlockedByFocus():
                RunKey(e, () => StepVolume(5));
                return;
            case Windows.System.VirtualKey.Down when !IsVolumeStepBlockedByFocus():
                RunKey(e, () => StepVolume(-5));
                return;
        }
        if (!_edit.IsEditing)
            return;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.I:
                RunEditKey(e, () => _edit.SetStartFromPlayhead());
                return;
            case Windows.System.VirtualKey.O:
                RunEditKey(e, () => _edit.SetEndFromPlayhead());
                return;
            case Windows.System.VirtualKey.Delete:
                RunEditKey(e, () => _edit.RemoveSelectedSegment());
                return;
            case Windows.System.VirtualKey.S:
                RunEditKey(e, () => _edit.SplitAtPlayhead());
                return;
            case Windows.System.VirtualKey.Escape:
                if (_edit.ClearSelection())
                    e.Handled = true;
                return;
        }
    }

    private static void RunKey(KeyRoutedEventArgs e, Action action)
    {
        action();
        e.Handled = true;
    }

    private void RunEditKey(KeyRoutedEventArgs e, Action action)
    {
        if (!_vm.IsExporting)
            action();
        e.Handled = true;
    }

    private static bool IsKeyDown(Windows.System.VirtualKey key)
        => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    /// <summary>焦点在滑块 / 列表 / 下拉 / 滚动条时 ↑/↓ 让位给控件自身（否则会抢走列表导航与滑块调节）。</summary>
    private bool IsVolumeStepBlockedByFocus()
        => Root.XamlRoot is not null
           && FocusManager.GetFocusedElement(Root.XamlRoot) is Slider or ListView or ListViewItem or ComboBox or TextBox or ScrollBar;

    private void OnMuteClick(object sender, RoutedEventArgs e) => ToggleMute();

    private void OnVolumeSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_syncingVolume)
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
            PersistVolumeSoon();
        DiagLog.Write($"volume percent={percent}");
    }

    private void StepVolume(int delta)
    {
        int current = (int)Math.Round(_vm.VolumePercent);
        int next = Math.Clamp(current + delta, 0, 100);
        if (next == current)
            return;
        SetVolumePercent(next, persist: true);
    }

    private void SyncVolumeUi()
    {
        if (VolumeSlider is null || _syncingVolume)
            return;
        _syncingVolume = true;
        try
        {
            double v = Math.Round(_vm.VolumePercent);
            if (Math.Abs(VolumeSlider.Value - v) > 0.01)
                VolumeSlider.Value = v;
            VolumeTextBlock.Text = _vm.VolumeText;
            bool muted = _vm.IsEffectivelyMuted;
            if (MuteButton.IsChecked != muted)
                MuteButton.IsChecked = muted;
            string glyph = muted ? "\uE74F" : "\uE767";
            if (MuteIcon.Text != glyph)
                MuteIcon.Text = glyph;
            ToolTipService.SetToolTip(MuteButton, _vm.MuteTooltip);
            AutomationProperties.SetName(MuteButton, _vm.MuteTooltip);
        }
        finally
        {
            _syncingVolume = false;
        }
    }

    /// <summary>音量/静音变更防抖 400ms 后写入 config.json（滑块拖动过程中不反复写盘）。</summary>
    private void PersistVolumeSoon() => _ = PersistVolumeAfterAsync(++_volumeSaveGen);

    private async Task PersistVolumeAfterAsync(int generation)
    {
        try
        {
            await Task.Delay(400);
        }
        catch
        {
            /* 忽略 */
        }
        if (generation != _volumeSaveGen || _closing)
            return;
        int percent = (int)Math.Round(_vm.VolumePercent);
        bool muted = _vm.IsMuted;
        bool saved = AppServices.Settings.SetPlaybackVolume(percent, muted);
        DiagLog.Write($"volume saved={saved} percent={percent} muted={muted}");
    }

    private async Task OpenEntryInPlayerAsync(LibraryEntry entry)
    {
        ShowPlayerView();
        if (await EnsureMpvAsync())
        {
            await OpenFileAsync(entry.FilePath);
            if (File.Exists(entry.FilePath))
                await LibraryView.Workspace.RecordWatchAsync(entry.Id);
        }
        else
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
    }

    /// <summary>媒体库「播放选中」：按当前选中条目播放；同一条目已加载则回到播放页继续播放，不同条目则加载新条目并播放。</summary>
    private async Task PlaySelectedEntryAsync(LibraryEntry entry)
    {
        if (!entry.HasOriginalFile || !File.Exists(entry.FilePath))
        {
            LibraryView.Workspace.SetDetailMessage("原片处于丢失状态，无法在应用内播放：" + entry.FilePath);
            return;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(entry.FilePath);
        }
        catch
        {
            fullPath = entry.FilePath;
        }
        if (_player is { IsInitialized: true } && _vm.HasFile
            && _source.OriginalPath is { Length: > 0 } loaded && PathEquals(loaded, fullPath))
        {
            if (_edit.IsEditing || _editAwaitingVideo)
                TeardownEditSession();
            _nav.OpenVideoInPlayer();
            ShowPlayerSurface();
            SyncShellChrome();
            ResumePlayerPlayback();
            return;
        }
        await OpenEntryInPlayerAsync(entry);
    }

    private void ResumePlayerPlayback()
    {
        if (_player is null || !_vm.HasFile || !_player.IsPaused)
            return;
        bool atEnd = _player.EofReached || _vm.IsEnded
                     || (_source.Duration > 0 && _player.Position >= _source.Duration - 0.05);
        if (atEnd)
            _player.SeekExact(0);
        _player.SetPaused(false);
        ApplyPlaybackUi(false, false, atEnd ? 0 : null);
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
            LibraryView.Workspace.SetDetailMessage("系统播放器打开失败：" + err);
    }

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
            return true;
        if (_mainHwnd == IntPtr.Zero && await EnsureMainHwndAsync() == IntPtr.Zero)
            return false;
        for (int i = 0; i < 200 && Toolbar.ActualHeight <= 0; i++)
        {
            // 固定等待：等 XAML 布局给出工具栏实际高度
            await Task.Delay(15);
        }
        if (_tools.LibmpvPath.Length == 0)
            return false;
        try
        {
            MpvNative.RegisterResolver(_tools.LibmpvPath);
            IntPtr child = Win32.CreateWindowExW(
                0, "STATIC", "ClipVaultMpvChild",
                Win32.WsChild | Win32.WsVisible | Win32.WsClipChildren | Win32.WsClipSiblings,
                0, 0, 16, 16, _mainHwnd, IntPtr.Zero, Win32.GetModuleHandleW(null), IntPtr.Zero);
            if (child == IntPtr.Zero)
                return false;
            _mpvHwnd = child;
            var mpv = new MpvPlayer { HardwareDecodeEnabled = AppServices.Settings.Current.HardwareDecode };
            WirePlayerEvents(mpv);
            mpv.Initialize(child);
            mpv.SetHardwareDecode(AppServices.Settings.Current.HardwareDecode);
            mpv.SetPreviewScaling(AppServices.Settings.Current.VideoScaling);
            mpv.SetVolume((int)Math.Round(_vm.VolumePercent));
            mpv.SetMute(_vm.IsMuted);
            SetPlayer(mpv);
            RepositionChild();
            // libmpv 嵌入模式会把自己的子窗口设为 WS_DISABLED，Windows 会把悬停在该区域的指针显示为忙碌转圈；
            // 子窗口在首个文件开始加载后才由 mpv 创建：不阻塞打开流程，后台等它出现后重新启用，
            // 让 mpv 自己处理指针（箭头 / 播放时自动隐藏）。mpv 已禁用输入绑定，且点击不会夺走焦点。
            _ = EnableMpvChildWhenReadyAsync(child);
            DiagLog.Write($"win mpv initialized: clientApi={mpv.ApiVersionText}, hwnd=0x{child.ToInt64():X}");
            return true;
        }
        catch (Exception ex)
        {
            DiagLog.Write("win mpv init failed: " + ex);
            _vm.ReportStatus("播放器初始化失败：" + ex.Message);
            return false;
        }
    }

    /// <summary>挂接播放源：壳层只经接口持有播放器，不依赖 MpvPlayer 具体类型（ADR-0008）。</summary>
    private void SetPlayer(IPlaybackSourcePlayer player)
    {
        _player = player;
        _source.Player = player;
    }

    private async Task EnableMpvChildWhenReadyAsync(IntPtr host)
    {
        try
        {
            for (int i = 0; i < 300 && !_closing; i++)
            {
                if (host != _mpvHwnd)
                    return;
                IntPtr mpvChild = Win32.FindChildWindow(host, "mpv");
                if (mpvChild != IntPtr.Zero)
                {
                    bool ok = Win32.EnableWindow(mpvChild, true);
                    DiagLog.Write($"win mpv child enabled: hwnd=0x{mpvChild.ToInt64():X} ok={ok}");
                    return;
                }
                await Task.Delay(20);
            }
            if (!_closing)
                DiagLog.Write("win mpv child not found within wait window");
        }
        catch (Exception ex)
        {
            DiagLog.Write("win mpv child enable failed: " + ex.Message);
        }
    }

    private void RepositionChild()
    {
        if (_mainHwnd == IntPtr.Zero || _mpvHwnd == IntPtr.Zero || PlayerRoot.Visibility != Visibility.Visible)
            return;
        if (!Win32.GetClientRect(_mainHwnd, out var client) || client.Right <= 0 || client.Bottom <= 0)
            return;
        // 不用 TransformToVisual(null)（WinUI 3 会抛 0x8000FFFF）：客户区 + 工具栏/底部各栏（时间轴、播控、状态栏）实际高度 × DPI 算子窗口矩形
        double scale = Win32.GetDpiForWindow(_mainHwnd) / 96.0;
        int top = (int)Math.Round(Toolbar.ActualHeight * scale);
        int bottomReserve = (int)Math.Round(
            (StatusBarHost.ActualHeight + TimelineHost.ActualHeight + PlaybackBar.ActualHeight) * scale);
        int panelReserve = EditPanel.Visibility == Visibility.Visible ? (int)Math.Round(EditPanel.ActualWidth * scale) : 0;
        Win32.PositionChild(_mpvHwnd, 0, top, Math.Max(1, client.Right - panelReserve), client.Bottom - top - bottomReserve);
    }

    private void WirePlayerEvents(MpvPlayer player)
    {
        void OnUi(Action action) => _dispatcher.TryEnqueue(() =>
        {
            if (_closing || !ReferenceEquals(_player, player))
                return;
            action();
        });
        player.FileLoaded += _ => OnUi(_source.OnFileLoaded);
        player.FileLoadFailed += message => OnUi(() => OnFileLoadFailed(message));
        player.PositionChanged += seconds => OnUi(() =>
        {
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
        player.DurationChanged += duration => OnUi(() =>
        {
            if (_source.UpdateDurationIfUnset(duration))
                _vm.DurationSeconds = duration;
        });
        player.PausedChanged += paused => OnUi(() => ApplyPlaybackUi(paused, player.EofReached));
        player.EofChanged += eof => OnUi(
            () => ApplyPlaybackUi(player.IsPaused, eof, eof && _source.Duration > 0 ? _source.Duration : null));
        player.HwdecChanged += _ => OnUi(UpdatePlaybackBadge);
        player.VideoCodecChanged += _ => OnUi(UpdatePlaybackBadge);
        player.DimensionsChanged += _ => OnUi(UpdatePlaybackBadge);
    }

    private void OnFileLoadFailed(string message)
    {
        if (_source.OnFileLoadFailed(message))
            return;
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
            return RejectFallback($"应用内播放失败（{reason}），未找到原片，无法用系统播放器兜底");
        if (!IsVideoPath(path))
            return RejectFallback($"应用内播放失败（{reason}），非视频文件不调用系统播放器兜底：{Path.GetFileName(path)}");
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

    private bool RejectFallback(string message)
    {
        _vm.ReportStatus(message);
        return false;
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
            parts.Add($"{w}×{h}");
        if (_player.VideoCodec.Length > 0)
            parts.Add(ShortCodecName(_player.VideoCodec));
        string hw = _player.HwdecCurrent;
        parts.Add(hw switch
        {
            "" => "解码信息…",
            "no" => "软件解码",
            _ => $"{hw.ToUpperInvariant()} 硬解",
        });
        if (_vm.IsEnded)
            parts.Add("已播放完毕");
        _vm.PlaybackBadge = string.Join(" · ", parts);
    }

    private static string ShortCodecName(string codec)
    {
        if (string.IsNullOrEmpty(codec))
            return "";
        int idx = codec.IndexOf(" / ", StringComparison.Ordinal);
        if (idx > 0)
            codec = codec[..idx];
        idx = codec.IndexOf(" (", StringComparison.Ordinal);
        if (idx > 0)
            codec = codec[..idx];
        return codec.Trim();
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => TogglePlayPause();

    private void TogglePlayPause()
    {
        if (_player is null || !_vm.HasFile)
            return;
        if (_player.IsPaused)
        {
            // 片尾重播判定同时看 eof-reached、界面结束态与近似片尾位置，避免属性事件先后竞争导致“点了没反应”
            bool atEnd = _player.EofReached || _vm.IsEnded
                         || (_source.Duration > 0 && _player.Position >= _source.Duration - 0.05);
            if (atEnd)
                _player.SeekExact(0);
            _player.SetPaused(false);
            ApplyPlaybackUi(false, false, atEnd ? 0 : null);
        }
        else
        {
            _player.SetPaused(true);
            ApplyPlaybackUi(true, false);
            SaveWatchProgressNow();
        }
    }

    /// <summary>暂停/切回媒体库/关闭时把当前播放位置（秒）写回当前条目；仅原片已加载且已入库时写入。</summary>
    private void SaveWatchProgressNow()
    {
        long? entryId = _currentEntryId;
        var player = _player;
        if (entryId is not long id || player is null || !player.IsInitialized || string.IsNullOrEmpty(player.CurrentPath))
            return;
        try
        {
            double position = player.Position;
            if (double.IsNaN(position) || double.IsInfinity(position) || position <= 0)
                return;
            AppServices.Library.RecordWatchProgress(id, position);
        }
        catch (Exception ex)
        {
            DiagLog.Write("record watch progress failed: " + ex.Message);
        }
    }

    private void HandleRelativeSeek(double delta)
    {
        if (_player is null || !_vm.HasFile)
            return;
        double target = Math.Max(0, _player.Position + delta);
        if (_source.Duration > 0 && target > _source.Duration - 0.05)
            target = Math.Max(0, _source.Duration - 0.05);
        MarkSeekedAwayFromEnd(target);
        RequestKeyframeWindow(target);
        _player.SeekExact(target);
    }

    private void MarkSeekedAwayFromEnd(double target)
    {
        if (!_vm.IsEnded && !_player!.EofReached)
            return;
        if (_source.Duration > 0 && target >= _source.Duration - 0.02)
            return;
        ApplyPlaybackUi(_player!.IsPaused, false);
    }

    private bool CanScrub => !_closing && _player != null && _vm.HasFile;

    private void HandleTimelineScrubStarted(double seconds)
    {
        if (!CanScrub)
            return;
        // 单击任意位置：精确 seek；播放页恢复播放，剪辑台保持暂停（暂停点进度条只 seek）
        MarkSeekedAwayFromEnd(seconds);
        RequestKeyframeWindow(seconds);
        _player!.SeekExact(seconds);
        if (!_edit.IsEditing && (_player.IsPaused || _player.EofReached))
        {
            _player.SetPaused(false);
            ApplyPlaybackUi(false, _source.Duration > 0 && seconds >= _source.Duration - 0.02);
        }
    }

    private void HandleTimelineScrubPreview(double seconds)
    {
        if (!CanScrub)
            return;
        MarkSeekedAwayFromEnd(seconds);
        _player!.SeekKeyframe(seconds);
    }

    private void HandleTimelineScrubCompleted(double seconds)
    {
        if (!CanScrub)
            return;
        MarkSeekedAwayFromEnd(seconds);
        RequestKeyframeWindow(seconds);
        _player!.SeekExact(seconds);
    }

    private void OnQualitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressQualityEvents)
            return;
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
            return;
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

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _closing = true;
        SaveWatchProgressNow();
        _source.CancelProxyJob();
        StopKeyframeSession();
        try
        {
            // 关闭阶段只清理剪辑会话，不触发页面导航与媒体库刷新
            TeardownEditSession();
        }
        catch
        {
            /* 关闭阶段忽略剪辑台退出异常 */
        }
        Dispose();
        _vm.PropertyChanged -= OnVmPropertyChanged;
        AppServices.Settings.Changed -= OnSettingsChanged;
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
        => _ = task.ContinueWith(
            t => DiagLog.Write($"{context}: " + (t.Exception?.GetBaseException().Message ?? "faulted")),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 40)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition())
                    return true;
            }
            catch
            {
                /* 忽略瞬时异常 */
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
