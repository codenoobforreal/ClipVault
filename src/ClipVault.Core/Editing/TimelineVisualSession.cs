using ClipVault.Config;
using ClipVault.Media;

namespace ClipVault.Editing;

/// <summary>剪辑台可视化会话输入：原片路径、内容指纹与时长。</summary>
public sealed record TimelineVisualInput(string SourcePath, string Fingerprint, double DurationSeconds);

public enum TimelineVisualStripPhase
{
    Disabled,
    Idle,
    Loading,
    Ready,
    Failed,
}

public enum TimelineVisualWavePhase
{
    Disabled,
    Idle,
    Loading,
    Ready,
    NoAudio,
    Failed,
}

/// <summary>会话状态快照：供壳格式化文案、自测断言与轨道高度计算。</summary>
public sealed record TimelineVisualSnapshot(
    bool ShowThumbnails,
    bool ShowWaveform,
    TimelineVisualStripPhase StripPhase,
    int StripFramesReady,
    int StripFramesShown,
    int StripLoadCount,
    TimelineVisualWavePhase WavePhase,
    int WaveLoadCount,
    string StripError = "",
    string WaveError = "")
{
    public bool ThumbReady => StripPhase == TimelineVisualStripPhase.Ready;
    public bool ThumbFailed => StripPhase == TimelineVisualStripPhase.Failed;
    public bool WaveReady => WavePhase is TimelineVisualWavePhase.Ready or TimelineVisualWavePhase.NoAudio;
    public bool WaveHasAudio => WavePhase == TimelineVisualWavePhase.Ready;
    public bool WaveFailed => WavePhase == TimelineVisualWavePhase.Failed;
}

/// <summary>生成侧 adapter 接缝：整片渐进缩略图条、区间缩略图条与声波图。</summary>
public interface ITimelineVisualSource
{
    Task<string> EnsureStripProgressiveAsync(string sourcePath, string fingerprint, double durationSeconds,
        Func<int, string, Task> onFrameReady, CancellationToken ct);
    Task<string> EnsureRangeStripAsync(string sourcePath, string fingerprint, double durationSeconds,
        double rangeStart, double rangeEnd, CancellationToken ct);
    Task<WaveformData> EnsureWaveformAsync(string sourcePath, string fingerprint, double durationSeconds, CancellationToken ct);
}

/// <summary>呈现侧 adapter 接缝：把整条/单帧加载到时间轴、设置/清空声波并接收状态快照。</summary>
public interface ITimelineVisualHost
{
    Task<bool> LoadStripAsync(string path, double stripStart, double stripEnd);
    Task<bool> LoadStripFrameAsync(int index, int totalFrames, string path, double stripStart, double stripEnd);
    void ClearStrip();
    Task SetWaveformAsync(WaveformData? waveform);
    void ClearWaveform();
    void ApplyState(TimelineVisualSnapshot state);
}

