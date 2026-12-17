using ClipVault.Config;
using ClipVault.Media;

namespace ClipVault;

/// <summary>应用级单例服务容器（启动时初始化一次）。</summary>
public static class AppServices
{
    public static AppConfig Config { get; private set; } = new();
    public static MediaTools Tools { get; private set; } = new();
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
        DiagLog.Write($"startup: root={AppPaths.Root}; ffmpeg={Tools.FfmpegPath}; ffprobe={Tools.FfprobePath}; libmpv={Tools.LibmpvPath}");
    }
}
