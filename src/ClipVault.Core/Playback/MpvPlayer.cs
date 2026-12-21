using System.Globalization;
using System.Runtime.InteropServices;

namespace ClipVault.Playback;

// libmpv 播放适配器：IPlaybackSourcePlayer 的生产实现。wid 原生子窗口嵌入、硬解、属性观测事件循环
// 与日志尾部均为 adapter 内部细节；状态机与壳层只经接口访问，不感知 libmpv。事件在专用事件线程触发，属性可在任意线程读取。
public sealed class MpvPlayer : IPlaybackSourcePlayer, IDisposable
{
    private IntPtr _ctx;
    private Thread? _eventThread;
    private volatile bool _stopRequested;
    private readonly object _logGate = new();
    private readonly Queue<string> _logTail = new();
    private bool _disposed;
    private const ulong IdTimePos = 1,
        IdDuration = 2,
        IdPause = 3,
        IdEof = 4,
        IdHwdec = 5,
        IdVideoCodec = 6,
        IdDwidth = 7,
        IdDheight = 8;

    public event Action<string>? FileLoaded;
    public event Action<string>? FileLoadFailed;
    public event Action<double>? PositionChanged;
    public event Action<double>? DurationChanged;
    public event Action<bool>? PausedChanged;
    public event Action<bool>? EofChanged;
    public event Action<string>? HwdecChanged;
    public event Action<string>? VideoCodecChanged;
    public event Action<long>? DimensionsChanged;
    public event Action<string>? WarningLog;

    public bool IsInitialized => _ctx != IntPtr.Zero;
    public string ApiVersionText { get; private set; } = "";
    public string CurrentPath { get; private set; } = "";
    public double Position { get; private set; }
    public double Duration { get; private set; }
    public bool IsPaused { get; private set; }
    public bool EofReached { get; private set; }
    public string HwdecCurrent { get; private set; } = "";
    public string VideoCodec { get; private set; } = "";
    public long VideoWidth { get; private set; }
    public long VideoHeight { get; private set; }
    public int Volume { get; private set; } = 100; // 监听音量 0–100，仅影响应用内播放，不改变导出音轨
    public bool IsMuted { get; private set; } // 监听静音开关

    /// <summary>Initialize 前设置：false 时初始 hwdec=no（强制软件解码）；默认 auto-safe。</summary>
    public bool HardwareDecodeEnabled { get; set; } = true;

