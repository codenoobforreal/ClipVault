using System.Diagnostics;
using ClipVault.Media;

namespace ClipVault.Playback;

// 播放源播放器 seam：覆盖壳层与状态机实际使用的能力集。MpvPlayer 是其唯一生产 adapter，
// libmpv 细节（wid 初始化、事件循环、属性观测）留在 adapter 内部，不进入本接口。
// 音量/静音实时写入口（SetVolume/SetMute）按 ADR-0001 第 3 条在此显式保留：由播放器实时写入，
// 防抖落盘在界面调度层，设置提交路径不得绕过。
public interface IPlaybackSourcePlayer : IDisposable
{
    // —— 播放控制（PlaybackSourceMachine 使用） ——
    string CurrentPath { get; }
    double Position { get; }
    bool IsPaused { get; }
    bool EofReached { get; }
    void LoadFile(string path);
    void SeekExact(double seconds);
    void SetPaused(bool paused);

    // —— 实时写入口（ADR-0001 第 3 条） ——
    void SetVolume(int percent);
    void SetMute(bool muted);

    // —— 即时生效参数 ——
    void SeekKeyframe(double seconds);
    void SetPreviewScaling(string mode);
    void SetHardwareDecode(bool enabled);

    // —— 观测（界面展示与自测共用） ——
    bool IsInitialized { get; }
    double Duration { get; }
    long VideoWidth { get; }
    long VideoHeight { get; }
    string VideoCodec { get; }
    string HwdecCurrent { get; }
    string ApiVersionText { get; }
    IReadOnlyList<string> GetRecentLogs(int max = 80);

    // —— 诊断探针（自测取证：读取播放器内部属性） ——
    string? GetPropertyString(string name);
}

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

// 播放源状态机：原片/代理播放源、画质档位解析、代理任务生命周期与换源恢复/失败回退；mpv 与代理生成由适配器注入。
public sealed class PlaybackSourceMachine
{
    public const string SourceKey = "source";

    private readonly IPlaybackSourceHost _host;
    private readonly Func<ProxyService> _proxyProvider;
    private readonly string _ffmpegPath;
    private int _seq, _sourceVideoHeight;
    private bool _currentIsProxy, _awaitingResume, _resumePaused, _pendingIsSwitch, _pendingIsProxy;
    private double _resumePos;
    private string _currentSourceLabel = "原片", _pendingPath = "", _pendingLabel = "原片", _lastLoadedPath = "";
    private ProxyJob? _proxyJob;
    private long _lastProxyGenMs = -1, _fileLoadedSeq;

    public PlaybackSourceMachine(IPlaybackSourceHost host, Func<ProxyService> proxyProvider, string ffmpegPath)
    {
        _host = host;
        _proxyProvider = proxyProvider;
        _ffmpegPath = ffmpegPath ?? "";
    }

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

    public int BeginOpen()
    {
        int seq = ++_seq;
        CancelProxyJob();
        (_pendingIsSwitch, _awaitingResume) = (false, false);
        _host.SetProxyStatus("");
        _host.SetHasFile(false);
        return seq;
    }

    public bool IsCurrentOpen(int seq) => seq == _seq;

    public void SetOpenedMedia(string path, string fingerprint, double duration, int sourceVideoHeight)
    {
        (OriginalPath, Fingerprint, Duration, _sourceVideoHeight) = (path, fingerprint, duration, sourceVideoHeight);
        (_pendingPath, _pendingLabel, _pendingIsProxy, _pendingIsSwitch, _awaitingResume, _currentSourceLabel, _currentIsProxy, _lastProxyGenMs) =
            (path, "原片", false, false, false, "原片", false, -1);
    }

    public void LoadOriginal()
    {
        if (OriginalPath is { } p) Player?.LoadFile(p);
    }

    public bool UpdateDurationIfUnset(double dur)
    {
        if (Duration > 0 || dur <= 0) return false;
        Duration = dur;
        return true;
    }

