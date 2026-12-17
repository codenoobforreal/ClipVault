using System.Diagnostics;
using ClipVault.Media;

namespace ClipVault.Playback;

/// <summary>播放源状态机所需的播放器适配器（生产为 MpvPlayer，自测可注入假播放器）。</summary>
public interface IPlaybackSourcePlayer
{
    string CurrentPath { get; }
    double Position { get; }
    bool IsPaused { get; }
    bool EofReached { get; }
    void LoadFile(string path);
    void SeekExact(double seconds);
    void SetPaused(bool paused);
}

/// <summary>播放源状态机向宿主回传状态与显示更新的端口（窗口负责写入视图模型与画质下拉框）。</summary>
public interface IPlaybackSourceHost
{
    bool IsClosing { get; }
    bool HasFile { get; }
    string SelectedQualityKey { get; }
    void PostToUi(Action action);
    void SetSelectedQualitySilently(string key);
    void SetProxyStatus(string text);
    void SetStatus(string text);
    void SetHasFile(bool hasFile);
    void ApplyPlaybackUi(bool paused, bool ended, double? positionSeconds = null);
    void RefreshPlaybackBadge();
    void Log(string message);
}

/// <summary>
/// 播放源状态机 module：持有原片 / 代理的播放源、画质档位解析、代理任务生命周期与换源恢复规则。
/// 覆盖：档位 → 有效高度 → 代理路径 → 是否已有可用代理 / 需生成 → 切换目标与恢复位置 / 暂停 / 片尾 →
/// 生成失败 / 加载失败的代理回退原片。mpv 与代理生成作为适配器注入；窗口只转发事件与渲染结果。
/// </summary>
public sealed class PlaybackSourceMachine
{
    public const string SourceKey = "source";

    private readonly IPlaybackSourceHost _host;
    private readonly Func<ProxyService> _proxyProvider;
    private readonly string _ffmpegPath;

    private int _seq;
    private int _sourceVideoHeight;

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

    private long _fileLoadedSeq;
    private string _lastLoadedPath = "";

    public PlaybackSourceMachine(IPlaybackSourceHost host, Func<ProxyService> proxyProvider, string ffmpegPath)
    {
        _host = host;
        _proxyProvider = proxyProvider;
        _ffmpegPath = ffmpegPath ?? "";
    }

    /// <summary>当前播放器适配器（窗口在 mpv 创建 / 销毁时设置；状态机不创建播放器）。</summary>
    public IPlaybackSourcePlayer? Player { get; set; }

    public string? OriginalPath { get; private set; }
    public string Fingerprint { get; private set; } = "";
    public double Duration { get; private set; }
    public string CurrentSourceLabel => _currentSourceLabel;
    public bool IsCurrentProxy => _currentIsProxy;
    public long LastProxyGenMs => _lastProxyGenMs;
    public long FileLoadedSeq => _fileLoadedSeq;
    public string LastLoadedPath => _lastLoadedPath;
    public int Sequence => _seq;
    public bool HasActiveProxyJob => _proxyJob != null;

    /// <summary>开始打开一个新原片：递增序号、取消进行中的代理任务、清空待切换与恢复状态。</summary>
    public int BeginOpen()
    {
        int seq = ++_seq;
        CancelProxyJob();
        _pendingIsSwitch = false;
        _awaitingResume = false;
        _host.SetProxyStatus("");
        _host.SetHasFile(false);
        return seq;
    }

    public bool IsCurrentOpen(int seq) => seq == _seq;

    /// <summary>登记已准备好的原片（探测结果 / 内容指纹 / 时长 / 源高度），随后由 LoadOriginal 交给播放器。</summary>
    public void SetOpenedMedia(string path, string fingerprint, double duration, int sourceVideoHeight)
    {
        OriginalPath = path;
        Fingerprint = fingerprint;
        Duration = duration;
        _sourceVideoHeight = sourceVideoHeight;
        _pendingPath = path;
        _pendingLabel = "原片";
        _pendingIsProxy = false;
        _pendingIsSwitch = false;
        _awaitingResume = false;
        _currentSourceLabel = "原片";
        _currentIsProxy = false;
        _lastProxyGenMs = -1;
    }

    public void LoadOriginal()
    {
        if (OriginalPath != null) Player?.LoadFile(OriginalPath);
    }

    /// <summary>播放器上报时长且原片元数据缺时长时回填；返回是否更新了时长。</summary>
    public bool UpdateDurationIfUnset(double dur)
    {
        if (Duration <= 0 && dur > 0)
        {
            Duration = dur;
            return true;
        }
        return false;
    }