    public void Initialize(IntPtr wid)
    {
        if (_ctx != IntPtr.Zero) throw new InvalidOperationException("MpvPlayer 已初始化");
        if (wid == IntPtr.Zero) throw new ArgumentException("wid 不能为空", nameof(wid));
        ulong api = MpvNative.mpv_client_api_version();
        ApiVersionText = $"{api >> 16}.{api & 0xFFFF}";
        if ((api >> 16) != 2) throw new InvalidOperationException($"libmpv client API 版本不兼容：{ApiVersionText}（需要 2.x）");
        _ctx = MpvNative.mpv_create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create 失败");
        // wid 必须在 initialize 之前设置；绿色应用不读用户 mpv 配置/脚本，保证嵌入行为确定
        Check(MpvNative.mpv_set_option_string(_ctx, "wid", wid.ToInt64().ToString(CultureInfo.InvariantCulture)), "wid");
        foreach (var (name, value) in new[]
        {
            ("config", "no"),
            ("load-scripts", "no"),
            ("vo", "gpu"),
            ("hwdec", HardwareDecodeEnabled ? "auto-safe" : "no"),
            ("keep-open", "yes"),
            ("keep-open-pause", "yes"),
            ("idle", "yes"),
            ("osc", "no"),
            ("osd-level", "0"),
            ("input-default-bindings", "no"),
            ("input-vo-keyboard", "no"),
            ("terminal", "no"),
        })
            TrySetOption(name, value);
        Check(MpvNative.mpv_initialize(_ctx), "mpv_initialize");
        int rcLog = MpvNative.mpv_request_log_messages(_ctx, "info");
        if (rcLog < 0) DiagLog.Write("mpv_request_log_messages failed: " + MpvNative.ErrorString(rcLog));
        foreach (var (id, name, format) in new[]
        {
            (IdTimePos, "time-pos", MpvNative.MPV_FORMAT_DOUBLE),
            (IdDuration, "duration", MpvNative.MPV_FORMAT_DOUBLE),
            (IdPause, "pause", MpvNative.MPV_FORMAT_FLAG),
            (IdEof, "eof-reached", MpvNative.MPV_FORMAT_FLAG),
            (IdHwdec, "hwdec-current", MpvNative.MPV_FORMAT_STRING),
            (IdVideoCodec, "video-codec", MpvNative.MPV_FORMAT_STRING),
            (IdDwidth, "dwidth", MpvNative.MPV_FORMAT_INT64),
            (IdDheight, "dheight", MpvNative.MPV_FORMAT_INT64),
        })
            Observe(id, name, format);
        _stopRequested = false;
        _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "mpv-events" };
        _eventThread.Start();
    }

    public void LoadFile(string path)
    {
        CurrentPath = path;
        ResetPlaybackFields();
        CommandAsync("loadfile", path, "replace");
    }

    public void SeekExact(double seconds) => Seek(seconds, keyframe: false);
    public void SeekKeyframe(double seconds) => Seek(seconds, keyframe: true);

    private void Seek(double seconds, bool keyframe)
    {
        if (seconds < 0) seconds = 0;
        // 注意：mpv seek 标志是复数 keyframes（跳至最近关键帧），不是 keyframe
        CommandAsync("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), keyframe ? "absolute+keyframes" : "absolute+exact");
    }

    public void SetPaused(bool paused) => SetPropertyString("pause", paused ? "yes" : "no", "pause");
    public void SetVolume(int percent)
    {
        Volume = Math.Clamp(percent, 0, 100);
        SetPropertyString("volume", Volume.ToString(CultureInfo.InvariantCulture), "volume");
    }

    public void SetMute(bool muted)
    {
        IsMuted = muted;
        SetPropertyString("mute", muted ? "yes" : "no", "mute");
    }

    /// <summary>视频预览缩放：fit 适应窗口 / fill 填充裁剪（panscan）/ original 原始尺寸（不放大）。</summary>
    public void SetPreviewScaling(string mode)
    {
        switch (mode)
        {
            case "fill":
                SetPropertyString("video-unscaled", "no", "video-unscaled");
                SetPropertyString("panscan", "1", "panscan");
                break;
            case "original":
                SetPropertyString("panscan", "0", "panscan");
                SetPropertyString("video-unscaled", "yes", "video-unscaled");
                break;
            default:
                SetPropertyString("panscan", "0", "panscan");
                SetPropertyString("video-unscaled", "no", "video-unscaled");
                break;
        }
    }

    /// <summary>硬件解码开关：开启 auto-safe（libmpv 自动选择硬解），关闭 no（强制软件解码，排障用）。</summary>
    public void SetHardwareDecode(bool enabled)
        => SetPropertyString("hwdec", enabled ? "auto-safe" : "no", "hwdec");

    private void SetPropertyString(string name, string value, string what)
    {
        if (_ctx == IntPtr.Zero) return;
        int rc = MpvNative.mpv_set_property_string(_ctx, name, value);
        if (rc < 0) DiagLog.Write($"set {what} failed: {MpvNative.ErrorString(rc)}");
    }

    public void Stop()
    {
        CurrentPath = "";
        CommandAsync("stop");
    }

    public string? GetPropertyString(string name)
    {
        if (_ctx == IntPtr.Zero) return null;
        IntPtr p = IntPtr.Zero;
        try
        {
            if (MpvNative.mpv_get_property_stringptr(_ctx, name, MpvNative.MPV_FORMAT_STRING, ref p) < 0) return null;
            return p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);
        }
        finally
        {
            if (p != IntPtr.Zero) MpvNative.mpv_free(p);
        }
    }

    public IReadOnlyList<string> GetRecentLogs(int max = 80)
    {
        lock (_logGate)
        {
            return _logTail.Count == 0
                ? Array.Empty<string>()
                : _logTail.Skip(Math.Max(0, _logTail.Count - max)).ToArray();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        _stopRequested = true;
        try
        {
            CommandAsync("quit");
        }
        catch
        {
            /* 忽略 */
        }
        bool joined = _eventThread == null || _eventThread.Join(2500);
        _ctx = IntPtr.Zero;
        if (joined)
        {
            try
            {
                MpvNative.mpv_terminate_destroy(ctx);
            }
            catch (Exception ex)
            {
                DiagLog.Write("mpv_terminate_destroy failed: " + ex.Message);
            }
        }
        else
        {
            DiagLog.Write("mpv event thread did not exit in time; skip terminate_destroy to avoid use-after-free");
        }
    }

    private void ResetPlaybackFields()
    {
        (Position, Duration, EofReached, VideoWidth, VideoHeight, VideoCodec, HwdecCurrent) =
            (0, 0, false, 0, 0, "", "");
    }

    private void TrySetOption(string name, string value)
    {
        int rc = MpvNative.mpv_set_option_string(_ctx, name, value);
        if (rc < 0) DiagLog.Write($"mpv option {name}={value} failed: {MpvNative.ErrorString(rc)}");
    }

    private void Observe(ulong id, string name, int format)
    {
        int rc = MpvNative.mpv_observe_property(_ctx, id, name, format);
        if (rc < 0) DiagLog.Write($"mpv_observe_property {name} failed: {MpvNative.ErrorString(rc)}");
    }

    private static void Check(int rc, string what)
    {
        if (rc < 0) throw new InvalidOperationException($"mpv {what} 失败：{MpvNative.ErrorString(rc)}");
    }

    private void CommandAsync(params string[] args)
    {
        var ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        var strings = new IntPtr[args.Length];
        var arrayPtr = Marshal.AllocHGlobal(IntPtr.Size * (args.Length + 1));
        try
        {
            for (int i = 0; i < args.Length; i++)
                Marshal.WriteIntPtr(arrayPtr, i * IntPtr.Size, strings[i] = Marshal.StringToCoTaskMemUTF8(args[i]));
            Marshal.WriteIntPtr(arrayPtr, args.Length * IntPtr.Size, IntPtr.Zero);
            int rc = MpvNative.mpv_command_async(ctx, 0, arrayPtr);
            if (rc < 0) DiagLog.Write($"mpv command [{string.Join(' ', args)}] failed: {MpvNative.ErrorString(rc)}");
            // mpv_command_async 内部已拷贝参数，可立即释放
        }
        finally
        {
            foreach (var s in strings) if (s != IntPtr.Zero) Marshal.FreeCoTaskMem(s);
            Marshal.FreeHGlobal(arrayPtr);
        }
    }

    private void EventLoop()
    {
        var ctx = _ctx;
        while (!_stopRequested)
        {
            IntPtr evPtr = MpvNative.mpv_wait_event(ctx, 0.05);
            var ev = Marshal.PtrToStructure<MpvNative.MpvEvent>(evPtr);
            if (ev.EventId == MpvNative.MPV_EVENT_NONE) continue;
            switch (ev.EventId)
            {
                case MpvNative.MPV_EVENT_SHUTDOWN:
                    _stopRequested = true;
                    break;
                case MpvNative.MPV_EVENT_FILE_LOADED:
                    FileLoaded?.Invoke(CurrentPath);
                    break;
                case MpvNative.MPV_EVENT_END_FILE:
                    if (ev.Data != IntPtr.Zero
                        && Marshal.PtrToStructure<MpvNative.MpvEventEndFile>(ev.Data) is var end
                        && end.Reason == MpvNative.MPV_END_FILE_REASON_ERROR
                        && end.Error != 0)
                        FileLoadFailed?.Invoke(MpvNative.ErrorString(end.Error));
                    break;
                case MpvNative.MPV_EVENT_LOG_MESSAGE:
                    HandleLog(ev.Data);
                    break;
                case MpvNative.MPV_EVENT_PROPERTY_CHANGE:
                    HandleProperty(ev.Data);
                    break;
                case MpvNative.MPV_EVENT_COMMAND_REPLY:
                    if (ev.Error < 0) DiagLog.Write("mpv command reply error: " + MpvNative.ErrorString(ev.Error));
                    break;
            }
        }
    }

    private void HandleLog(IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        var msg = Marshal.PtrToStructure<MpvNative.MpvEventLogMessage>(data);
        string level = msg.Level == IntPtr.Zero ? "?" : Marshal.PtrToStringUTF8(msg.Level) ?? "?";
        string text = msg.Text == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(msg.Text) ?? "").TrimEnd('\n');
        if (text.Length == 0) return;
        string line = $"[{level}] {text}";
        lock (_logGate)
        {
            _logTail.Enqueue(line);
            while (_logTail.Count > 400) _logTail.Dequeue();
        }
        // fatal=0 error=1 warn=2 info=3 v=4 debug=5 trace=6
        if (msg.LogLevel <= 2)
        {
            DiagLog.Write("mpv " + line);
            WarningLog?.Invoke(line);
        }
    }

    private void HandleProperty(IntPtr data)
    {
        if (data == IntPtr.Zero) return;
        var prop = Marshal.PtrToStructure<MpvNative.MpvEventProperty>(data);
        string name = prop.Name == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(prop.Name) ?? "";
        switch (name)
        {
            case "time-pos" when ReadDoubleProp(prop) is { } pos:
                PositionChanged?.Invoke(Position = double.IsNaN(pos) ? 0 : pos);
                break;
            case "duration" when ReadDoubleProp(prop) is { } dur:
                if (!double.IsNaN(dur) && dur > 0)
                {
                    Duration = dur;
                    DurationChanged?.Invoke(dur);
                }
                break;
            case "pause" when ReadFlagProp(prop) is { } paused:
                if (paused != IsPaused)
                {
                    IsPaused = paused;
                    PausedChanged?.Invoke(paused);
                }
                break;
            case "eof-reached" when ReadFlagProp(prop) is { } eof:
                if (eof != EofReached)
                {
                    EofReached = eof;
                    EofChanged?.Invoke(eof);
                }
                break;
            case "hwdec-current":
                if (ReadStringProp(prop) is var hs && hs != HwdecCurrent)
                {
                    HwdecCurrent = hs;
                    HwdecChanged?.Invoke(hs);
                }
                break;
            case "video-codec":
                if (ReadStringProp(prop) is var cs && cs != VideoCodec)
                {
                    VideoCodec = cs;
                    VideoCodecChanged?.Invoke(cs);
                }
                break;
            case "dwidth" when ReadInt64Prop(prop) is { } w:
                if (w != VideoWidth)
                {
                    VideoWidth = w;
                    DimensionsChanged?.Invoke(w);
                }
                break;
            case "dheight" when ReadInt64Prop(prop) is { } h:
                if (h != VideoHeight)
                {
                    VideoHeight = h;
                    DimensionsChanged?.Invoke(h);
                }
                break;
        }
    }

    private static double? ReadDoubleProp(MpvNative.MpvEventProperty prop) =>
        prop.Format == MpvNative.MPV_FORMAT_DOUBLE && prop.Data != IntPtr.Zero ? Marshal.PtrToStructure<double>(prop.Data) : null;
    private static bool? ReadFlagProp(MpvNative.MpvEventProperty prop) =>
        prop.Format == MpvNative.MPV_FORMAT_FLAG && prop.Data != IntPtr.Zero ? Marshal.ReadInt32(prop.Data) != 0 : null;
    private static long? ReadInt64Prop(MpvNative.MpvEventProperty prop) =>
        prop.Format == MpvNative.MPV_FORMAT_INT64 && prop.Data != IntPtr.Zero ? Marshal.ReadInt64(prop.Data) : null;
    private static string ReadStringProp(MpvNative.MpvEventProperty prop) =>
        prop.Format != MpvNative.MPV_FORMAT_STRING || prop.Data == IntPtr.Zero
            ? ""
            : Marshal.PtrToStructure<IntPtr>(prop.Data) is var strPtr && strPtr != IntPtr.Zero
                ? Marshal.PtrToStringUTF8(strPtr) ?? ""
                : "";
}