    public void OnFileLoaded()
    {
        if (_host.IsClosing || Player == null) return;
        _fileLoadedSeq++;
        _lastLoadedPath = _pendingPath;
        if (_pendingIsSwitch)
        {
            (_pendingIsSwitch, _awaitingResume, _currentIsProxy, _currentSourceLabel) = (false, false, _pendingIsProxy, _pendingLabel);
            double pos = _resumePos;
            bool paused = _resumePaused;
            bool atEnd = paused && Duration > 0 && pos >= Duration - 0.05;
            if (pos > 0.01) Player.SeekExact(pos);
            Player.SetPaused(paused);
            _host.ApplyPlaybackUi(paused, atEnd, pos);
            _host.SetStatus("");
            return;
        }
        // 初次加载（打开文件）：默认只播原片，不自动生成代理；用户主动选代理档位时才按需生成
        (_currentIsProxy, _currentSourceLabel) = (false, "原片");
        _host.SetHasFile(true);
        _host.SetStatus("");
        Player.SetPaused(false);
        _host.ApplyPlaybackUi(false, false);
        string wanted = _host.SelectedQualityKey;
        if (wanted.Length > 0 && wanted != SourceKey) _host.PostToUi(() => SelectQuality(wanted));
    }

    public bool OnFileLoadFailed(string message)
    {
        _host.Log($"file load failed: {message} (pendingSwitch={_pendingIsSwitch}, pendingPath={_pendingPath})");
        if (!_pendingIsSwitch) return false;
        bool failedProxy = _pendingIsProxy;
        (_pendingIsSwitch, _awaitingResume) = (false, false);
        if (!failedProxy || OriginalPath == null || Player == null) return false;
        _host.SetSelectedQualitySilently(SourceKey);
        _host.SetProxyStatus("代理加载失败，已回退原片");
        _host.SetStatus("代理加载失败，已回退原片：" + message);
        (_currentIsProxy, _currentSourceLabel, _pendingIsSwitch, _pendingIsProxy, _pendingPath, _pendingLabel, _awaitingResume, _resumePos, _resumePaused) =
            (false, "原片", true, false, OriginalPath, "原片", true, 0, false);
        Player.LoadFile(OriginalPath);
        return true;
    }

    public static int QualityToHeight(string key) =>
        key switch
        {
            "1080p" => 1080,
            "720p" => 720,
            "480p" => 480,
            _ => 0,
        };
    private int CurrentSelectedHeight() => _host.SelectedQualityKey == SourceKey ? 0 : QualityToHeight(_host.SelectedQualityKey);
    public int EffectiveProxyHeight(int requestedHeight) =>
        Math.Max((_sourceVideoHeight > 0 ? Math.Min(requestedHeight, _sourceVideoHeight) : requestedHeight) & ~1, 2);
    public string ProxyPathFor(int effectiveHeight) => ProxyService.ProxyPath(Fingerprint, effectiveHeight);

    public void SelectQuality(string key)
    {
        if (_host.IsClosing || Player == null || OriginalPath == null || !_host.HasFile) return;
        if (key == SourceKey)
        {
            Activate(OriginalPath, "原片", false, "");
            return;
        }
        int h = QualityToHeight(key);
        if (h <= 0) return;
        string proxyPath = ProxyPathFor(EffectiveProxyHeight(h));
        if (ProxyService.IsUsableFile(proxyPath))
        {
            Activate(proxyPath, $"{h}p 代理", true, $"{h}p 代理已就绪");
            return;
        }
        EnsureProxyJob(h);
    }