    /// <summary>mpv FileLoaded 事件：完成换源恢复（续播位置 / 暂停 / 片尾）或初次加载并触发按需代理。</summary>
    public void OnFileLoaded()
    {
        if (_host.IsClosing || Player == null) return;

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
            bool atEnd = paused && Duration > 0 && pos >= Duration - 0.05;
            if (pos > 0.01) Player.SeekExact(pos);
            Player.SetPaused(paused);
            _host.ApplyPlaybackUi(paused, atEnd, pos);
            _host.SetStatus("");
            return;
        }

        // 初次加载（打开文件）
        _currentIsProxy = false;
        _currentSourceLabel = "原片";
        _host.SetHasFile(true);
        _host.SetStatus("");
        Player.SetPaused(false);
        _host.ApplyPlaybackUi(false, false);

        // 默认只播原片，不自动生成代理；用户主动选择代理档位时才按需生成
        string wanted = _host.SelectedQualityKey;
        if (wanted.Length > 0 && wanted != SourceKey)
            _host.PostToUi(() => SelectQuality(wanted));
    }

    /// <summary>
    /// mpv FileLoadFailed 事件：代理加载失败时自动回退原片并返回 true（已处理）；
    /// 其他失败返回 false，由宿主决定系统播放器兜底与状态提示。
    /// </summary>
    public bool OnFileLoadFailed(string message)
    {
        _host.Log($"file load failed: {message} (pendingSwitch={_pendingIsSwitch}, pendingPath={_pendingPath})");

        if (_pendingIsSwitch)
        {
            bool failedProxy = _pendingIsProxy;
            _pendingIsSwitch = false;
            _awaitingResume = false;

            if (failedProxy && OriginalPath != null && Player != null)
            {
                // 代理加载失败：自动回退原片
                _host.SetSelectedQualitySilently(SourceKey);
                _host.SetProxyStatus("代理加载失败，已回退原片");
                _host.SetStatus("代理加载失败，已回退原片：" + message);
                _currentIsProxy = false;
                _currentSourceLabel = "原片";
                _pendingIsSwitch = true;
                _pendingIsProxy = false;
                _pendingPath = OriginalPath;
                _pendingLabel = "原片";
                _awaitingResume = true;
                _resumePos = 0;
                _resumePaused = false;
                Player.LoadFile(OriginalPath);
                return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- 画质档位与代理

    public static int QualityToHeight(string key) => key switch
    {
        "1080p" => 1080,
        "720p" => 720,
        "480p" => 480,
        _ => 0,
    };

    private int CurrentSelectedHeight()
    {
        var key = _host.SelectedQualityKey;
        return key == SourceKey ? 0 : QualityToHeight(key);
    }

    /// <summary>有效代理高度：不超过源高度、向下取偶数、至少 2。</summary>
    public int EffectiveProxyHeight(int requestedHeight)
    {
        int h = requestedHeight;
        if (_sourceVideoHeight > 0) h = Math.Min(h, _sourceVideoHeight);
        if ((h & 1) != 0) h -= 1;
        return Math.Max(h, 2);
    }

    /// <summary>指定有效高度对应的代理文件路径（按内容指纹命名）。</summary>
    public string ProxyPathFor(int effectiveHeight) => ProxyService.ProxyPath(Fingerprint, effectiveHeight);

    /// <summary>用户选择画质档位（key 为 source / 1080p / 720p / 480p）。</summary>
    public void SelectQuality(string key)
    {
        if (_host.IsClosing || Player == null || OriginalPath == null || !_host.HasFile) return;

        if (key == SourceKey)
        {
            CancelProxyJob();
            _host.SetProxyStatus("");
            SwitchSource(OriginalPath, "原片", false);
            return;
        }

        int h = QualityToHeight(key);
        if (h <= 0) return;
        int eh = EffectiveProxyHeight(h);
        string proxyPath = ProxyPathFor(eh);

        if (ProxyService.IsUsableFile(proxyPath))
        {
            CancelProxyJob();
            _host.SetProxyStatus($"{h}p 代理已就绪");
            SwitchSource(proxyPath, $"{h}p 代理", true);
            return;
        }

        EnsureProxyJob(h);
    }

    private void EnsureProxyJob(int requestedHeight)
    {
        if (OriginalPath == null) return;
        if (_ffmpegPath.Length == 0)
        {
            _host.SetProxyStatus("未找到 ffmpeg，无法生成代理");
            return;
        }

        int eh = EffectiveProxyHeight(requestedHeight);
        var running = _proxyJob;
        if (running != null && !running.Task.IsCompleted && running.EffectiveHeight == eh &&
            running.Seq == _seq && running.Fingerprint == Fingerprint)
        {
            // 复用进行中的任务，仅更新档位标签
            running.RequestedHeight = requestedHeight;
            return;
        }

        if (ProxyService.IsUsableFile(ProxyPathFor(eh))) return;

        CancelProxyJob();

        string sourcePath = OriginalPath;
        var job = new ProxyJob
        {
            RequestedHeight = requestedHeight,
            EffectiveHeight = eh,
            Fingerprint = Fingerprint,
            Seq = _seq,
            SourcePath = sourcePath,
            Cts = new CancellationTokenSource(),
        };

        var progress = new InlineProgress<ProxyProgress>(p =>
        {
            _host.PostToUi(() =>
            {
                if (_host.IsClosing || _proxyJob != job || job.Seq != _seq) return;
                _host.SetProxyStatus($"正在生成 {job.RequestedHeight}p 代理 {p.Fraction * 100:0}%");
            });
        });

        job.Sw.Restart();
        string source = job.SourcePath, fp = job.Fingerprint;
        int encodeHeight = job.EffectiveHeight;
        double duration = Duration;
        var ct = job.Cts.Token;
        var proxyService = _proxyProvider();

        job.Task = Task.Run(() => proxyService.EnsureProxyAsync(source, fp, encodeHeight, duration, progress, ct));
        _proxyJob = job;
        _host.SetProxyStatus($"正在生成 {requestedHeight}p 代理 0%");

        _ = job.Task.ContinueWith(
            t => _host.PostToUi(() => OnProxyJobCompleted(job, t)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public void CancelProxyJob()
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
        if (_host.IsClosing) return;
        job.Sw.Stop();
        job.GenMs = job.Sw.ElapsedMilliseconds;

        if (job.Cts.IsCancellationRequested || task.IsCanceled)
        {
            if (_proxyJob == job) _proxyJob = null;
            return;
        }

        if (job.Seq != _seq || job.Fingerprint != Fingerprint)
        {
            if (_proxyJob == job) _proxyJob = null;
            return;
        }

        if (task.IsFaulted)
        {
            if (_proxyJob == job) _proxyJob = null;
            string msg = task.Exception?.GetBaseException().Message ?? "未知错误";
            _host.Log("proxy job failed: " + msg);
            if (CurrentSelectedHeight() == job.RequestedHeight)
            {
                _host.SetSelectedQualitySilently(SourceKey);
                _host.SetProxyStatus("代理生成失败，已回退原片");
                _host.SetStatus("代理生成失败：" + msg);
            }
            else
            {
                _host.SetProxyStatus("代理生成失败");
            }
            return;
        }

        if (_proxyJob == job) _proxyJob = null;
        _lastProxyGenMs = job.GenMs;
        string path = task.Result;
        _host.Log($"proxy ready: {path} ({job.EffectiveHeight}p, {job.GenMs} ms)");
        _host.SetProxyStatus($"{job.RequestedHeight}p 代理已就绪");

        if (CurrentSelectedHeight() == job.RequestedHeight)
            SwitchSource(path, $"{job.RequestedHeight}p 代理", true);
    }

    // ---------------------------------------------------------------- 原片 / 代理切换

    private void SwitchSource(string path, string label, bool isProxy)
    {
        var player = Player;
        if (player == null) return;

        if (_awaitingResume && PathEquals(_pendingPath, path)) return;

        if (!_awaitingResume && PathEquals(player.CurrentPath, path))
        {
            if (_currentIsProxy != isProxy || _currentSourceLabel != label)
            {
                _currentIsProxy = isProxy;
                _currentSourceLabel = label;
                _host.RefreshPlaybackBadge();
            }
            return;
        }

        double pos = player.Position;
        if (double.IsNaN(pos) || pos < 0) pos = 0;
        if (Duration > 0 && pos > Duration) pos = Duration;
        bool paused = player.IsPaused || player.EofReached;

        _resumePos = pos;
        _resumePaused = paused;
        _pendingIsSwitch = true;
        _pendingIsProxy = isProxy;
        _pendingPath = path;
        _pendingLabel = label;
        _awaitingResume = true;
        _host.SetStatus($"正在切换至 {label}…");
        player.LoadFile(path);
    }

    private static bool PathEquals(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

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

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public InlineProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
