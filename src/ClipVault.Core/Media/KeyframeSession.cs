using ClipVault.Config;

namespace ClipVault.Media;

/// <summary>
/// 单个视频的关键帧渐进加载会话（仅在剪辑台内创建并运行，退出剪辑即释放取消）：
///  - 优先轨：按播放头/跳转位置探测 ±<see cref="WindowRadiusSeconds"/> 窗口（正常优先级，供时间轴刻度与拖拽预览参考）；
///  - 后台轨：以 BelowNormal 优先级、可配置线程数顺序扫全片（只读 packet 标志、不解码），逐条补齐并按节流发布；
///  - 兜底：packet 路径全片无关键帧或首关键帧明显偏晚时改用解码路径重扫；窗口遇到 N/A/负时间戳时改用解码路径重探；
///  - 缓存：打开先查 <see cref="KeyframeCache"/>，全量完成后写回；半成品只留在内存，退出或换片即丢弃；
///  - 进入剪辑台：<see cref="EnsureCompleteAsync"/> 等后台轨补齐，保证裁剪点校验基于全量列表。
/// <see cref="Changed"/> 可能来自后台线程，界面侧需自行切回 UI 线程。
/// </summary>
public sealed class KeyframeSession : IDisposable
{
    /// <summary>优先窗口的默认半径（秒）：播放头前后各取这么多；默认值唯一来源为 AppConfig。</summary>
    public const double WindowRadiusSeconds = AppConfig.DefaultKeyframeWindowSeconds;
    /// <summary>窗口探测比目标窗口多读的时长（秒），抵消 ffprobe seek 落在前一个关键帧造成的起点偏移。</summary>
    public const double WindowProbeExtraSeconds = 10;
    /// <summary>全片首个关键帧晚于该秒数时，判定 packet 结果可疑并触发解码路径兜底重扫。</summary>
    public const double FirstKeyframeLateSeconds = 1.0;
    private const int PublishEveryCount = 200;
    private const int PublishIntervalMs = 250;

    private readonly string _ffprobePath;
    private readonly string _filePath;
    private readonly KeyframeCache? _cache;
    private readonly IMediaProcess _process;
    private readonly IMediaStreamProcess _streamProcess;
    private readonly double _windowRadiusSeconds;
    private readonly int _threads;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private readonly SortedSet<double> _times = new();
    private readonly List<(double Start, double End)> _covered = new();
    private double _scanFrontier;
    private bool _complete;
    private bool _done;
    private bool _started;
    private bool _disposed;
    private Task<IReadOnlyList<double>>? _backgroundTask;
    private CancellationTokenSource? _windowCts;
    private double _windowCenter = double.NaN;
    private int _publishedCount;
    private long _lastPublishTick;

    public string FilePath => _filePath;

    /// <summary>事件载荷为当前已解析关键帧的升序快照。</summary>
    public event Action<IReadOnlyList<double>>? Changed;

    public KeyframeSession(
        string ffprobePath,
        string filePath,
        KeyframeCache? cache = null,
        IMediaProcess? process = null,
        IMediaStreamProcess? streamProcess = null,
        double windowRadiusSeconds = AppConfig.DefaultKeyframeWindowSeconds,
        int threads = AppConfig.DefaultKeyframeThreads)
    {
        _ffprobePath = ffprobePath ?? "";
        _filePath = string.IsNullOrWhiteSpace(filePath) ? "" : Path.GetFullPath(filePath);
        _cache = cache;
        _process = process ?? SystemMediaProcess.Instance;
        _streamProcess = streamProcess ?? SystemMediaProcess.Instance;
        _windowRadiusSeconds = double.IsNaN(windowRadiusSeconds) || double.IsInfinity(windowRadiusSeconds)
            ? AppConfig.DefaultKeyframeWindowSeconds
            : Math.Clamp(windowRadiusSeconds, AppConfig.MinKeyframeWindowSeconds, AppConfig.MaxKeyframeWindowSeconds);
        _threads = Math.Clamp(threads, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads);
    }

    public bool IsComplete
    {
        get { lock (_gate) return _complete; }
    }

    public int Count
    {
        get { lock (_gate) return _times.Count; }
    }

    public IReadOnlyList<double> Snapshot()
    {
        lock (_gate)
        {
            var list = new double[_times.Count];
            _times.CopyTo(list);
            return list;
        }
    }