/// <summary>剪辑台可视化会话：缩略图条（整片/渐进/区间）与声波带的加载、开关、取消、失效与回退；不碰控件、进程与配置持久化。</summary>
public sealed class TimelineVisualSession
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(300);

    private readonly ITimelineVisualSource _source;
    private readonly ITimelineVisualHost _host;
    private readonly TimeSpan _debounce;
    private readonly object _gate = new();
    private CancellationTokenSource? _thumbCts;
    private CancellationTokenSource? _waveCts;
    private CancellationTokenSource? _rangeCts;
    private int _generation;
    private int _rangeVersion;
    private bool _active;
    private bool _showThumbnails;
    private bool _showWaveform;
    private TimelineVisualInput? _input;
    private string _baseStripPath = "";
    private string _shownStripPath = "";
    private double _shownStripStart;
    private double _shownStripEnd;
    private TimelineVisualStripPhase _stripPhase;
    private TimelineVisualWavePhase _wavePhase;
    private int _stripFramesReady;
    private int _stripFramesShown;
    private int _stripLoadCount;
    private int _waveLoadCount;
    private string _stripError = "";
    private string _waveError = "";
    private TimelineVisualSnapshot _snapshot;

    public TimelineVisualSession(ITimelineVisualSource source, ITimelineVisualHost host,
        TimeSpan? debounce = null, bool showThumbnails = true, bool showWaveform = true)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _debounce = debounce ?? DefaultDebounce;
        if (_debounce < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(debounce), "防抖时长不能为负");
        _showThumbnails = showThumbnails;
        _showWaveform = showWaveform;
        _stripPhase = showThumbnails ? TimelineVisualStripPhase.Idle : TimelineVisualStripPhase.Disabled;
        _wavePhase = showWaveform ? TimelineVisualWavePhase.Idle : TimelineVisualWavePhase.Disabled;
        _snapshot = BuildSnapshotLocked();
    }

    public TimelineVisualSnapshot Snapshot
    {
        get
        {
            lock (_gate) return _snapshot;
        }
    }

    /// <summary>开始（或切换到）一个可视化会话：相同输入重复调用不重启；不同输入先结束旧会话再启动。</summary>
    public void Begin(TimelineVisualInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            if (_active && _input == input) return;
        }
        End();
        int gen;
        lock (_gate)
        {
            _input = input;
            _active = true;
            _generation++;
            gen = _generation;
            _baseStripPath = "";
            _shownStripPath = "";
            _shownStripStart = 0;
            _shownStripEnd = 0;
            _stripFramesReady = 0;
            _stripError = "";
            _waveError = "";
            _stripPhase = _showThumbnails ? TimelineVisualStripPhase.Loading : TimelineVisualStripPhase.Disabled;
            _wavePhase = _showWaveform ? TimelineVisualWavePhase.Loading : TimelineVisualWavePhase.Disabled;
        }
        _host.ClearStrip();
        _host.ClearWaveform();
        if (_showThumbnails) StartThumbnailWork(input, gen);
        if (_showWaveform) StartWaveformWork(input, gen);
        if (!_showThumbnails && !_showWaveform) Publish();
    }

    /// <summary>结束会话（幂等）：取消所有工作并清空 host，不抛异常。</summary>
    public void End()
    {
        CancellationTokenSource? thumb;
        CancellationTokenSource? wave;
        CancellationTokenSource? range;
        lock (_gate)
        {
            _generation++;
            _rangeVersion++;
            _active = false;
            _input = null;
            thumb = _thumbCts;
            _thumbCts = null;
            wave = _waveCts;
            _waveCts = null;
            range = _rangeCts;
            _rangeCts = null;
            _baseStripPath = "";
            _shownStripPath = "";
            _shownStripStart = 0;
            _shownStripEnd = 0;
            _stripFramesReady = 0;
            _stripError = "";
            _waveError = "";
            _stripPhase = _showThumbnails ? TimelineVisualStripPhase.Idle : TimelineVisualStripPhase.Disabled;
            _wavePhase = _showWaveform ? TimelineVisualWavePhase.Idle : TimelineVisualWavePhase.Disabled;
        }
        CancelQuietly(thumb);
        CancelQuietly(wave);
        CancelQuietly(range);
        _host.ClearStrip();
        _host.ClearWaveform();
        Publish();
    }

    /// <summary>更新显示开关：关闭即取消并清空，打开即重置并启动；内部按前后值 diff。</summary>
    public void SetEnabled(bool showThumbnails, bool showWaveform)
    {
        bool thumbChanged;
        bool waveChanged;
        lock (_gate)
        {
            thumbChanged = _showThumbnails != showThumbnails;
            waveChanged = _showWaveform != showWaveform;
            _showThumbnails = showThumbnails;
            _showWaveform = showWaveform;
        }
        if (thumbChanged)
        {
            if (!showThumbnails)
            {
                StopThumbnailWork();
            }
            else if (TryGetActiveInput(out TimelineVisualInput thumbInput, out int thumbGen))
            {
                StartThumbnailWork(thumbInput, thumbGen);
            }
            else
            {
                lock (_gate) _stripPhase = TimelineVisualStripPhase.Idle;
                Publish();
            }
        }
        if (waveChanged)
        {
            if (!showWaveform)
            {
                StopWaveformWork();
            }
            else if (TryGetActiveInput(out TimelineVisualInput waveInput, out int waveGen))
            {
                StartWaveformWork(waveInput, waveGen);
            }
            else
            {
                lock (_gate) _wavePhase = TimelineVisualWavePhase.Idle;
                Publish();
            }
        }
        if (!thumbChanged && !waveChanged) Publish();
    }

    /// <summary>报告视口事实：未放大恢复整片条，已放大按防抖生成并加载区间条；失败回退整片条。</summary>
    public async Task NotifyViewportChangedAsync(double viewStart, double viewEnd, bool zoomed)
    {
        TimelineVisualInput? input;
        string basePath;
        int gen;
        lock (_gate)
        {
            if (!_active || !_showThumbnails || _stripPhase != TimelineVisualStripPhase.Ready || _input == null) return;
            input = _input;
            basePath = _baseStripPath;
            gen = _generation;
        }
        int version;
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            version = ++_rangeVersion;
            var old = _rangeCts;
            _rangeCts = cts;
            CancelQuietly(old);
        }
        CancellationToken ct = cts.Token;
        try
        {
            if (_debounce > TimeSpan.Zero)
                await Task.Delay(_debounce, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !IsRangeCurrent(version, gen)) return;
            if (!zoomed)
            {
                bool alreadyBase;
                lock (_gate)
                {
                    alreadyBase = basePath.Length > 0 && _shownStripPath == basePath
                        && _shownStripStart <= 0.001 && _shownStripEnd >= input.DurationSeconds - 0.001;
                }
                if (!alreadyBase && basePath.Length > 0)
                {
                    bool restored = await _host.LoadStripAsync(basePath, 0, input.DurationSeconds).ConfigureAwait(false);
                    if (restored) TrackShownStrip(basePath, 0, input.DurationSeconds, version, gen);
                }
                return;
            }
            string rangePath = await _source.EnsureRangeStripAsync(input.SourcePath, input.Fingerprint, input.DurationSeconds,
                viewStart, viewEnd, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !IsRangeCurrent(version, gen)) return;
            bool loaded = await _host.LoadStripAsync(rangePath, viewStart, viewEnd).ConfigureAwait(false);
            if (loaded) TrackShownStrip(rangePath, viewStart, viewEnd, version, gen);
        }
        catch (OperationCanceledException)
        {
            /* 视口再次变化或退出剪辑取消 */
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit range strip failed: " + ex.Message);
            bool fallback;
            lock (_gate)
            {
                fallback = _active && version == _rangeVersion && gen == _generation
                    && _showThumbnails && _stripPhase == TimelineVisualStripPhase.Ready && _baseStripPath.Length > 0;
                if (fallback) basePath = _baseStripPath;
            }
            if (fallback)
            {
                try
                {
                    bool restored = await _host.LoadStripAsync(basePath, 0, input.DurationSeconds).ConfigureAwait(false);
                    if (restored) TrackShownStrip(basePath, 0, input.DurationSeconds, version, gen);
                }
                catch (Exception fallbackEx)
                {
                    DiagLog.Write("edit range strip fallback failed: " + fallbackEx.Message);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_rangeCts, cts)) _rangeCts = null;
            }
            cts.Dispose();
        }
    }

    /// <summary>轨道高度：两带同开 = 顶距 2 + 缩略图 44 + 间隔 2 + 声波 + 底部轨道区 24（进度+片段轨 16 + 媒体间隔 5 + 底距 3）。</summary>
    public static double ComputeTimelineHeight(bool showThumbnails, bool showWaveform, double waveformHeight)
    {
        int bands = (showThumbnails ? 1 : 0) + (showWaveform ? 1 : 0);
        double wave = Math.Clamp(waveformHeight, AppConfig.MinWaveformHeight, AppConfig.MaxWaveformHeight);
        double both = 44 + 2 + wave + 24;
        double single = bands == 1 ? (showThumbnails ? 68 : Math.Max(68, wave + 2 + 24)) : 48;
        return bands == 2 ? both : single;
    }

    private bool TryGetActiveInput(out TimelineVisualInput input, out int gen)
    {
        lock (_gate)
        {
            if (_active && _input != null)
            {
                input = _input;
                gen = _generation;
                return true;
            }
        }
        input = null!;
        gen = 0;
        return false;
    }

    private void StartThumbnailWork(TimelineVisualInput input, int gen)
    {
        var cts = new CancellationTokenSource();
        CancellationTokenSource? old;
        lock (_gate)
        {
            old = _thumbCts;
            _thumbCts = cts;
            _stripLoadCount++;
            _stripFramesReady = 0;
            _stripError = "";
            _stripPhase = TimelineVisualStripPhase.Loading;
            _baseStripPath = "";
            _shownStripPath = "";
            _shownStripStart = 0;
            _shownStripEnd = 0;
        }
        CancelQuietly(old);
        _host.ClearStrip();
        Publish();
        _ = RunThumbnailWorkAsync(input, gen, cts);
    }

    private async Task RunThumbnailWorkAsync(TimelineVisualInput input, int gen, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            async Task OnFrameAsync(int index, string framePath)
            {
                if (IsThumbStale(gen, ct)) return;
                bool applied = await _host.LoadStripFrameAsync(index, ThumbnailService.StripFrames, framePath, 0, input.DurationSeconds)
                    .ConfigureAwait(false);
                if (!applied || IsThumbStale(gen, ct)) return;
                lock (_gate)
                {
                    if (!_active || gen != _generation || !_showThumbnails) return;
                    _stripFramesReady++;
                    _stripFramesShown++;
                }
                Publish();
            }
            string stripPath = await _source.EnsureStripProgressiveAsync(input.SourcePath, input.Fingerprint, input.DurationSeconds,
                OnFrameAsync, ct).ConfigureAwait(false);
            if (IsThumbStale(gen, ct)) return;
            bool loaded = await _host.LoadStripAsync(stripPath, 0, input.DurationSeconds).ConfigureAwait(false);
            if (!loaded || IsThumbStale(gen, ct)) return;
            lock (_gate)
            {
                if (!_active || gen != _generation || !_showThumbnails) return;
                _baseStripPath = stripPath;
                _shownStripPath = stripPath;
                _shownStripStart = 0;
                _shownStripEnd = input.DurationSeconds;
                _stripPhase = TimelineVisualStripPhase.Ready;
                _stripFramesReady = 0;
            }
            Publish();
        }
        catch (OperationCanceledException)
        {
            /* 退出剪辑、关闭显示或换片取消 */
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit thumbnail strip failed: " + ex.Message);
            bool stillCurrent;
            lock (_gate)
            {
                stillCurrent = _active && gen == _generation && _showThumbnails;
                if (stillCurrent)
                {
                    _stripPhase = TimelineVisualStripPhase.Failed;
                    _stripFramesReady = 0;
                    _stripError = ex.Message;
                }
            }
            if (stillCurrent) Publish();
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_thumbCts, cts)) _thumbCts = null;
            }
            cts.Dispose();
        }
    }

    private void StartWaveformWork(TimelineVisualInput input, int gen)
    {
        var cts = new CancellationTokenSource();
        CancellationTokenSource? old;
        lock (_gate)
        {
            old = _waveCts;
            _waveCts = cts;
            _waveLoadCount++;
            _waveError = "";
            _wavePhase = TimelineVisualWavePhase.Loading;
        }
        CancelQuietly(old);
        _host.ClearWaveform();
        Publish();
        _ = RunWaveformWorkAsync(input, gen, cts);
    }

    private async Task RunWaveformWorkAsync(TimelineVisualInput input, int gen, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            WaveformData data = await _source.EnsureWaveformAsync(input.SourcePath, input.Fingerprint, input.DurationSeconds, ct)
                .ConfigureAwait(false);
            if (IsWaveStale(gen, ct)) return;
            bool hasAudio = data.HasAudio && data.HasPeaks;
            await _host.SetWaveformAsync(data.HasPeaks ? data : null).ConfigureAwait(false);
            if (IsWaveStale(gen, ct)) return;
            lock (_gate)
            {
                if (!_active || gen != _generation || !_showWaveform) return;
                _wavePhase = hasAudio ? TimelineVisualWavePhase.Ready : TimelineVisualWavePhase.NoAudio;
            }
            Publish();
        }
        catch (OperationCanceledException)
        {
            /* 退出剪辑、关闭显示或换片取消 */
        }
        catch (Exception ex)
        {
            DiagLog.Write("edit waveform failed: " + ex.Message);
            bool stillCurrent;
            lock (_gate)
            {
                stillCurrent = _active && gen == _generation && _showWaveform;
                if (stillCurrent)
                {
                    _wavePhase = TimelineVisualWavePhase.Failed;
                    _waveError = ex.Message;
                }
            }
            if (stillCurrent)
            {
                _host.ClearWaveform();
                Publish();
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_waveCts, cts)) _waveCts = null;
            }
            cts.Dispose();
        }
    }

    private void StopThumbnailWork()
    {
        CancellationTokenSource? thumb;
        CancellationTokenSource? range;
        lock (_gate)
        {
            _rangeVersion++;
            range = _rangeCts;
            _rangeCts = null;
            thumb = _thumbCts;
            _thumbCts = null;
            _baseStripPath = "";
            _shownStripPath = "";
            _shownStripStart = 0;
            _shownStripEnd = 0;
            _stripFramesReady = 0;
            _stripError = "";
            _stripPhase = _showThumbnails ? TimelineVisualStripPhase.Idle : TimelineVisualStripPhase.Disabled;
        }
        CancelQuietly(thumb);
        CancelQuietly(range);
        _host.ClearStrip();
        Publish();
    }

    private void StopWaveformWork()
    {
        CancellationTokenSource? wave;
        lock (_gate)
        {
            wave = _waveCts;
            _waveCts = null;
            _waveError = "";
            _wavePhase = _showWaveform ? TimelineVisualWavePhase.Idle : TimelineVisualWavePhase.Disabled;
        }
        CancelQuietly(wave);
        _host.ClearWaveform();
        Publish();
    }

    private bool IsThumbStale(int gen, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return true;
        lock (_gate)
        {
            return !_active || gen != _generation || !_showThumbnails;
        }
    }

    private bool IsWaveStale(int gen, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return true;
        lock (_gate)
        {
            return !_active || gen != _generation || !_showWaveform;
        }
    }

    private bool IsRangeCurrent(int version, int gen)
    {
        lock (_gate)
        {
            return _active && version == _rangeVersion && gen == _generation
                && _showThumbnails && _stripPhase == TimelineVisualStripPhase.Ready;
        }
    }

    private void TrackShownStrip(string path, double start, double end, int version, int gen)
    {
        lock (_gate)
        {
            if (!_active || version != _rangeVersion || gen != _generation || !_showThumbnails
                || _stripPhase != TimelineVisualStripPhase.Ready) return;
            _shownStripPath = path;
            _shownStripStart = start;
            _shownStripEnd = end;
        }
    }

    private void Publish()
    {
        TimelineVisualSnapshot snapshot;
        lock (_gate)
        {
            _snapshot = BuildSnapshotLocked();
            snapshot = _snapshot;
        }
        _host.ApplyState(snapshot);
    }

    private TimelineVisualSnapshot BuildSnapshotLocked() => new(
        _showThumbnails, _showWaveform, _stripPhase, _stripFramesReady, _stripFramesShown, _stripLoadCount,
        _wavePhase, _waveLoadCount, _stripError, _waveError);

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            /* 任务已自行释放 */
        }
    }
}
