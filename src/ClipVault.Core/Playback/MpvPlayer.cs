using System.Globalization;
using System.Runtime.InteropServices;

namespace ClipVault.Playback;

/// <summary>
/// libmpv 播控封装：wid 原生子窗口嵌入 + 硬解（hwdec=auto-safe）+ 属性观测事件循环。
/// 事件在专用事件线程触发；属性字段（Position / IsPaused / CurrentPath 等）可在任意线程读取。
/// </summary>
public sealed class MpvPlayer : IPlaybackSourcePlayer, IDisposable
{
    private IntPtr _ctx;
    private Thread? _eventThread;
    private volatile bool _stopRequested;
    private readonly object _logGate = new();
    private readonly Queue<string> _logTail = new();
    private bool _disposed;

    // 观测属性 reply_userdata
    private const ulong IdTimePos = 1;
    private const ulong IdDuration = 2;
    private const ulong IdPause = 3;
    private const ulong IdEof = 4;
    private const ulong IdHwdec = 5;
    private const ulong IdVideoCodec = 6;
    private const ulong IdDwidth = 7;
    private const ulong IdDheight = 8;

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

    /// <summary>监听音量（0–100），仅影响应用内播放，不改变导出音轨。</summary>
    public int Volume { get; private set; } = 100;

    /// <summary>监听静音开关。</summary>
    public bool IsMuted { get; private set; }