    /// <summary>开始后台加载：先查缓存，未命中则低优先级流式扫描全片。幂等。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
            _backgroundTask = Task.Run(RunBackgroundAsync);
        }
    }

    /// <summary>
    /// 请求优先解析 center 附近 ±窗口半径的窗口。
    /// 已覆盖区间或后台扫描已越过时不重复探测；新的不相邻请求会取消上一个窗口探针。
    /// </summary>
    public void RequestWindow(double centerSeconds)
    {
        if (double.IsNaN(centerSeconds) || double.IsInfinity(centerSeconds)) return;
        centerSeconds = Math.Max(0, centerSeconds);
        double start;
        double end;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed || !_started || _complete || _done) return;
            if (string.IsNullOrEmpty(_ffprobePath) || !File.Exists(_ffprobePath) || !File.Exists(_filePath)) return;
            start = Math.Max(0, centerSeconds - _windowRadiusSeconds);
            end = centerSeconds + _windowRadiusSeconds;
            if (IsCoveredLocked(start, end)) return;
            if (!double.IsNaN(_windowCenter) && Math.Abs(_windowCenter - centerSeconds) < _windowRadiusSeconds * 0.5) return;
            try
            {
                _windowCts?.Cancel();
            }
            catch
            {
                // 上一次探针可能已结束并释放
            }
            cts = new CancellationTokenSource();
            _windowCts = cts;
            _windowCenter = centerSeconds;
        }
        _ = Task.Run(() => RunWindowProbeAsync(start, end, cts));
    }

    /// <summary>等待后台全量扫描完成并返回完整列表（命中缓存立即返回）；失败时返回当前已解析部分。</summary>
    public async Task<IReadOnlyList<double>> EnsureCompleteAsync()
    {
        Task<IReadOnlyList<double>>? bg;
        lock (_gate)
        {
            if (!_started && !_disposed)
            {
                _started = true;
                _backgroundTask = Task.Run(RunBackgroundAsync);
            }
            bg = _backgroundTask;
        }
        if (bg is null) return Snapshot();
        try
        {
            return await bg.ConfigureAwait(false);
        }
        catch
        {
            return Snapshot();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? windowCts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            windowCts = _windowCts;
            _windowCts = null;
            _windowCenter = double.NaN;
        }
        try
        {
            windowCts?.Cancel();
        }
        catch
        {
            // 探针已结束
        }
        try
        {
            _lifetime.Cancel();
        }
        catch
        {
            // 已取消
        }
        _lifetime.Dispose();
    }

    // ---------------------------------------------------------------- 后台全量扫描

    private async Task<IReadOnlyList<double>> RunBackgroundAsync()
    {
        CancellationToken ct = _lifetime.Token;
        try
        {
            if (string.IsNullOrWhiteSpace(_ffprobePath) || string.IsNullOrWhiteSpace(_filePath)
                || !File.Exists(_ffprobePath) || !File.Exists(_filePath))
            {
                FinishBackground(success: false);
                return Snapshot();
            }

            var identity = TryFileIdentity();
            if (_cache is not null && identity is { } cachedId
                && _cache.TryGet(_filePath, cachedId.Size, cachedId.MtimeTicks, out var cached)
                && cached.Count > 0)
            {
                lock (_gate)
                {
                    foreach (double t in cached) _times.Add(t);
                    _scanFrontier = double.PositiveInfinity;
                    _complete = true;
                    _done = true;
                }
                Publish(force: true);
                return Snapshot();
            }

            bool ok = await RunFullStreamScanAsync(KeyframeService.BuildFullScanArgs(_filePath, _threads), ct).ConfigureAwait(false);
            var snapshot = Snapshot();
            bool suspicious = !ok || snapshot.Count == 0 || snapshot[0] > FirstKeyframeLateSeconds;
            if (suspicious)
            {
                // 兜底：容器索引缺失或片头时间戳异常时，用解码路径（best_effort 时间戳）重扫
                lock (_gate)
                {
                    _times.Clear();
                    _scanFrontier = 0;
                    _publishedCount = 0;
                }
                ok = await RunFullStreamScanAsync(KeyframeService.BuildDecodeScanArgs(_filePath, _threads), ct).ConfigureAwait(false);
                snapshot = Snapshot();
            }
            if (ok && identity is { } saveId && snapshot.Count > 0)
            {
                _cache?.Put(_filePath, saveId.Size, saveId.MtimeTicks, snapshot);
            }
            FinishBackground(success: ok);
            Publish(force: true);
            return snapshot;
        }
        catch (OperationCanceledException)
        {
            return Snapshot();
        }
        catch
        {
            FinishBackground(success: false);
            return Snapshot();
        }
    }

    private async Task<bool> RunFullStreamScanAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var res = await _streamProcess
            .RunStreamAsync(_ffprobePath, args, OnScanLine, MediaProcessPriority.BelowNormal, ct)
            .ConfigureAwait(false);
        return res.ExitCode == 0;
    }

    private void OnScanLine(string line)
    {
        if (KeyframeService.TryParsePacketLine(line) is not double t) return;
        lock (_gate)
        {
            _times.Add(t);
            if (t > _scanFrontier) _scanFrontier = t;
        }
        Publish(force: false);
    }

    private void FinishBackground(bool success)
    {
        CancellationTokenSource? windowCts = null;
        lock (_gate)
        {
            _done = true;
            if (success)
            {
                _complete = true;
                _scanFrontier = double.PositiveInfinity;
                windowCts = _windowCts;
                _windowCts = null;
                _windowCenter = double.NaN;
            }
        }
        if (windowCts is not null)
        {
            try
            {
                windowCts.Cancel();
            }
            catch
            {
                // 探针已结束
            }
        }
    }

    private (long Size, long MtimeTicks)? TryFileIdentity()
    {
        try
        {
            var fi = new FileInfo(_filePath);
            return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- 优先窗口探针

    private async Task RunWindowProbeAsync(double start, double end, CancellationTokenSource cts)
    {
        try
        {
            double length = (end - start) + WindowProbeExtraSeconds;
            var args = KeyframeService.BuildWindowArgs(_filePath, start, length, _threads);
            var res = await _process.RunAsync(_ffprobePath, args, ct: cts.Token).ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            if (res.ExitCode != 0) return;
            var found = new List<double>();
            bool suspicious = false;
            foreach (var raw in res.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (KeyframeService.TryParsePacketLine(raw) is double t)
                {
                    found.Add(t);
                }
                else if (KeyframeService.IsKeyframeLineWithInvalidTime(raw))
                {
                    suspicious = true;
                }
            }
            if (suspicious)
            {
                // 窗口内关键帧的 packet 时间戳为 N/A 或负值：改用解码路径重探同一窗口
                var decodeArgs = KeyframeService.BuildDecodeWindowArgs(_filePath, start, length, _threads);
                var decodeRes = await _process.RunAsync(_ffprobePath, decodeArgs, ct: cts.Token).ConfigureAwait(false);
                cts.Token.ThrowIfCancellationRequested();
                if (decodeRes.ExitCode != 0) return;
                found = KeyframeService.Parse(decodeRes.Stdout).ToList();
            }
            lock (_gate)
            {
                if (_disposed) return;
                foreach (double t in found) _times.Add(t);
                _covered.Add((start, end));
                MergeCoveredLocked();
            }
            Publish(force: true);
        }
        catch (OperationCanceledException)
        {
            // 被更新的窗口请求或全量完成取消
        }
        catch
        {
            // 窗口探针失败不影响后台全量补齐
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_windowCts, cts))
                {
                    _windowCts = null;
                    _windowCenter = double.NaN;
                }
            }
            cts.Dispose();
        }
    }

    // ---------------------------------------------------------------- 内部状态

    private bool IsCoveredLocked(double start, double end)
    {
        if (end <= _scanFrontier + 1e-3) return true;
        foreach (var (s, e) in _covered)
        {
            if (start >= s - 1e-3 && end <= e + 1e-3) return true;
        }
        return false;
    }

    private void MergeCoveredLocked()
    {
        if (_covered.Count <= 1) return;
        _covered.Sort((a, b) => a.Start.CompareTo(b.Start));
        int write = 0;
        for (int read = 1; read < _covered.Count; read++)
        {
            var cur = _covered[write];
            var next = _covered[read];
            if (next.Start <= cur.End + 1e-3)
            {
                _covered[write] = (cur.Start, Math.Max(cur.End, next.End));
            }
            else
            {
                _covered[++write] = next;
            }
        }
        _covered.RemoveRange(write + 1, _covered.Count - write - 1);
    }

    private void Publish(bool force)
    {
        IReadOnlyList<double> snapshot;
        lock (_gate)
        {
            if (_disposed) return;
            int count = _times.Count;
            long now = Environment.TickCount64;
            if (!force && _publishedCount > 0 && count - _publishedCount < PublishEveryCount
                && now - _lastPublishTick < PublishIntervalMs)
            {
                return;
            }
            _publishedCount = count;
            _lastPublishTick = now;
            var copy = new double[count];
            _times.CopyTo(copy);
            snapshot = copy;
        }
        try
        {
            Changed?.Invoke(snapshot);
        }
        catch
        {
            // 订阅方异常不得中断扫描
        }
    }
}
