using System.Runtime.InteropServices;

namespace ClipVault.Playback;

/// <summary>libmpv 最小 P/Invoke 封装（client.h，API 2.x）。</summary>
internal static class MpvNative
{
    private const string Lib = "libmpv-2.dll";
    private static bool _resolverSet;
    private static string? _libPath;

    // 事件
    public const int MPV_EVENT_NONE = 0;
    public const int MPV_EVENT_SHUTDOWN = 1;
    public const int MPV_EVENT_LOG_MESSAGE = 2;
    public const int MPV_EVENT_GET_PROPERTY_REPLY = 3;
    public const int MPV_EVENT_SET_PROPERTY_REPLY = 4;
    public const int MPV_EVENT_COMMAND_REPLY = 5;
    public const int MPV_EVENT_START_FILE = 6;
    public const int MPV_EVENT_END_FILE = 7;
    public const int MPV_EVENT_FILE_LOADED = 8;
    public const int MPV_EVENT_IDLE = 11;
    public const int MPV_EVENT_TICK = 14;
    public const int MPV_EVENT_CLIENT_MESSAGE = 16;
    public const int MPV_EVENT_VIDEO_RECONFIG = 17;
    public const int MPV_EVENT_AUDIO_RECONFIG = 18;
    public const int MPV_EVENT_SEEK = 20;
    public const int MPV_EVENT_PLAYBACK_RESTART = 21;
    public const int MPV_EVENT_PROPERTY_CHANGE = 22;
    public const int MPV_EVENT_QUEUE_OVERFLOW = 24;
    public const int MPV_EVENT_HOOK = 25;

    // 格式
    public const int MPV_FORMAT_NONE = 0;
    public const int MPV_FORMAT_STRING = 1;
    public const int MPV_FORMAT_OSD_STRING = 2;
    public const int MPV_FORMAT_FLAG = 3;
    public const int MPV_FORMAT_INT64 = 4;
    public const int MPV_FORMAT_DOUBLE = 5;
    public const int MPV_FORMAT_NODE = 6;

    // 结束原因
    public const int MPV_END_FILE_REASON_EOF = 0;
    public const int MPV_END_FILE_REASON_STOP = 2;
    public const int MPV_END_FILE_REASON_QUIT = 3;
    public const int MPV_END_FILE_REASON_ERROR = 4;
    public const int MPV_END_FILE_REASON_REDIRECT = 5;

    /// <summary>在首次调用 MpvNative 前注册，把 "libmpv-2.dll" 解析到实际路径。</summary>
    public static void RegisterResolver(string libmpvPath)
    {
        if (_resolverSet) return;
        _resolverSet = true;
        _libPath = libmpvPath;
        NativeLibrary.SetDllImportResolver(typeof(MpvNative).Assembly, (name, assembly, searchPath) =>
        {
            if (string.Equals(name, Lib, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "mpv-2.dll", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(_libPath) && File.Exists(_libPath))
                    return NativeLibrary.Load(_libPath);
            }
            return IntPtr.Zero;
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserData;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventProperty
    {
        public IntPtr Name;
        public int Format;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventLogMessage
    {
        public IntPtr Prefix;
        public IntPtr Level;
        public IntPtr Text;
        public int LogLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventEndFile
    {
        public int Reason;
        public int Error;
    }

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr mpv_create();

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_initialize(IntPtr ctx);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_option_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_set_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "mpv_get_property", ExactSpelling = true)]
    public static extern int mpv_get_property_stringptr(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref IntPtr data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern void mpv_free(IntPtr data);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_command_async(IntPtr ctx, ulong replyUserData, IntPtr args);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_observe_property(IntPtr ctx, ulong replyUserData, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern int mpv_request_log_messages(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern IntPtr mpv_error_string(int error);

    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    public static extern ulong mpv_client_api_version();

    public static string ErrorString(int code)
    {
        try
        {
            var p = mpv_error_string(code);
            return p == IntPtr.Zero ? $"error {code}" : Marshal.PtrToStringUTF8(p) ?? $"error {code}";
        }
        catch
        {
            return $"error {code}";
        }
    }
}
