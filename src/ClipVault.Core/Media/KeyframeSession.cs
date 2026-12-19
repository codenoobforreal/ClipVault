using ClipVault.Config;

namespace ClipVault.Media;

// 单个视频的关键帧渐进加载会话（仅剪辑台内创建，退出剪辑即释放取消）：优先轨探测窗口，后台轨 BelowNormal 顺序扫全片；packet 无结果/首关键帧偏晚或窗口时间戳无效时改用解码路径兜底；全量完成后写 KeyframeCache；Changed 可能来自后台线程。
public sealed class KeyframeSession : IDisposable
{
    public const double WindowRadiusSeconds = AppConfig.DefaultKeyframeWindowSeconds,
        WindowProbeExtraSeconds = 10,
        FirstKeyframeLateSeconds = 1.0;
    private const int PublishEveryCount = 200, PublishIntervalMs = 250;

    private readonly string _ffprobePath, _filePath;
    private readonly KeyframeCache? _cache;
    private readonly IMediaProcess _process;
    private readonly IMediaStreamProcess _streamProcess;
    private readonly double _windowRadiusSeconds;
    private readonly int _threads;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private readonly SortedSet<double> _times = new();
    private readonly List<(double Start, double End)> _covered = new();
    private double _scanFrontier, _windowCenter = double.NaN;
    private bool _complete, _done, _started, _disposed;
    private Task<IReadOnlyList<double>>? _backgroundTask;
    private CancellationTokenSource? _windowCts;
    private int _publishedCount;
    private long _lastPublishTick;

