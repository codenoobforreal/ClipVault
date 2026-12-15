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

public partial class MainWindow : Window
{
    private sealed class ProxyJob
    {
        public int RequestedHeight;
        public int EffectiveHeight;
        public string Fingerprint = "";
        public int Seq;
        public string SourcePath = "";
        public CancellationTokenSource Cts = null!;
        public Stopwatch Sw = new();
        public long GenMs = -1;
        public Task<string> Task = null!;
    }

    private readonly MainViewModel _vm = new();
    private readonly MediaTools _tools;
    private readonly AppConfig _config;
    private readonly LibraryStore _libraryStore;
    private ProxyService _proxyService;
    private long? _currentEntryId;

    /// <summary>自测可替换播放器文件选择器来源；生产为空时使用 Avalonia 原生文件选择器。</summary>
    public Func<Task<string?>>? PlayerFilePickerOverride { get; set; }

    /// <summary>最近一次通过「系统播放器打开」启动的进程（自测观察与清理用）。</summary>
    public Process? LastSystemPlayerProcess { get; private set; }

    private MpvPlayer? _player;
    private string? _originalPath;
    private string _fingerprint = "";
    private MediaInfo? _mediaInfo;
    private double _duration;
    private int _sourceVideoHeight;
    private int _seq;

    private string _currentSourceLabel = "原片";
    private bool _currentIsProxy;

    private bool _awaitingResume;
    private double _resumePos;
    private bool _resumePaused;
    private bool _pendingIsSwitch;
    private bool _pendingIsProxy;
    private string _pendingPath = "";
    private string _pendingLabel = "原片";

    private ProxyJob? _proxyJob;
    private long _lastProxyGenMs = -1;
    private bool _suppressQualityEvents;
    private bool _closing;

    private long _fileLoadedSeq;
    private string _lastLoadedPath = "";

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
        _proxyService = new ProxyService(_tools.FfmpegPath);

        VideoHost.HwndCreated += OnVideoHostCreated;
        VideoHost.HwndDestroyed += OnVideoHostDestroyed;
        Timeline.ScrubStarted += HandleTimelineScrubStarted;
        Timeline.ScrubPreview += HandleTimelineScrubPreview;
        Timeline.ScrubCompleted += HandleTimelineScrubCompleted;

