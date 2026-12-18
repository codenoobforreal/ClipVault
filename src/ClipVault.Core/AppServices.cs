using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault;

/// <summary>应用级单例服务容器（启动时初始化一次）。</summary>
public static class AppServices
{
    public static AppConfig Config { get; private set; } = new();
    public static MediaTools Tools { get; private set; } = new();
    public static LibraryStore Library { get; private set; } = null!;
    public static KeyframeCache Keyframes { get; private set; } = null!;
    public static string LibraryError { get; private set; } = "";
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            Config = AppConfig.LoadOrCreate(AppPaths.ConfigPath);
        }
        catch (Exception ex)
        {
            DiagLog.Write("config load failed: " + ex.Message);
            Config = new AppConfig();
        }

        Tools = MediaTools.Create(Config);

        Library = new LibraryStore(AppPaths.LibraryDbPath);
        Keyframes = new KeyframeCache(AppPaths.LibraryDbPath, Config.KeyframeCacheCapacity, Config.KeyframeCacheTtlDays);
        try
        {
            Library.Initialize();
            LibraryError = "";
            // 应用启动时检查所有原片路径，丢失即标记
            int missing = Library.RefreshFileStatuses();
            if (missing > 0) DiagLog.Write($"library startup: marked {missing} missing");
        }
        catch (Exception ex)
        {
            LibraryError = "媒体库数据库初始化失败：" + ex.Message;
            DiagLog.Write("library init failed: " + ex);
        }
        // 启动时顺带清理超过保留天数的关键帧缓存
        Keyframes.PruneExpired();

        DiagLog.Write($"startup: root={AppPaths.Root}; ffmpeg={Tools.FfmpegPath}; ffprobe={Tools.FfprobePath}; libmpv={Tools.LibmpvPath}; db={AppPaths.LibraryDbPath}");
    }
}
