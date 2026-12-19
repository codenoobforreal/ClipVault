namespace ClipVault.Media;

public static class VideoFormats
{
    // 应用支持的视频容器扩展名白名单（拖放、文件选择器、媒体库与系统播放器兜底的唯一来源）。
    public static readonly string[] Extensions =
        [".mp4", ".mkv", ".mov", ".m4v", ".avi", ".ts", ".m2ts", ".mts", ".webm", ".flv", ".wmv", ".mpg", ".mpeg", ".vob", ".3gp"];

    public static bool IsVideoPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