        LibraryView.BackToPlayerRequested += ShowPlayerView;
        LibraryView.OpenInPlayerRequested += entry => _ = OpenEntryInPlayerAsync(entry);
        LibraryView.EditRequested += entry => _ = OpenEntryInEditorAsync(entry);
        LibraryView.SystemOpenRequested += OpenEntryWithSystemPlayer;
        if (AppServices.LibraryError.Length == 0) LibraryView.UseStore(_libraryStore);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOverFiles);
        AddHandler(DragDrop.DropEvent, OnDropFiles);

        InitQualityOptions();
        var problems = new List<string>(_tools.Problems);
        if (AppServices.LibraryError.Length > 0) problems.Add(AppServices.LibraryError);
        _vm.NoticeText = string.Join("；", problems);
        _vm.StatusText = "点击「打开视频」或将视频文件拖入窗口";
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

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        CancelProxyJob();
        try { ExitEditMode(); } catch { /* 忽略 */ }
        try
        {
            _player?.Dispose();
        }
        catch (Exception ex)
        {
            DiagLog.Write("player dispose failed: " + ex.Message);
        }
        _player = null;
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
            _vm.StatusText = "播放器尚未就绪，请稍后重试";
    }

    // ---------------------------------------------------------------- 媒体库 / 播放器视图切换

    public void ShowPlayerView()
    {
        if (LibraryView.IsVisible) LibraryView.IsVisible = false;
        if (!PlayerRoot.IsVisible) PlayerRoot.IsVisible = true;
    }

    public void ShowLibraryView()
    {
        if (_editing) ExitEditMode();
        if (_player is { IsInitialized: true } && _player.CurrentPath.Length > 0)
        {
            try
            {
                _player.SetPaused(true);
                SyncPausedUi(true);
            }
            catch
            {
                // 忽略
            }
        }
        PlayerRoot.IsVisible = false;
        LibraryView.IsVisible = true;
        LibraryView.RefreshFromStore();
        DiagLog.Write($"library ready: entries={LibraryView.ViewModel.Entries.Count}; root={AppPaths.Root}");
    }

    private void OnShowLibraryClick(object? sender, RoutedEventArgs e) => ShowLibraryView();

    private async Task OpenEntryInPlayerAsync(LibraryEntry entry)
    {
        ShowPlayerView();
        if (entry.IsOnline || File.Exists(entry.FilePath))
            await OpenWhenReadyAsync(entry.FilePath);
        else
            LibraryView.SetDetailMessage("原片处于丢失状态，无法在应用内播放：" + entry.FilePath);
    }

    private void OpenEntryWithSystemPlayer(LibraryEntry entry)
    {
        LastSystemPlayerProcess = null;
        var err = SystemPlayer.Open(entry.FilePath, null, p => LastSystemPlayerProcess = p);
        if (err != null)
        {
            LibraryView.SetDetailMessage("系统播放器打开失败：" + err);
            return;
        }
        LibraryView.SetDetailMessage("");
        LibraryView.SetStatus($"已用系统默认播放器打开：{Path.GetFileName(entry.FilePath)}");
    }

    // ---------------------------------------------------------------- 播放器宿主

    private void OnVideoHostCreated(IntPtr hwnd)
    {
        if (_tools.LibmpvPath.Length == 0)
        {
            _vm.StatusText = "未找到 libmpv-2.dll，无法初始化播放器（请检查 runtime/libmpv/win-x64 或 config.json）";
            return;
        }
        try
        {
            MpvNative.RegisterResolver(_tools.LibmpvPath);
            var player = new MpvPlayer();
            WirePlayerEvents(player);
            player.Initialize(hwnd);
            _player = player;
            DiagLog.Write($"mpv initialized: clientApi={player.ApiVersionText}, hwnd=0x{hwnd.ToInt64():X}");
        }
        catch (Exception ex)
        {
            DiagLog.Write("mpv init failed: " + ex);
            _vm.StatusText = "播放器初始化失败：" + ex.Message;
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
                _vm.PositionSeconds = _duration > 0 ? _duration : sec;
                return;
            }
            _vm.SetPosition(sec);
        });
        p.DurationChanged += dur => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            if (_duration <= 0 && dur > 0)
            {
                _duration = dur;
                _vm.DurationSeconds = dur;
            }
        });
        p.PausedChanged += paused => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            SyncPausedUi(paused);
        });
        p.EofChanged += eof => Dispatcher.UIThread.Post(() =>
        {
            if (_closing || !ReferenceEquals(_player, p)) return;
            _vm.IsEnded = eof;
            if (eof && _duration > 0) _vm.PositionSeconds = _duration;
            SyncPausedUi(p.IsPaused);
            UpdatePlaybackBadge();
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

    private void SyncPausedUi(bool paused)
    {
        _vm.IsPaused = paused;
        // 注意：不在这里因 paused=false 清除 IsEnded——mpv 的 eof-reached 与 pause 属性事件先后顺序不固定，
        // eof 事件到达时 pause 可能尚未更新；结束态由显式重播/跳转/换源和 eof-reached=false 清除。
        _vm.PlayPauseLabel = !paused ? "暂停" : (_vm.IsEnded ? "重播" : "播放");
    }

    private void UpdatePlaybackBadge()
    {
        if (_player == null || !_vm.HasFile)
        {
            _vm.PlaybackBadge = "";
            return;
        }

        var parts = new List<string> { _currentSourceLabel };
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
                            Patterns = new[]
                            {
                                "*.mp4", "*.mkv", "*.mov", "*.m4v", "*.avi", "*.ts", "*.m2ts", "*.mts",
                                "*.webm", "*.flv", "*.wmv", "*.mpg", "*.mpeg", "*.vob", "*.3gp",
                            },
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
            _vm.StatusText = "打开文件失败：" + ex.Message;
        }
    }

    private void OnDragOverFiles(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618 // Avalonia 11.3 仍支持 Data；DataTransfer 新 API 留待后续迁移
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
#pragma warning restore CS0618
    }

    private async void OnDropFiles(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618
        var files = e.Data.GetFiles();
#pragma warning restore CS0618
        var path = files?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => !string.IsNullOrEmpty(p));
        if (!string.IsNullOrEmpty(path)) await OpenWhenReadyAsync(path!);
    }

    public async Task OpenFileAsync(string path)
    {
        if (_closing) return;
        if (_editing) ExitEditMode();
        _systemFallbackAttempted = false;
        if (_player == null || !_player.IsInitialized)
        {
            _vm.StatusText = _tools.LibmpvPath.Length == 0
                ? "未找到 libmpv-2.dll，无法播放（请检查 runtime/libmpv/win-x64 或 config.json）"
                : "播放器尚未就绪，请稍后重试";
            return;
        }
        if (!File.Exists(path))
        {
            _vm.StatusText = "文件不存在：" + path;
            return;
        }
        path = Path.GetFullPath(path);

        int seq = ++_seq;
        CancelProxyJob();
        _pendingIsSwitch = false;
        _awaitingResume = false;
        _vm.ProxyStatusText = "";
        _vm.StatusText = $"正在读取媒体信息：{Path.GetFileName(path)}";
        _vm.HasFile = false;

        MediaInfo? info = null;
        if (_tools.FfprobePath.Length > 0)
        {
            try
            {
                info = await MediaProbe.ProbeAsync(_tools.FfprobePath, path);
            }
            catch (Exception ex)
            {
                DiagLog.Write("probe failed: " + ex.Message);
            }
        }
        if (seq != _seq || _closing) return;

        string fp;
        try
        {
            fp = await Task.Run(() => Fingerprint.ComputeQuick(path));
        }
        catch (Exception ex)
        {
            DiagLog.Write("fingerprint failed: " + ex.Message);
            fp = $"size{new FileInfo(path).Length:x}";
        }
        if (seq != _seq || _closing) return;

        // 打开本地视频即触发入库：新文件创建条目，已在库中则直接复用（按路径或内容指纹匹配）
        _currentEntryId = null;
        if (AppServices.LibraryError.Length == 0)
        {
            try
            {
                var res = await Task.Run(() => _libraryStore.Ingest(path, info, fp));
                _currentEntryId = res.EntryId;
                DiagLog.Write($"open ingest {(res.Created ? "created" : "existing")}: id={res.EntryId} path={path}");
            }
            catch (Exception ex)
            {
                DiagLog.Write("open ingest failed: " + ex.Message);
            }
        }
        if (seq != _seq || _closing) return;

        _mediaInfo = info;
        _originalPath = path;
        _fingerprint = fp;
        _duration = info?.Duration ?? 0;
        _sourceVideoHeight = info?.Video?.Height ?? 0;
        _pendingPath = path;
        _pendingLabel = "原片";
        _pendingIsProxy = false;
        _currentSourceLabel = "原片";
        _currentIsProxy = false;
        _lastProxyGenMs = -1;

        _vm.ResetForNewFile(_duration);
        _vm.MediaInfoText = MediaProbe.BuildSummary(info);
        _vm.StatusText = $"正在加载：{Path.GetFileName(path)}";
        UpdatePlaybackBadge();

        _player.LoadFile(path);

        if (_tools.FfprobePath.Length > 0)
        {
            var ffprobe = _tools.FfprobePath;
            _ = Task.Run(async () =>
            {
                var kfs = await KeyframeService.GetKeyframesAsync(ffprobe, path);
                Dispatcher.UIThread.Post(() =>
                {
                    if (seq == _seq && !_closing) _vm.Keyframes = kfs;
                });
            });
        }
    }

    // ---------------------------------------------------------------- mpv 回调（UI 线程）

    private void OnFileLoaded()
    {
        if (_closing || _player == null) return;

        _fileLoadedSeq++;
        _lastLoadedPath = _pendingPath;

        if (_pendingIsSwitch)
        {
            _pendingIsSwitch = false;
            _awaitingResume = false;
            _currentIsProxy = _pendingIsProxy;
            _currentSourceLabel = _pendingLabel;

            double pos = _resumePos;
            bool paused = _resumePaused;
            bool atEnd = paused && _duration > 0 && pos >= _duration - 0.05;
            _vm.IsEnded = atEnd;
            if (pos > 0.01) _player.SeekExact(pos);
            _player.SetPaused(paused);
            SyncPausedUi(paused);
            _vm.PositionSeconds = pos;
            _vm.StatusText = "";
            UpdatePlaybackBadge();
            return;
        }

        // 初次加载（打开文件）
        _currentIsProxy = false;
        _currentSourceLabel = "原片";
        _vm.HasFile = true;
        _vm.StatusText = "";
        _vm.IsEnded = false;
        _player.SetPaused(false);
        SyncPausedUi(false);
        UpdatePlaybackBadge();

        // 默认只播原片，不自动生成代理；用户主动选择代理档位时才按需生成
        var wanted = _vm.SelectedQuality;
        if (wanted != null && wanted.Key != "source")
        {
            var opt = wanted;
            Dispatcher.UIThread.Post(() => OnQualitySelected(opt));
        }
    }

    private void OnFileLoadFailed(string message)
    {
        DiagLog.Write($"file load failed: {message} (pendingSwitch={_pendingIsSwitch}, pendingPath={_pendingPath})");

        if (_pendingIsSwitch)
        {
            bool failedProxy = _pendingIsProxy;
            _pendingIsSwitch = false;
            _awaitingResume = false;

            if (failedProxy && _originalPath != null && _player != null)
            {
                // 代理加载失败：自动回退原片
                SetSelectedQualitySilently("source");
                _vm.ProxyStatusText = "代理加载失败，已回退原片";
                _vm.StatusText = "代理加载失败，已回退原片：" + message;
                _currentIsProxy = false;
                _currentSourceLabel = "原片";
                _pendingIsSwitch = true;
                _pendingIsProxy = false;
                _pendingPath = _originalPath;
                _pendingLabel = "原片";
                _awaitingResume = true;
                _resumePos = 0;
                _resumePaused = false;
                _player.LoadFile(_originalPath);
                return;
            }
        }

        _vm.HasFile = false;
        // libmpv 应用内播放失败：兜底用系统默认播放器打开原片（每次打开文件只尝试一次）
        if (!_systemFallbackAttempted && !_closing && _originalPath != null)
        {
            _systemFallbackAttempted = true;
            if (TrySystemFallback(message)) return;
            return;
        }
        _vm.StatusText = "加载失败：" + message;
    }

    // ---------------------------------------------------------------- 画质档位与代理

    private void OnQualitySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressQualityEvents) return;
        if (QualityBox.SelectedItem is QualityOption opt) OnQualitySelected(opt);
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

    private static int QualityToHeight(string key) => key switch
    {
        "1080p" => 1080,
        "720p" => 720,
        "480p" => 480,
        _ => 0,
    };

    private int CurrentSelectedHeight()
    {
        var key = _vm.SelectedQuality?.Key ?? "source";
        return key == "source" ? 0 : QualityToHeight(key);
    }

    private int EffectiveProxyHeight(int requestedHeight)
    {
        int h = requestedHeight;
        if (_sourceVideoHeight > 0) h = Math.Min(h, _sourceVideoHeight);
        if ((h & 1) != 0) h -= 1;
        return Math.Max(h, 2);
    }

    private string ProxyPathFor(int effectiveHeight) => ProxyService.ProxyPath(_fingerprint, effectiveHeight);

    private void OnQualitySelected(QualityOption opt)
    {
        if (_closing || _player == null || _originalPath == null || !_vm.HasFile) return;

        if (opt.Key == "source")
        {
            CancelProxyJob();
            _vm.ProxyStatusText = "";
            _ = SwitchSourceAsync(_originalPath, "原片", false);
            return;
        }

        int h = QualityToHeight(opt.Key);
        if (h <= 0) return;
        int eh = EffectiveProxyHeight(h);
        string proxyPath = ProxyPathFor(eh);

        if (ProxyService.IsUsableFile(proxyPath))
        {
            CancelProxyJob();
            _vm.ProxyStatusText = $"{h}p 代理已就绪";
            _ = SwitchSourceAsync(proxyPath, $"{h}p 代理", true);
            return;
        }

        EnsureProxyJob(h);
    }

    private void EnsureProxyJob(int requestedHeight)
    {
        if (_originalPath == null) return;
        if (_tools.FfmpegPath.Length == 0)
        {
            _vm.ProxyStatusText = "未找到 ffmpeg，无法生成代理";
            return;
        }

        int eh = EffectiveProxyHeight(requestedHeight);
        if (_proxyJob != null && !_proxyJob.Task.IsCompleted && _proxyJob.EffectiveHeight == eh &&
            _proxyJob.Seq == _seq && _proxyJob.Fingerprint == _fingerprint)
        {
            // 复用进行中的任务，仅更新档位标签
            _proxyJob.RequestedHeight = requestedHeight;
            return;
        }

        if (ProxyService.IsUsableFile(ProxyPathFor(eh))) return;

        CancelProxyJob();

        var job = new ProxyJob
        {
            RequestedHeight = requestedHeight,
            EffectiveHeight = eh,
            Fingerprint = _fingerprint,
            Seq = _seq,
            SourcePath = _originalPath,
            Cts = new CancellationTokenSource(),
        };

        var progress = new Progress<ProxyProgress>(p =>
        {
            if (_closing || _proxyJob != job || job.Seq != _seq) return;
            _vm.ProxyStatusText = $"正在生成 {job.RequestedHeight}p 代理 {p.Fraction * 100:0}%";
        });

        job.Sw.Restart();
        string source = job.SourcePath, fp = job.Fingerprint;
        int encodeHeight = job.EffectiveHeight;
        double duration = _duration;
        var ct = job.Cts.Token;
        var proxyService = _proxyService;

        job.Task = Task.Run(() => proxyService.EnsureProxyAsync(source, fp, encodeHeight, duration, progress, ct));
        _proxyJob = job;
        _vm.ProxyStatusText = $"正在生成 {requestedHeight}p 代理 0%";

        _ = job.Task.ContinueWith(
            t => Dispatcher.UIThread.Post(() => OnProxyJobCompleted(job, t)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void CancelProxyJob()
    {
        var job = _proxyJob;
        _proxyJob = null;
        if (job == null) return;
        try
        {
            job.Cts.Cancel();
        }
        catch
        {
            // 忽略
        }
    }

    private void OnProxyJobCompleted(ProxyJob job, Task<string> task)
    {
        if (_closing) return;
        job.Sw.Stop();
        job.GenMs = job.Sw.ElapsedMilliseconds;

        if (job.Cts.IsCancellationRequested || task.IsCanceled)
        {
            if (_proxyJob == job) _proxyJob = null;
            return;
        }

        if (job.Seq != _seq || job.Fingerprint != _fingerprint)
        {
            if (_proxyJob == job) _proxyJob = null;
            return;
        }

        if (task.IsFaulted)
        {
            if (_proxyJob == job) _proxyJob = null;
            string msg = task.Exception?.GetBaseException().Message ?? "未知错误";
            DiagLog.Write("proxy job failed: " + msg);
            if (CurrentSelectedHeight() == job.RequestedHeight)
            {
                SetSelectedQualitySilently("source");
                _vm.ProxyStatusText = "代理生成失败，已回退原片";
                _vm.StatusText = "代理生成失败：" + msg;
            }
            else
            {
                _vm.ProxyStatusText = "代理生成失败";
            }
            return;
        }

        if (_proxyJob == job) _proxyJob = null;
        _lastProxyGenMs = job.GenMs;
        string path = task.Result;
        DiagLog.Write($"proxy ready: {path} ({job.EffectiveHeight}p, {job.GenMs} ms)");
        _vm.ProxyStatusText = $"{job.RequestedHeight}p 代理已就绪";

        if (CurrentSelectedHeight() == job.RequestedHeight)
            _ = SwitchSourceAsync(path, $"{job.RequestedHeight}p 代理", true);
    }

    // ---------------------------------------------------------------- 原片/代理切换

    private Task SwitchSourceAsync(string path, string label, bool isProxy)
    {
        if (_player == null) return Task.CompletedTask;

        if (_awaitingResume && PathEquals(_pendingPath, path)) return Task.CompletedTask;

        if (!_awaitingResume && PathEquals(_player.CurrentPath, path))
        {
            if (_currentIsProxy != isProxy || _currentSourceLabel != label)
            {
                _currentIsProxy = isProxy;
                _currentSourceLabel = label;
                UpdatePlaybackBadge();
            }
            return Task.CompletedTask;
        }

        double pos = _player.Position;
        if (double.IsNaN(pos) || pos < 0) pos = 0;
        if (_duration > 0 && pos > _duration) pos = _duration;
        bool paused = _player.IsPaused || _player.EofReached;

        _resumePos = pos;
        _resumePaused = paused;
        _pendingIsSwitch = true;
        _pendingIsProxy = isProxy;
        _pendingPath = path;
        _pendingLabel = label;
        _awaitingResume = true;
        _vm.StatusText = $"正在切换至 {label}…";
        _player.LoadFile(path);
        return Task.CompletedTask;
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
            SyncPausedUi(false);
        }
        UpdatePlaybackBadge();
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
                         || (_duration > 0 && _player.Position >= _duration - 0.05);
            if (atEnd)
            {
                _player.SeekExact(0);
                _vm.PositionSeconds = 0;
                _vm.IsEnded = false;
                UpdatePlaybackBadge();
            }
            _player.SetPaused(false);
            SyncPausedUi(false);
        }
        else
        {
            _player.SetPaused(true);
            SyncPausedUi(true);
        }
    }

    private void HandleRelativeSeek(double delta)
    {
        if (_player == null || !_vm.HasFile) return;
        double target = _player.Position + delta;
        if (target < 0) target = 0;
        if (_duration > 0 && target > _duration - 0.05) target = Math.Max(0, _duration - 0.05);
        MarkSeekedAwayFromEnd(target);
        _player.SeekExact(target);
    }

    /// <summary>seeker 离开片尾时立即清除结束态并刷新按钮文案（不必等待 mpv eof-reached 属性事件）。</summary>
    private void MarkSeekedAwayFromEnd(double target)
    {
        if (!_vm.IsEnded && !_player!.EofReached) return;
        if (_duration > 0 && target >= _duration - 0.02) return;
        _vm.IsEnded = false;
        SyncPausedUi(_player!.IsPaused);
        UpdatePlaybackBadge();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (!PlayerRoot.IsVisible || _player == null || !_vm.HasFile) return;
        // 画质下拉展开时把按键让给下拉列表；收起时即使 ComboBox 持有焦点，播控快捷键也优先
        if (QualityBox.IsDropDownOpen) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;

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
}
