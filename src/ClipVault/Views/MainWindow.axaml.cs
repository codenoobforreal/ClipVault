using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.ViewModels;

namespace ClipVault.Views;

public partial class MainWindow : Window, IDisposable
{
    private readonly MainViewModel _vm = new();
    private readonly MediaTools _tools;
    private readonly AppConfig _config;
    private readonly LibraryStore _libraryStore;
    private readonly LibraryIntake _intake;
    private ProxyService _proxyService;
    private long? _currentEntryId;
    private readonly PlaybackSourceMachine _source;

    /// <summary>同程序集自测可替换播放器文件选择器来源；生产为空时使用 Avalonia 原生文件选择器。</summary>
    private Func<Task<string?>>? PlayerFilePickerOverride { get; set; }

    /// <summary>最近一次通过「系统播放器打开」启动的进程（同程序集自测观察与清理用）。</summary>
    private Process? LastSystemPlayerProcess { get; set; }

    private MpvPlayer? _player;
    private MediaInfo? _mediaInfo;
    private bool _suppressQualityEvents;
    private bool _closing;

    private string? _startupFile;
    private bool _startEdit;
    private string? _selfTestVideo;
    private string? _selfTestLibraryVideo;
    private string? _selfTestM2Video;
    private string? _selfTestM3Video;
    private string? _selfTestM4Video;
    private string? _selfTestM5Video;
    private string? _selfTestMediaVideo;
    private string? _selfTestEofVideo;
    private int _selfTestM5Count = 1000;
    private string? _selfTestReportPath;
    private bool _selfTestProxyFailure;
    private int _selfTestProxyHeight = 720;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        // 播控快捷键走隧道阶段：画质下拉收起时即使 ComboBox 持有焦点也由播控优先处理
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        _tools = AppServices.Tools;
        _config = AppServices.Config;
        _libraryStore = AppServices.Library;
        _intake = new LibraryIntake(_libraryStore, _tools.FfprobePath);
        _proxyService = new ProxyService(_tools.FfmpegPath);
        _source = new PlaybackSourceMachine(new PlaybackSourceHost(this), () => _proxyService, _tools.FfmpegPath);
        _edit = new EditWorkspace(_vm, new EditWorkspaceUi(this), _tools.FfmpegPath, _tools.FfprobePath);

        VideoHost.HwndCreated += OnVideoHostCreated;
        VideoHost.HwndDestroyed += OnVideoHostDestroyed;
        Timeline.ScrubStarted += HandleTimelineScrubStarted;
        Timeline.ScrubPreview += HandleTimelineScrubPreview;
        Timeline.ScrubCompleted += HandleTimelineScrubCompleted;

