using ClipVault.Config;
using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>真实媒体工具集成层（EndToEnd）的会话级环境：缺测试片或 ffmpeg/ffprobe 直接失败并给出修复命令，不跳过。</summary>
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
        string path = Path.Combine(AppPaths.ResolveBundleRoot(), "testdata", "clip_4k_h264.mp4");
        return File.Exists(path) ? path : throw new InvalidOperationException(MissingVideoHint);
    }

    private static MediaTools ResolveTools()
    {
        _ = VideoPath();
        var tools = MediaTools.Create(new AppConfig(), new WorkspaceLayout(TestEnvironment.Root, AppPaths.ResolveBundleRoot()));
        return tools.FfmpegPath.Length > 0 && tools.FfprobePath.Length > 0 ? tools : throw new InvalidOperationException(MissingToolsHint);
    }
}