    public void Initialize(IntPtr wid)
    {
        if (_ctx != IntPtr.Zero) throw new InvalidOperationException("MpvPlayer 已初始化");
        if (wid == IntPtr.Zero) throw new ArgumentException("wid 不能为空", nameof(wid));

        ulong api = MpvNative.mpv_client_api_version();
        ApiVersionText = $"{api >> 16}.{api & 0xFFFF}";
        if ((api >> 16) != 2)
            throw new InvalidOperationException($"libmpv client API 版本不兼容：{ApiVersionText}（需要 2.x）");

        _ctx = MpvNative.mpv_create();
        if (_ctx == IntPtr.Zero) throw new InvalidOperationException("mpv_create 失败");

        // wid 必须在 initialize 之前设置
        Check(MpvNative.mpv_set_option_string(_ctx, "wid", wid.ToInt64().ToString(CultureInfo.InvariantCulture)), "wid");

        // 绿色应用：不读取用户 mpv 配置与脚本，保证嵌入行为确定
        TrySetOption("config", "no");
        TrySetOption("load-scripts", "no");
        TrySetOption("vo", "gpu");
        TrySetOption("hwdec", "auto-safe");
        TrySetOption("keep-open", "yes");
        TrySetOption("keep-open-pause", "yes");
        TrySetOption("idle", "yes");
        TrySetOption("osc", "no");
        TrySetOption("osd-level", "0");
        TrySetOption("input-default-bindings", "no");
        TrySetOption("input-vo-keyboard", "no");
        TrySetOption("terminal", "no");

        Check(MpvNative.mpv_initialize(_ctx), "mpv_initialize");

        int rcLog = MpvNative.mpv_request_log_messages(_ctx, "info");
        if (rcLog < 0) DiagLog.Write("mpv_request_log_messages failed: " + MpvNative.ErrorString(rcLog));

        Observe(IdTimePos, "time-pos", MpvNative.MPV_FORMAT_DOUBLE);
        Observe(IdDuration, "duration", MpvNative.MPV_FORMAT_DOUBLE);
        Observe(IdPause, "pause", MpvNative.MPV_FORMAT_FLAG);
        Observe(IdEof, "eof-reached", MpvNative.MPV_FORMAT_FLAG);
        Observe(IdHwdec, "hwdec-current", MpvNative.MPV_FORMAT_STRING);
        Observe(IdVideoCodec, "video-codec", MpvNative.MPV_FORMAT_STRING);
        Observe(IdDwidth, "dwidth", MpvNative.MPV_FORMAT_INT64);
        Observe(IdDheight, "dheight", MpvNative.MPV_FORMAT_INT64);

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

    public void SetPaused(bool paused)
    {
        var ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        int rc = MpvNative.mpv_set_property_string(ctx, "pause", paused ? "yes" : "no");
        if (rc < 0) DiagLog.Write("set pause failed: " + MpvNative.ErrorString(rc));
    }

    /// <summary>设置监听音量（0–100）：直接写 mpv volume 属性，立即生效。</summary>
    public void SetVolume(int volume)
    {
        volume = Math.Clamp(volume, 0, 100);
        Volume = volume;
        var ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        int rc = MpvNative.mpv_set_property_string(ctx, "volume", volume.ToString(CultureInfo.InvariantCulture));
        if (rc < 0) DiagLog.Write("set volume failed: " + MpvNative.ErrorString(rc));
    }

    /// <summary>设置监听静音：mpv mute 属性，保留原音量值。</summary>
    public void SetMute(bool muted)
    {
        IsMuted = muted;
        var ctx = _ctx;
        if (ctx == IntPtr.Zero) return;
        int rc = MpvNative.mpv_set_property_string(ctx, "mute", muted ? "yes" : "no");
        if (rc < 0) DiagLog.Write("set mute failed: " + MpvNative.ErrorString(rc));
    }

    public void Stop()
    {
        CurrentPath = "";
        CommandAsync("stop");
    }

    public string? GetPropertyString(string name)
    {
        var ctx = _ctx;
        if (ctx == IntPtr.Zero) return null;
        IntPtr p = IntPtr.Zero;
        try
        {
            int rc = MpvNative.mpv_get_property_stringptr(ctx, name, MpvNative.MPV_FORMAT_STRING, ref p);
            if (rc < 0) return null;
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
            if (_logTail.Count == 0) return Array.Empty<string>();
            return _logTail.Skip(Math.Max(0, _logTail.Count - max)).ToArray();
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
            // 忽略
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
        Position = 0;
        Duration = 0;
        EofReached = false;
        VideoWidth = 0;
        VideoHeight = 0;
        VideoCodec = "";
        HwdecCurrent = "";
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

        int n = args.Length;
        var strings = new IntPtr[n];
        var arrayPtr = Marshal.AllocHGlobal(IntPtr.Size * (n + 1));
        try
        {
            for (int i = 0; i < n; i++)
            {
                strings[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
                Marshal.WriteIntPtr(arrayPtr, i * IntPtr.Size, strings[i]);
            }
            Marshal.WriteIntPtr(arrayPtr, n * IntPtr.Size, IntPtr.Zero);
            int rc = MpvNative.mpv_command_async(ctx, 0, arrayPtr);
            if (rc < 0) DiagLog.Write($"mpv command [{string.Join(' ', args)}] failed: {MpvNative.ErrorString(rc)}");
            // mpv_command_async 内部已拷贝参数，可立即释放
        }
        finally
        {
            foreach (var s in strings)
                if (s != IntPtr.Zero) Marshal.FreeCoTaskMem(s);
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
                    if (ev.Data != IntPtr.Zero)
                    {
                        var end = Marshal.PtrToStructure<MpvNative.MpvEventEndFile>(ev.Data);
                        if (end.Reason == MpvNative.MPV_END_FILE_REASON_ERROR && end.Error != 0)
                            FileLoadFailed?.Invoke(MpvNative.ErrorString(end.Error));
                    }
                    break;

                case MpvNative.MPV_EVENT_LOG_MESSAGE:
                    HandleLog(ev.Data);
                    break;

                case MpvNative.MPV_EVENT_PROPERTY_CHANGE:
                    HandleProperty(ev.Data);
                    break;

                case MpvNative.MPV_EVENT_COMMAND_REPLY:
                    if (ev.Error < 0)
                        DiagLog.Write("mpv command reply error: " + MpvNative.ErrorString(ev.Error));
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
            case "time-pos":
                if (prop.Format == MpvNative.MPV_FORMAT_DOUBLE && prop.Data != IntPtr.Zero)
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    Position = double.IsNaN(v) ? 0 : v;
                    PositionChanged?.Invoke(Position);
                }
                break;

            case "duration":
                if (prop.Format == MpvNative.MPV_FORMAT_DOUBLE && prop.Data != IntPtr.Zero)
                {
                    double v = Marshal.PtrToStructure<double>(prop.Data);
                    if (!double.IsNaN(v) && v > 0)
                    {
                        Duration = v;
                        DurationChanged?.Invoke(v);
                    }
                }
                break;

            case "pause":
                if (prop.Format == MpvNative.MPV_FORMAT_FLAG && prop.Data != IntPtr.Zero)
                {
                    bool paused = Marshal.ReadInt32(prop.Data) != 0;
                    if (paused != IsPaused)
                    {
                        IsPaused = paused;
                        PausedChanged?.Invoke(paused);
                    }
                }
                break;

            case "eof-reached":
                if (prop.Format == MpvNative.MPV_FORMAT_FLAG && prop.Data != IntPtr.Zero)
                {
                    bool eof = Marshal.ReadInt32(prop.Data) != 0;
                    if (eof != EofReached)
                    {
                        EofReached = eof;
                        EofChanged?.Invoke(eof);
                    }
                }
                break;

            case "hwdec-current":
                {
                    var s = ReadStringProp(prop);
                    if (s != HwdecCurrent)
                    {
                        HwdecCurrent = s;
                        HwdecChanged?.Invoke(s);
                    }
                    break;
                }

            case "video-codec":
                {
                    var s = ReadStringProp(prop);
                    if (s != VideoCodec)
                    {
                        VideoCodec = s;
                        VideoCodecChanged?.Invoke(s);
                    }
                    break;
                }

            case "dwidth":
                if (prop.Format == MpvNative.MPV_FORMAT_INT64 && prop.Data != IntPtr.Zero)
                {
                    long w = Marshal.ReadInt64(prop.Data);
                    if (w != VideoWidth)
                    {
                        VideoWidth = w;
                        DimensionsChanged?.Invoke(w);
                    }
                }
                break;

            case "dheight":
                if (prop.Format == MpvNative.MPV_FORMAT_INT64 && prop.Data != IntPtr.Zero)
                {
                    long h = Marshal.ReadInt64(prop.Data);
                    if (h != VideoHeight)
                    {
                        VideoHeight = h;
                        DimensionsChanged?.Invoke(h);
                    }
                }
                break;
        }
    }

    private static string ReadStringProp(MpvNative.MpvEventProperty prop)
    {
        if (prop.Format != MpvNative.MPV_FORMAT_STRING || prop.Data == IntPtr.Zero) return "";
        IntPtr strPtr = Marshal.ReadIntPtr(prop.Data);
        return strPtr == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(strPtr) ?? "";
    }
}