        LibraryView.BackToPlayerRequested += ShowPlayerView;
        LibraryView.OpenInPlayerRequested += entry => _ = OpenEntryInPlayerAsync(entry);
        LibraryView.EditRequested += entry => _ = OpenEntryInEditorAsync(entry);
        LibraryView.SystemOpenRequested += OpenEntryWithSystemPlayer;
        if (AppServices.LibraryError.Length == 0) LibraryView.Workspace.UseStore(_libraryStore);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOverFiles);
        AddHandler(DragDrop.DropEvent, OnDropFiles);

        InitQualityOptions();
        var problems = new List<string>(_tools.Problems);
        if (AppServices.LibraryError.Length > 0) problems.Add(AppServices.LibraryError);
        _vm.ReportBlockingNotice(string.Join("；", problems));
        _vm.ReportStatus("点击「打开视频」或将视频文件拖入窗口");
        ParseCommandLine(App.CommandLineArgs);
    }

    // ---------------------------------------------------------------- 启动参数

    private void ParseCommandLine(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--selftest" && i + 1 < args.Length)
            {
                _selfTestVideo = args[++i];
                continue;
            }
            if (a == "--selftest-report" && i + 1 < args.Length)
            {
                _selfTestReportPath = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest=", StringComparison.Ordinal))
            {
                _selfTestVideo = a["--selftest=".Length..];
                continue;
            }
            if (a == "--start-edit")
            {
                _startEdit = true;
                continue;
            }
            if (a == "--selftest-proxy-failure")
            {
                _selfTestProxyFailure = true;
                continue;
            }
            if (a == "--selftest-library" && i + 1 < args.Length)
            {
                _selfTestLibraryVideo = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-library=", StringComparison.Ordinal))
            {
                _selfTestLibraryVideo = a["--selftest-library=".Length..];
                continue;
            }
            if (a == "--selftest-m2" && i + 1 < args.Length)
            {
                _selfTestM2Video = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-m2=", StringComparison.Ordinal))
            {
                _selfTestM2Video = a["--selftest-m2=".Length..];
                continue;
            }
            if (a == "--selftest-m3" && i + 1 < args.Length)
            {
                _selfTestM3Video = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-m3=", StringComparison.Ordinal))
            {
                _selfTestM3Video = a["--selftest-m3=".Length..];
                continue;
            }
            if (a == "--selftest-m4" && i + 1 < args.Length)
            {
                _selfTestM4Video = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-m4=", StringComparison.Ordinal))
            {
                _selfTestM4Video = a["--selftest-m4=".Length..];
                continue;
            }
            if (a == "--selftest-m5" && i + 1 < args.Length)
            {
                _selfTestM5Video = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-m5=", StringComparison.Ordinal))
            {
                _selfTestM5Video = a["--selftest-m5=".Length..];
                continue;
            }
            if (a == "--selftest-media" && i + 1 < args.Length)
            {
                _selfTestMediaVideo = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-media=", StringComparison.Ordinal))
            {
                _selfTestMediaVideo = a["--selftest-media=".Length..];
                continue;
            }
            if (a == "--selftest-eof" && i + 1 < args.Length)
            {
                _selfTestEofVideo = args[++i];
                continue;
            }
            if (a.StartsWith("--selftest-eof=", StringComparison.Ordinal))
            {
                _selfTestEofVideo = a["--selftest-eof=".Length..];
                continue;
            }
            if (a == "--selftest-m5-count" && i + 1 < args.Length && int.TryParse(args[++i], out var m5Count))
            {
                _selfTestM5Count = m5Count;
                continue;
            }
            if (a == "--selftest-proxy-height" && i + 1 < args.Length && int.TryParse(args[++i], out var proxyHeight))
            {
                _selfTestProxyHeight = proxyHeight is 480 or 720 or 1080 ? proxyHeight : 720;
                continue;
            }
            if (a.StartsWith("--selftest-proxy-height=", StringComparison.Ordinal)
                && int.TryParse(a["--selftest-proxy-height=".Length..], out var proxyHeightEq))
            {
                _selfTestProxyHeight = proxyHeightEq is 480 or 720 or 1080 ? proxyHeightEq : 720;
                continue;
            }
            if (a.StartsWith("--", StringComparison.Ordinal)) continue;
            if (_startupFile == null && File.Exists(a)) _startupFile = a;
        }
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
        var def = _vm.QualityOptions.FirstOrDefault(o => o.Key == _config.DefaultQuality) ?? _vm.QualityOptions[0];
        _vm.SelectedQuality = def;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_selfTestEofVideo != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-eof-report.json");
            _ = RunEofSelfTestAsync(_selfTestEofVideo, reportPath);
        }
        else if (_selfTestMediaVideo != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-media-report.json");
            _ = RunMediaSelfTestAsync(_selfTestMediaVideo, reportPath);
        }
        else if (_selfTestM5Video != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-m5-report.json");
            _ = RunM5SelfTestAsync(_selfTestM5Video, reportPath);
        }
        else if (_selfTestM4Video != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-m4-report.json");
            _ = RunM4SelfTestAsync(_selfTestM4Video, reportPath);
        }
        else if (_selfTestM3Video != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-m3-report.json");
            _ = RunM3SelfTestAsync(_selfTestM3Video, reportPath);
        }
        else if (_selfTestM2Video != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-m2-report.json");
            _ = RunM2SelfTestAsync(_selfTestM2Video, reportPath);
        }
        else if (_selfTestLibraryVideo != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-library-report.json");
            _ = RunLibrarySelfTestAsync(_selfTestLibraryVideo, reportPath);
        }
        else if (_selfTestVideo != null)
        {
            var reportPath = _selfTestReportPath ?? Path.Combine(AppPaths.Root, "selftest-report.json");
            _ = _selfTestProxyFailure
                ? RunProxyFailureSelfTestAsync(_selfTestVideo, reportPath)
                : RunSelfTestAsync(_selfTestVideo, reportPath);
        }
        else if (_startupFile != null)
        {
            _ = OpenStartupFileAsync(_startupFile);
        }
        else
        {
            ShowLibraryView();
        }
    }

    /// <summary>释放窗口持有的可释放资源（剪辑台缩略图取消源）；窗口关闭与显式释放共用，幂等。</summary>
    public void Dispose()
    {
        var cts = _thumbCts;
        _thumbCts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* 已取消或已释放 */ }
        cts.Dispose();
        GC.SuppressFinalize(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _source.CancelProxyJob();
        try { ExitEditMode(); } catch { /* 忽略 */ }
        Dispose();
        try
        {
            _player?.Dispose();
        }
        catch (Exception ex)
        {
            DiagLog.Write("player dispose failed: " + ex.Message);
        }
        _player = null;
        _source.Player = null;
        base.OnClosed(e);
    }

    private async Task OpenStartupFileAsync(string path)
    {
        await OpenWhenReadyAsync(path);
        if (!_startEdit) return;
        await WaitUntilAsync(
            () => _vm.HasFile && _player != null && PathEquals(_player.CurrentPath, Path.GetFullPath(path)),
            15000, 30);
        if (_vm.HasFile)
        {
            await EnterEditModeAsync();
            await WaitUntilAsync(() => Timeline.ThumbnailStrip != null, 15000, 50);
        }
    }

    private async Task OpenWhenReadyAsync(string path)
    {
        ShowPlayerView();
        if (await WaitUntilAsync(() => _player is { IsInitialized: true }, 5000))
            await OpenFileAsync(path);
        else
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
    }

    // ---------------------------------------------------------------- 媒体库 / 播放器视图切换

    public void ShowPlayerView()
    {
        if (LibraryView.IsVisible) LibraryView.IsVisible = false;
        if (!PlayerRoot.IsVisible) PlayerRoot.IsVisible = true;
    }

    public void ShowLibraryView()
    {
        if (_edit.IsEditing) ExitEditMode();
        if (_player is { IsInitialized: true } && _player.CurrentPath.Length > 0)
        {
            try
            {
                _player.SetPaused(true);
                ApplyPlaybackUi(true, _player?.EofReached ?? false);
            }
            catch
            {
                // 忽略
            }
        }
        PlayerRoot.IsVisible = false;
        LibraryView.IsVisible = true;
        LibraryView.Workspace.RefreshFromStore();
        DiagLog.Write($"library ready: entries={LibraryView.Workspace.ViewModel.Entries.Count}; root={AppPaths.Root}");
    }

    private void OnShowLibraryClick(object? sender, RoutedEventArgs e) => ShowLibraryView();

    private async Task OpenEntryInPlayerAsync(LibraryEntry entry)
    {
        ShowPlayerView();
        if (entry.IsOnline || File.Exists(entry.FilePath))
            await OpenWhenReadyAsync(entry.FilePath);
        else
            LibraryView.Workspace.SetDetailMessage("原片处于丢失状态，无法在应用内播放：" + entry.FilePath);
    }

    private void OpenEntryWithSystemPlayer(LibraryEntry entry)
    {
        LastSystemPlayerProcess = null;
        var err = SystemPlayer.Open(entry.FilePath, null, p => LastSystemPlayerProcess = p);
        if (err != null)
        {
            LibraryView.Workspace.SetDetailMessage("系统播放器打开失败：" + err);
            return;
        }
        LibraryView.Workspace.SetDetailMessage("");
        LibraryView.Workspace.SetStatus($"已用系统默认播放器打开：{Path.GetFileName(entry.FilePath)}");
    }

    // ---------------------------------------------------------------- 播放器宿主

    private void OnVideoHostCreated(IntPtr hwnd)
    {
        if (_tools.LibmpvPath.Length == 0)
        {
            _vm.ReportStatus("未找到 libmpv-2.dll，无法初始化播放器（请检查 runtime/libmpv/win-x64 或 config.json）");
            return;
        }
        try
        {
            MpvNative.RegisterResolver(_tools.LibmpvPath);
            var player = new MpvPlayer();
            WirePlayerEvents(player);
            player.Initialize(hwnd);
            _player = player;
            _source.Player = player;
            DiagLog.Write($"mpv initialized: clientApi={player.ApiVersionText}, hwnd=0x{hwnd.ToInt64():X}");
        }
        catch (Exception ex)
        {
            DiagLog.Write("mpv init failed: " + ex);
            _vm.ReportStatus("播放器初始化失败：" + ex.Message);
        }
    }

    private void OnVideoHostDestroyed()
    {
        // 播放器在 OnClosed 中释放；此处仅兜底
        if (_closing) return;
        try
        {
            _player?.Dispose();
        }
        catch
        {
            // 忽略
        }
        _player = null;
        _source.Player = null;
        _vm.HasFile = false;
    }

    private void WirePlayerEvents(MpvPlayer p)
    {
        p.FileLoaded += _ => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && ReferenceEquals(_player, p)) OnFileLoaded();
        });
        p.FileLoadFailed += msg => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && ReferenceEquals(_player, p)) OnFileLoadFailed(msg);
        });
        p.PositionChanged += sec => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            if (_vm.IsEnded && p.EofReached)
            {
                // 片尾停帧时保持进度条与时间显示在完整时长（mpv 最后一条 time-pos 常为 11.99）
                _vm.PositionSeconds = _source.Duration > 0 ? _source.Duration : sec;
                return;
            }
            _vm.SetPosition(sec);
        });
        p.DurationChanged += dur => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            if (_source.UpdateDurationIfUnset(dur))
                _vm.DurationSeconds = dur;
        });
        p.PausedChanged += paused => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            ApplyPlaybackUi(paused, p.EofReached);
        });
        p.EofChanged += eof => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            ApplyPlaybackUi(p.IsPaused, eof, eof && _source.Duration > 0 ? _source.Duration : null);
        });
        p.HwdecChanged += _ => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && ReferenceEquals(_player, p)) UpdatePlaybackBadge();
        });
        p.VideoCodecChanged += _ => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && ReferenceEquals(_player, p)) UpdatePlaybackBadge();
        });
        p.DimensionsChanged += _ => Dispatcher.UIThread.Post(() =>
        {
            if (!_closing && ReferenceEquals(_player, p)) UpdatePlaybackBadge();
        });
    }

    /// <summary>
    /// 播控 UI 状态的唯一入口：暂停、片尾、位置一次写入 MainViewModel.ApplyPlaybackState，
    /// 按钮文案由 MainViewModel.PlayPauseLabel 派生，避免两个属性事件先后到达时分叉。
    /// </summary>
    private void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
    {
        _vm.ApplyPlaybackState(paused, ended, positionSeconds);
        UpdatePlaybackBadge();
    }

    private void UpdatePlaybackBadge()
    {
        if (_player == null || !_vm.HasFile)
        {
            _vm.PlaybackBadge = "";
            return;
        }

        var parts = new List<string> { _source.CurrentSourceLabel };
        long w = _player.VideoWidth, h = _player.VideoHeight;
        if (w > 0 && h > 0) parts.Add($"{w}×{h}");
        if (_player.VideoCodec.Length > 0) parts.Add(ShortCodecName(_player.VideoCodec));
        string hw = _player.HwdecCurrent;
        parts.Add(hw switch
        {
            "" => "解码信息…",
            "no" => "软件解码",
            _ => $"{hw.ToUpperInvariant()} 硬解",
        });
        if (_vm.IsEnded) parts.Add("已播放完毕");
        _vm.PlaybackBadge = string.Join(" · ", parts);
    }

    /// <summary>mpv 的 video-codec 属性可能是描述串（如 "H.264 / AVC / MPEG-4 AVC / ..."），取短名展示。</summary>
    internal static string ShortCodecName(string codec)
    {
        if (string.IsNullOrEmpty(codec)) return "";
        int idx = codec.IndexOf(" / ", StringComparison.Ordinal);
        if (idx > 0) codec = codec[..idx];
        idx = codec.IndexOf(" (", StringComparison.Ordinal);
        if (idx > 0) codec = codec[..idx];
        return codec.Trim();
    }

    // ---------------------------------------------------------------- 打开文件

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        await PickAndOpenAsync();
    }

    private async Task PickAndOpenAsync()
    {
        try
        {
            string? path;
            if (PlayerFilePickerOverride != null)
            {
                path = await PlayerFilePickerOverride();
            }
            else
            {
                var top = GetTopLevel(this);
                if (top?.StorageProvider == null) return;
                var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择视频文件",
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("视频文件")
                        {
                            Patterns = LibraryView.VideoPatterns,
                        },
                        FilePickerFileTypes.All,
                    },
                });
                path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            }
            if (!string.IsNullOrEmpty(path)) await OpenFileAsync(path!);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("打开文件失败：" + ex.Message);
        }
    }

    private void OnDragOverFiles(object? sender, DragEventArgs e)
    {
        // Avalonia 12：拖放数据统一走 DataTransfer / DataFormat
        e.DragEffects = e.DataTransfer.Formats.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDropFiles(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles();
        var path = files?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => !string.IsNullOrEmpty(p));
        if (!string.IsNullOrEmpty(path)) await OpenWhenReadyAsync(path!);
    }

    public async Task OpenFileAsync(string path)
    {
        if (_closing) return;
        if (_edit.IsEditing) ExitEditMode();
        _systemFallbackAttempted = false;
        if (_player == null || !_player.IsInitialized)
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

        // 打开本地视频即触发入库（校验原片 → 探测技术参数 → 内容指纹 → 复用或新建条目），
        // 探测结果同时供播放与界面展示复用，不再重复探测。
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
                    DiagLog.Write($"open ingest {(item.Created ? "created" : "existing")}: id={item.EntryId} path={path}");
                }
                else
                {
                    DiagLog.Write("open ingest skipped: " + (item.Error.Length > 0 ? item.Error : path));
                }
            }
        }
        catch (Exception ex)
        {
            DiagLog.Write("open ingest failed: " + ex.Message);
        }
        if (string.IsNullOrEmpty(fp))
        {
            // 内容指纹计算失败仍允许播放：仅为代理命名提供兜底标识，本次不入库
            try { fp = $"size{new FileInfo(path).Length:x}"; }
            catch { fp = $"size{path.Length:x}"; }
        }
        if (!_source.IsCurrentOpen(seq) || _closing) return;

        _mediaInfo = info;
        double duration = info?.Duration ?? 0;
        _source.SetOpenedMedia(path, fp, duration, info?.Video?.Height ?? 0);

        _vm.ResetForNewFile(duration);
        _vm.MediaInfoText = MediaProbe.BuildSummary(info);
        _vm.ReportStatus($"正在加载：{Path.GetFileName(path)}");
        UpdatePlaybackBadge();

        _source.LoadOriginal();

        if (_tools.FfprobePath.Length > 0)
        {
            var ffprobe = _tools.FfprobePath;
            _ = Task.Run(async () =>
            {
                var kfs = await KeyframeService.GetKeyframesAsync(ffprobe, path);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_source.IsCurrentOpen(seq) && !_closing) _vm.Keyframes = kfs;
                });
            });
        }
    }

    // ---------------------------------------------------------------- mpv 回调（UI 线程）

    private void OnFileLoaded()
    {
        if (_closing || _player == null) return;
        _source.OnFileLoaded();
    }

    private void OnFileLoadFailed(string message)
    {
        if (_source.OnFileLoadFailed(message)) return;

        _vm.HasFile = false;
        // libmpv 应用内播放失败：兜底用系统默认播放器打开原片（每次打开文件只尝试一次）
        if (!_systemFallbackAttempted && !_closing && _source.OriginalPath != null)
        {
            _systemFallbackAttempted = true;
            if (TrySystemFallback(message)) return;
            return;
        }
        _vm.ReportStatus("加载失败：" + message);
    }

    // ---------------------------------------------------------------- 画质档位与代理

    private void OnQualitySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressQualityEvents) return;
        if (QualityBox.SelectedItem is QualityOption opt) _source.SelectQuality(opt.Key);
    }

    private void SetSelectedQualitySilently(string key)
    {
        var opt = _vm.QualityOptions.FirstOrDefault(o => o.Key == key);
        if (opt == null) return;
        _suppressQualityEvents = true;
        try
        {
            QualityBox.SelectedItem = opt;
            _vm.SelectedQuality = opt;
        }
        finally
        {
            _suppressQualityEvents = false;
        }
    }

    private static bool PathEquals(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- 时间轴与播控

    private void HandleTimelineScrubStarted(double seconds)
    {
        if (_closing || _player == null || !_vm.HasFile) return;
        // 单击任意位置：精确 seek 并开始播放（原本暂停或已到片尾则恢复播放）
        MarkSeekedAwayFromEnd(seconds);
        _player.SeekExact(seconds);
        if (_player.IsPaused || _player.EofReached)
        {
            _player.SetPaused(false);
            ApplyPlaybackUi(false, _source.Duration > 0 && seconds >= _source.Duration - 0.02);
        }
    }

    private void HandleTimelineScrubPreview(double seconds)
    {
        if (_closing || _player == null || !_vm.HasFile) return;
        // 拖拽中：关键帧快速 seek
        MarkSeekedAwayFromEnd(seconds);
        _player.SeekKeyframe(seconds);
    }

    private void HandleTimelineScrubCompleted(double seconds)
    {
        if (_closing || _player == null || !_vm.HasFile) return;
        // 松手：精确 seek
        MarkSeekedAwayFromEnd(seconds);
        _player.SeekExact(seconds);
    }

    private void OnPlayPauseClick(object? sender, RoutedEventArgs e) => TogglePlayPause();

    private void TogglePlayPause()
    {
        if (_player == null || !_vm.HasFile) return;
        if (_player.IsPaused)
        {
            // 片尾重播判定同时看 eof-reached、界面结束态与近似片尾位置，避免属性事件先后竞争导致“点了没反应”
            bool atEnd = _player.EofReached || _vm.IsEnded
                         || (_source.Duration > 0 && _player.Position >= _source.Duration - 0.05);
            if (atEnd) _player.SeekExact(0);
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
        if (_player == null || !_vm.HasFile) return;
        double target = _player.Position + delta;
        if (target < 0) target = 0;
        if (_source.Duration > 0 && target > _source.Duration - 0.05) target = Math.Max(0, _source.Duration - 0.05);
        MarkSeekedAwayFromEnd(target);
        _player.SeekExact(target);
    }

    /// <summary>seeker 离开片尾时立即清除结束态并刷新按钮文案（不必等待 mpv eof-reached 属性事件）。</summary>
    private void MarkSeekedAwayFromEnd(double target)
    {
        if (!_vm.IsEnded && !_player!.EofReached) return;
        if (_source.Duration > 0 && target >= _source.Duration - 0.02) return;
        ApplyPlaybackUi(_player!.IsPaused, false);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // 文本输入中不劫持按键（含快捷键），下拉展开时让给下拉列表
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        if (QualityBox.IsDropDownOpen) return;

        // 全局快捷键：Ctrl 组合优先于播控键，且不依赖播放器已加载文件
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            if (e.Key == Key.E && PlayerRoot.IsVisible && _vm.IsEditing && !_vm.IsExporting)
            {
                OnEditExportClick(sender, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
        }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.O:
                    OnOpenClick(sender, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                case Key.L:
                    if (LibraryView.IsVisible) ShowPlayerView(); else ShowLibraryView();
                    e.Handled = true;
                    return;
                case Key.E:
                    if (PlayerRoot.IsVisible) OnEditToggleClick(sender, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                case Key.S:
                    if (LibraryView.IsVisible) LibraryView.Workspace.SaveSelectedMetadata();
                    e.Handled = true;
                    return;
            }
        }

        if (!PlayerRoot.IsVisible || _player == null || !_vm.HasFile) return;

        switch (e.Key)
        {
            case Key.Space:
                TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Left:
                HandleRelativeSeek(-5);
                e.Handled = true;
                break;
            case Key.Right:
                HandleRelativeSeek(5);
                e.Handled = true;
                break;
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

        public void PostToUi(Action action) => Dispatcher.UIThread.Post(action);
        public void SetSelectedQualitySilently(string key) => _w.SetSelectedQualitySilently(key);
        public void SetProxyStatus(string text) => _w._vm.ReportProxyStatus(text);
        public void SetStatus(string text) => _w._vm.ReportStatus(text);
        public void SetHasFile(bool hasFile) => _w._vm.HasFile = hasFile;
        public void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null)
            => _w.ApplyPlaybackUi(paused, ended, positionSeconds);
        public void RefreshPlaybackBadge() => _w.UpdatePlaybackBadge();
        public void Log(string message) => DiagLog.Write(message);
    }

}
