using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault;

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
        Config = new AppConfig();
        try
        {
            Config = AppConfig.LoadOrCreate(AppPaths.ConfigPath);
        }
        catch (Exception ex)
        {
            DiagLog.Write("config load failed: " + ex.Message);
        }

        Tools = MediaTools.Create(Config);
        Library = new LibraryStore(AppPaths.LibraryDbPath);
        Keyframes = new KeyframeCache(AppPaths.LibraryDbPath, Config.KeyframeCacheCapacity, Config.KeyframeCacheTtlDays);
        try
        {
            Library.Initialize();
            LibraryError = "";
            int missing = Library.RefreshFileStatuses();
            if (missing > 0)
                DiagLog.Write($"library startup: marked {missing} missing");
        }
        catch (Exception ex)
        {
            LibraryError = "媒体库数据库初始化失败：" + ex.Message;
            DiagLog.Write("library init failed: " + ex);
        }
        Keyframes.PruneExpired();
        DiagLog.Write(
            $"startup: root={AppPaths.Root}; ffmpeg={Tools.FfmpegPath}; ffprobe={Tools.FfprobePath}; " +
            $"libmpv={Tools.LibmpvPath}; db={AppPaths.LibraryDbPath}");
    }
}