    public string FilePath => _filePath;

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
        (_ffprobePath, _filePath, _cache, _process, _streamProcess) =
        (
            ffprobePath ?? "",
            string.IsNullOrWhiteSpace(filePath) ? "" : Path.GetFullPath(filePath),
            cache,
            process ?? SystemMediaProcess.Instance,
            streamProcess ?? SystemMediaProcess.Instance
        );
        _windowRadiusSeconds = double.IsNaN(windowRadiusSeconds) || double.IsInfinity(windowRadiusSeconds)
            ? AppConfig.DefaultKeyframeWindowSeconds
            : Math.Clamp(windowRadiusSeconds, AppConfig.MinKeyframeWindowSeconds, AppConfig.MaxKeyframeWindowSeconds);
        _threads = Math.Clamp(threads, AppConfig.MinKeyframeThreads, AppConfig.MaxKeyframeThreads);
    }

    public bool IsComplete
    {
        get
        {
            lock (_gate)
            {
                return _complete;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _times.Count;
            }
        }
    }

    public IReadOnlyList<double> Snapshot()
    {
        lock (_gate)
        {
            return [.. _times];
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            StartBackgroundLocked();
        }
    }

    public void RequestWindow(double centerSeconds)
    {
        if (double.IsNaN(centerSeconds) || double.IsInfinity(centerSeconds)) return;
        centerSeconds = Math.Max(0, centerSeconds);
        double start, end;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed
                || !_started
                || _complete
                || _done
                || string.IsNullOrEmpty(_ffprobePath)
                || !File.Exists(_ffprobePath)
                || !File.Exists(_filePath))
                return;
            (start, end) = (Math.Max(0, centerSeconds - _windowRadiusSeconds), centerSeconds + _windowRadiusSeconds);
            if (IsCoveredLocked(start, end)
                || (!double.IsNaN(_windowCenter) && Math.Abs(_windowCenter - centerSeconds) < _windowRadiusSeconds * 0.5))
                return;
            CancelQuietly(_windowCts);
            cts = new CancellationTokenSource();
            (_windowCts, _windowCenter) = (cts, centerSeconds);
        }
        _ = Task.Run(() => RunWindowProbeAsync(start, end, cts));
    }

    public async Task<IReadOnlyList<double>> EnsureCompleteAsync()
    {
        Task<IReadOnlyList<double>>? bg;
        lock (_gate)
        {
            StartBackgroundLocked();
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
            (_disposed, windowCts, _windowCts, _windowCenter) = (true, _windowCts, null, double.NaN);
        }
        CancelQuietly(windowCts);
        CancelQuietly(_lifetime);
        _lifetime.Dispose();
    }

    private void StartBackgroundLocked()
    {
        if (_started || _disposed) return;
        _started = true;
        _backgroundTask = Task.Run(RunBackgroundAsync);
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch
        {
            /* 探针可能已结束并释放 */
        }
    }

    private IReadOnlyList<double> FinishAndSnapshot(bool success)
    {
        FinishBackground(success);
        return Snapshot();
    }

    private async Task<IReadOnlyList<double>> RunBackgroundAsync()
    {
        CancellationToken ct = _lifetime.Token;
        try
        {
            if (string.IsNullOrWhiteSpace(_ffprobePath)
                || string.IsNullOrWhiteSpace(_filePath)
                || !File.Exists(_ffprobePath)
                || !File.Exists(_filePath))
                return FinishAndSnapshot(false);
            var identity = TryFileIdentity();
            if (_cache is not null
                && identity is { } cachedId
                && _cache.TryGet(_filePath, cachedId.Size, cachedId.MtimeTicks, out var cached)
                && cached.Count > 0)
            {
                lock (_gate)
                {
                    foreach (double t in cached) _times.Add(t);
                    (_scanFrontier, _complete, _done) = (double.PositiveInfinity, true, true);
                }
                Publish(force: true);
                return Snapshot();
            }
            bool ok = await RunFullStreamScanAsync(KeyframeService.BuildFullScanArgs(_filePath, _threads), ct).ConfigureAwait(false);
            var snapshot = Snapshot();
            if (!ok || snapshot.Count == 0 || snapshot[0] > FirstKeyframeLateSeconds)
            {
                // 兜底：容器索引缺失或片头时间戳异常时，用解码路径（best_effort 时间戳）重扫
                lock (_gate)
                {
                    _times.Clear();
                    (_scanFrontier, _publishedCount) = (0, 0);
                }
                ok = await RunFullStreamScanAsync(KeyframeService.BuildDecodeScanArgs(_filePath, _threads), ct).ConfigureAwait(false);
                snapshot = Snapshot();
            }
            if (ok && identity is { } saveId && snapshot.Count > 0)
                _cache?.Put(_filePath, saveId.Size, saveId.MtimeTicks, snapshot);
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
            return FinishAndSnapshot(false);
        }
    }

    private async Task<bool> RunFullStreamScanAsync(IReadOnlyList<string> args, CancellationToken ct) =>
        (await _streamProcess.RunStreamAsync(_ffprobePath, args, OnScanLine, MediaProcessPriority.BelowNormal, ct)
            .ConfigureAwait(false)).ExitCode == 0;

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
                (_complete, _scanFrontier, windowCts, _windowCts, _windowCenter) =
                    (true, double.PositiveInfinity, _windowCts, null, double.NaN);
            }
        }
        if (windowCts is not null) CancelQuietly(windowCts);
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

    private async Task RunWindowProbeAsync(double start, double end, CancellationTokenSource cts)
    {
        try
        {
            double length = (end - start) + WindowProbeExtraSeconds;
            var res = await _process.RunAsync(
                _ffprobePath,
                KeyframeService.BuildWindowArgs(_filePath, start, length, _threads),
                ct: cts.Token).ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            if (res.ExitCode != 0) return;
            var found = new List<double>();
            bool suspicious = false;
            foreach (var raw in res.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                if (KeyframeService.TryParsePacketLine(raw) is double t) found.Add(t);
                else if (KeyframeService.IsKeyframeLineWithInvalidTime(raw)) suspicious = true;
            if (suspicious)
            {
                // 窗口内关键帧 packet 时间戳为 N/A 或负值：改用解码路径重探同一窗口
                var decodeRes = await _process.RunAsync(
                    _ffprobePath,
                    KeyframeService.BuildDecodeWindowArgs(_filePath, start, length, _threads),
                    ct: cts.Token).ConfigureAwait(false);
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
            /* 被更新的窗口请求或全量完成取消 */
        }
        catch
        {
            /* 窗口探针失败不影响后台全量补齐 */
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_windowCts, cts))
                    (_windowCts, _windowCenter) = (null, double.NaN);
            }
            cts.Dispose();
        }
    }

    private bool IsCoveredLocked(double start, double end) =>
        end <= _scanFrontier + 1e-3
        || _covered.Any(c => start >= c.Start - 1e-3 && end <= c.End + 1e-3);

    private void MergeCoveredLocked()
    {
        if (_covered.Count <= 1) return;
        _covered.Sort((a, b) => a.Start.CompareTo(b.Start));
        int write = 0;
        for (int read = 1; read < _covered.Count; read++)
        {
            var (cur, next) = (_covered[write], _covered[read]);
            if (next.Start <= cur.End + 1e-3)
                _covered[write] = (cur.Start, Math.Max(cur.End, next.End));
            else
                _covered[++write] = next;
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
            if (!force
                && _publishedCount > 0
                && count - _publishedCount < PublishEveryCount
                && now - _lastPublishTick < PublishIntervalMs)
                return;
            (_publishedCount, _lastPublishTick, snapshot) = (count, now, [.. _times]);
        }
        try
        {
            Changed?.Invoke(snapshot);
        }
        catch
        {
            /* 订阅方异常不得中断扫描 */
        }
    }
}
