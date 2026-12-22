using System.Diagnostics;
using ClipVault.Library;
using ClipVault.Media;
using ClipVault.Playback;
using ClipVault.ViewModels;
using ClipVault.Win.Native;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace ClipVault.Win;

/// <summary>打开链路模块的对外面：窗口事件、快捷键与自测经此触发打开流程，不直接触碰入库、播放源与媒体库工作区。</summary>
internal interface IVideoOpener
{
    Task PickAndOpenAsync();
    Task OpenWhenReadyAsync(string path);
    Task OpenFileAsync(string path);
    Task HandleDroppedPathsAsync(IReadOnlyList<string> paths);
    void HandleDragOver(DragEventArgs e);
    Task HandleDropAsync(DragEventArgs e);
    Task OpenEntryInPlayerAsync(LibraryEntry entry);
    Task PlaySelectedEntryAsync(LibraryEntry entry);
    void OpenEntryWithSystemPlayer(LibraryEntry entry);
    public Process? LastSystemPlayerProcess { get; set; }
    public MediaInfo? MediaInfo { get; }
    public long? CurrentEntryId { get; }
}

/// <summary>打开链路模块：独占文件打开全链路——文件选择器、拖放、入库探测、播放源装载与系统播放器兜底入口。
/// 窗口能力（句柄、关闭态、剪辑态、库工作区反馈）与打开确认对话框经委托注入，模块不回指窗口。</summary>
internal sealed class VideoOpener : IVideoOpener
{
    private readonly MainViewModel _vm;
    private readonly PlaybackSourceMachine _source;
    private readonly IPlayerController _player;
    private readonly LibraryIntake _intake;
    private readonly MediaTools _tools;
    private readonly Func<IntPtr> _mainHwnd;
    private readonly Func<Func<Task<string?>>?> _pickerOverride;
    private readonly Func<bool> _isEditAwaitingVideo;
    private readonly Action _teardownEditSession;
    private readonly Func<Task> _enterEditModeAsync;
    private readonly Func<bool> _isClosing;
    private readonly Action _showPlayerView;
    private readonly Action _focusPlayerSurface;
    private readonly Action _syncShellChrome;
    private readonly Action<string> _setLibraryDetailMessage;
    private readonly Action<string> _setLibraryStatus;
    private readonly Func<long, Task<bool>> _recordWatchAsync;
    private readonly Func<Task<bool>> _confirmOpenNewFileAsync;

    private MediaInfo? _mediaInfo;
    private long? _currentEntryId;
    private Process? _lastSystemPlayerProcess;

    internal VideoOpener(
        MainViewModel vm,
        PlaybackSourceMachine source,
        IPlayerController player,
        LibraryIntake intake,
        MediaTools tools,
        Func<IntPtr> mainHwnd,
        Func<Func<Task<string?>>?> pickerOverride,
        Func<bool> isEditAwaitingVideo,
        Action teardownEditSession,
        Func<Task> enterEditModeAsync,
        Func<bool> isClosing,
        Action showPlayerView,
        Action focusPlayerSurface,
        Action syncShellChrome,
        Action<string> setLibraryDetailMessage,
        Action<string> setLibraryStatus,
        Func<long, Task<bool>> recordWatchAsync,
        Func<Task<bool>> confirmOpenNewFileAsync)
    {
        _vm = vm;
        _source = source;
        _player = player;
        _intake = intake;
        _tools = tools;
        _mainHwnd = mainHwnd;
        _pickerOverride = pickerOverride;
        _isEditAwaitingVideo = isEditAwaitingVideo;
        _teardownEditSession = teardownEditSession;
        _enterEditModeAsync = enterEditModeAsync;
        _isClosing = isClosing;
        _showPlayerView = showPlayerView;
        _focusPlayerSurface = focusPlayerSurface;
        _syncShellChrome = syncShellChrome;
        _setLibraryDetailMessage = setLibraryDetailMessage;
        _setLibraryStatus = setLibraryStatus;
        _recordWatchAsync = recordWatchAsync;
        _confirmOpenNewFileAsync = confirmOpenNewFileAsync;
    }

    public Process? LastSystemPlayerProcess
    {
        get => _lastSystemPlayerProcess;
        set => _lastSystemPlayerProcess = value;
    }

    public MediaInfo? MediaInfo => _mediaInfo;

    public long? CurrentEntryId => _currentEntryId;

    public async Task PickAndOpenAsync()
    {
        try
        {
            string? path = _pickerOverride() is { } overridePicker
                ? await overridePicker()
                : (await CreatePicker().PickSingleFileAsync())?.Path;
            if (!string.IsNullOrEmpty(path))
                await OpenWhenReadyAsync(path);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("打开文件失败：" + ex.Message);
        }
    }