    private void Activate(string path, string label, bool isProxy, string proxyStatus)
    {
        CancelProxyJob();
        _host.SetProxyStatus(proxyStatus);
        SwitchSource(path, label, isProxy);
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
        if (running != null
            && !running.Task.IsCompleted
            && running.EffectiveHeight == eh
            && running.Seq == _seq
            && running.Fingerprint == Fingerprint)
        {
            running.RequestedHeight = requestedHeight; // 复用进行中的任务，仅更新档位标签
            return;
        }
        if (ProxyService.IsUsableFile(ProxyPathFor(eh))) return;
        CancelProxyJob();
        var job = new ProxyJob
        {
            RequestedHeight = requestedHeight,
            EffectiveHeight = eh,
            Fingerprint = Fingerprint,
            Seq = _seq,
            SourcePath = OriginalPath,
            Cts = new CancellationTokenSource(),
        };
        // 代理后台静默生成：不在每次进度事件上打扰 UI，只在开始/完成时给状态栏一行提示
        IProgress<ProxyProgress>? progress = null;
        job.Sw.Restart();
        double duration = Duration;
        var ct = job.Cts.Token;
        var proxyService = _proxyProvider();
        job.Task = Task.Run(() => proxyService.EnsureProxyAsync(job.SourcePath, job.Fingerprint, job.EffectiveHeight, duration, progress, ct));
        _proxyJob = job;
        _host.SetProxyStatus($"正在后台生成 {requestedHeight}p 代理（不影响播放）");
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
        if (job != null)
        {
            try
            {
                job.Cts.Cancel();
            }
            catch
            {
                /* 忽略 */
            }
        }
    }

    private void OnProxyJobCompleted(ProxyJob job, Task<string> task)
    {
        if (_host.IsClosing) return;
        job.Sw.Stop();
        job.GenMs = job.Sw.ElapsedMilliseconds;
        if (_proxyJob == job) _proxyJob = null;
        if (job.Cts.IsCancellationRequested || task.IsCanceled || job.Seq != _seq || job.Fingerprint != Fingerprint) return;
        if (task.IsFaulted)
        {
            string msg = task.Exception?.GetBaseException().Message ?? "未知错误";
            _host.Log("proxy job failed: " + msg);
            if (CurrentSelectedHeight() == job.RequestedHeight)
            {
                _host.SetSelectedQualitySilently(SourceKey);
                _host.SetProxyStatus("代理生成失败，已回退原片");
                _host.SetStatus("代理生成失败：" + msg);
            }
            else _host.SetProxyStatus("代理生成失败");
            return;
        }
        _lastProxyGenMs = job.GenMs;
        string path = task.Result;
        _host.Log($"proxy ready: {path} ({job.EffectiveHeight}p, {job.GenMs} ms)");
        _host.SetProxyStatus($"{job.RequestedHeight}p 代理已就绪");
        if (CurrentSelectedHeight() == job.RequestedHeight) SwitchSource(path, $"{job.RequestedHeight}p 代理", true);
    }

    private void SwitchSource(string path, string label, bool isProxy)
    {
        var player = Player;
        if (player == null || (_awaitingResume && PathEquals(_pendingPath, path))) return;
        if (!_awaitingResume && PathEquals(player.CurrentPath, path))
        {
            if (_currentIsProxy != isProxy || _currentSourceLabel != label)
            {
                (_currentIsProxy, _currentSourceLabel) = (isProxy, label);
                _host.RefreshPlaybackBadge();
            }
            return;
        }
        double pos = player.Position;
        pos = double.IsNaN(pos) || pos < 0 ? 0 : Duration > 0 && pos > Duration ? Duration : pos;
        (_resumePos, _resumePaused, _pendingIsSwitch, _pendingIsProxy, _pendingPath, _pendingLabel, _awaitingResume) =
            (pos, player.IsPaused || player.EofReached, true, isProxy, path, label, true);
        _host.SetStatus($"正在切换至 {label}…");
        player.LoadFile(path);
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private sealed class ProxyJob
    {
        public int RequestedHeight;
        public int EffectiveHeight;
        public int Seq;
        public string Fingerprint = "";
        public string SourcePath = "";
        public CancellationTokenSource Cts = null!;
        public Stopwatch Sw = new();
        public long GenMs = -1;
        public Task<string> Task = null!;
    }
}
