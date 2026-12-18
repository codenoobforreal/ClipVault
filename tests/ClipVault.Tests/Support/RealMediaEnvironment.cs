using ClipVault.Config;
using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>
/// 真实媒体工具集成层（TestCategory=EndToEnd）的会话级环境：测试片路径与工具集在会话内解析一次并复用。
/// 缺测试片或 ffmpeg/ffprobe 时直接失败并给出修复命令，不标记跳过：
/// 该层只在显式选择且环境齐备时运行，默认快速套件不接触这些资源。
/// </summary>
internal static class RealMediaEnvironment
{
    public const string MissingVideoHint = "缺少 testdata/clip_4k_h264.mp4；先运行 dotnet run scripts/make-testdata.cs";
    public const string MissingToolsHint = "缺少 runtime/ffmpeg 或 PATH 中的 ffmpeg.exe / ffprobe.exe；运行 dotnet run scripts/fetch-runtime.cs";

    private static readonly Lazy<string> SharedVideo = new(ResolveVideo);
    private static readonly Lazy<MediaTools> SharedTools = new(ResolveTools);

    public static string VideoPath() => SharedVideo.Value;

    public static MediaTools Tools() => SharedTools.Value;

    private static string ResolveVideo()
    {
        string path = Path.Combine(AppPaths.BundleRoot, "testdata", "clip_4k_h264.mp4");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(MissingVideoHint);
        }
        return path;
    }

    private static MediaTools ResolveTools()
    {
        _ = VideoPath();
        var tools = MediaTools.Create(new AppConfig());
        if (tools.FfmpegPath.Length == 0 || tools.FfprobePath.Length == 0)
        {
            throw new InvalidOperationException(MissingToolsHint);
        }
        return tools;
    }
}
