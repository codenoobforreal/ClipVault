using ClipVault.Config;
using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault;

public static class AppServices
{
    public static WorkspaceLayout Layout { get; private set; } = AppPaths.Create();
    public static SettingsModule Settings { get; private set; } = null!;
    public static AssetStore Assets { get; private set; } = null!;
    public static MediaTools Tools { get; private set; } = new();
    public static LibraryStore Library { get; private set; } = null!;
    public static KeyframeCache Keyframes { get; private set; } = null!;
    public static string LibraryError { get; private set; } = "";
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        var layout = Layout;
        DiagLog.Initialize(layout.LogPath);
        MediaCache.Configure(layout);
        Settings = new SettingsModule(layout.ConfigPath);
        var cfg = Settings.Current;
        Tools = MediaTools.Create(cfg, layout);
        Assets = new AssetStore(layout.AssetsDir);
        Library = new LibraryStore(layout.LibraryDbPath, Assets);
        Keyframes = new KeyframeCache(layout.LibraryDbPath, cfg.KeyframeCacheCapacity, cfg.KeyframeCacheTtlDays);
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
            $"startup: root={layout.Root}; ffmpeg={Tools.FfmpegPath}; ffprobe={Tools.FfprobePath}; " +
            $"libmpv={Tools.LibmpvPath}; db={layout.LibraryDbPath}");
    }
}