    private Windows.Storage.Pickers.FileOpenPicker CreatePicker()
    {
        if (_mainHwnd() == IntPtr.Zero)
            throw new InvalidOperationException("主窗口句柄尚未就绪");
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _mainHwnd());
        foreach (string ext in VideoFormats.Extensions)
            picker.FileTypeFilter.Add(ext);
        return picker;
    }

    public void HandleDragOver(DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "打开视频";
    }

    public async Task HandleDropAsync(DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        try
        {
            var paths = new List<string>();
            foreach (var item in await e.DataView.GetStorageItemsAsync())
            {
                // 只收视频文件：非视频（.exe/.bat/.lnk 等）不得进入打开与系统播放器兜底链路
                if (item is Windows.Storage.StorageFile file && file.Path.Length > 0 && VideoFormats.IsVideoPath(file.Path))
                    paths.Add(file.Path);
            }
            await HandleDroppedPathsAsync(paths);
        }
        catch (Exception ex)
        {
            _vm.ReportStatus("拖放处理失败：" + ex.Message);
        }
    }

    public async Task HandleDroppedPathsAsync(IReadOnlyList<string> paths)
    {
        var videos = paths.Where(VideoFormats.IsVideoPath).ToList();
        if (videos.Count == 0)
        {
            _vm.ReportStatus("仅支持拖入视频文件（" + string.Join("、", VideoFormats.Extensions) + "）");
            return;
        }
        if (paths.Count > videos.Count)
            _vm.ReportStatus("已忽略非视频文件，仅打开首个视频：" + Path.GetFileName(videos[0]));
        await OpenWhenReadyAsync(videos[0]);
    }

    public async Task OpenWhenReadyAsync(string path)
    {
        // 空剪辑态下拖入/打开视频：留在剪辑台等待加载完成；其它入口打开视频去播放页
        bool enterEditAfterOpen = _isEditAwaitingVideo();
        if (!enterEditAfterOpen)
            _showPlayerView();
        long seqBefore = _source.FileLoadedSeq;
        if (!await _player.EnsureReadyAsync())
        {
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
            return;
        }
        await OpenFileAsync(path);
        if (!enterEditAfterOpen || !_isEditAwaitingVideo())
            return;
        bool loaded = await WaitUntilAsync(
            () => _source.FileLoadedSeq > seqBefore && _vm.HasFile && _player.Player is not null
                  && PathEquals(_player.Player!.CurrentPath, Path.GetFullPath(path)) && PathEquals(_source.LastLoadedPath, Path.GetFullPath(path)),
            15000, 30);
        if (loaded && _isEditAwaitingVideo())
            await _enterEditModeAsync();
        else if (_isEditAwaitingVideo())
            _vm.ReportStatus("视频已打开但加载未完成，请稍后点击「剪辑」进入剪辑台");
    }

    public async Task OpenFileAsync(string path)
    {
        if (_isClosing())
            return;
        if (!VideoFormats.IsVideoPath(path))
        {
            _vm.ReportStatus("不支持的文件类型：" + Path.GetFileName(path));
            return;
        }
        if (!await _confirmOpenNewFileAsync())
            return;
        // 空剪辑态（尚未打开视频）下拖入/打开首个视频时不能拆剪辑台：TeardownEditSession 会把
        // _editAwaitingVideo 清成 false，导致 OpenWhenReadyAsync 里「加载完成后自动进入剪辑台」
        // 的复查永远不成立，会话永远不启动。
        if (!_isEditAwaitingVideo())
            _teardownEditSession();
        _player.ResetSystemFallback();
        if (_player.Player is not { IsInitialized: true })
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
        _player.SaveWatchProgressNow();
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
        if (!_source.IsCurrentOpen(seq) || _isClosing())
            return;
        _mediaInfo = info;
        double duration = info?.Duration ?? 0;
        _source.SetOpenedMedia(path, fp, duration, info?.Video?.Height ?? 0);
        _vm.ResetForNewFile(duration);
        _vm.TimecodeDisplay = AppServices.Settings.Current.TimecodeDisplay;
        _vm.FrameRate = info?.Video?.Fps ?? 0;
        _vm.MediaInfoText = MediaProbe.BuildSummary(info);
        _vm.ReportStatus($"正在加载：{Path.GetFileName(path)}");
        _player.UpdateBadge();
        _source.LoadOriginal();
        _focusPlayerSurface();
    }

    public async Task OpenEntryInPlayerAsync(LibraryEntry entry)
    {
        _showPlayerView();
        if (await _player.EnsureReadyAsync())
        {
            await OpenFileAsync(entry.FilePath);
            if (File.Exists(entry.FilePath))
                await _recordWatchAsync(entry.Id);
        }
        else
            _vm.ReportStatus("播放器尚未就绪，请稍后重试");
    }

    /// <summary>媒体库「播放选中」：按当前选中条目播放；同一条目已加载则回到播放页继续播放，不同条目则加载新条目并播放。</summary>
    public async Task PlaySelectedEntryAsync(LibraryEntry entry)
    {
        if (!entry.HasOriginalFile || !File.Exists(entry.FilePath))
        {
            _setLibraryDetailMessage("原片处于丢失状态，无法在应用内播放：" + entry.FilePath);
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
        if (_player.Player is { IsInitialized: true } && _vm.HasFile
            && _source.OriginalPath is { Length: > 0 } loaded && PathEquals(loaded, fullPath))
        {
            // 同一已加载条目回播放页：必须走 ShowPlayerView（导航 + 显示播放面 + 同步壳层），
            // 只改导航状态会让 PlayerRoot 停在 Collapsed、媒体库仍可见（播放页看起来没打开）。
            _showPlayerView();
            _focusPlayerSurface();
            _player.ResumePlayback();
            return;
        }
        await OpenEntryInPlayerAsync(entry);
    }

    public void OpenEntryWithSystemPlayer(LibraryEntry entry)
    {
        _lastSystemPlayerProcess = null;
        if (!VideoFormats.IsVideoPath(entry.FilePath))
        {
            _setLibraryDetailMessage("仅支持用系统播放器打开视频文件：" + entry.FilePath);
            return;
        }
        string? err = SystemPlayer.Open(entry.FilePath, null, p => _lastSystemPlayerProcess = p);
        if (err is null)
        {
            _setLibraryDetailMessage("");
            _setLibraryStatus($"已用系统默认播放器打开：{Path.GetFileName(entry.FilePath)}");
        }
        else
            _setLibraryDetailMessage("系统播放器打开失败：" + err);
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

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
