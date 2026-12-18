namespace ClipVault.Media;

/// <summary>应用支持的视频容器扩展名白名单（拖放、文件选择器、媒体库与系统播放器兜底的唯一来源）。</summary>
public static class VideoFormats
{
    public static readonly string[] Extensions =
    [
        ".mp4", ".mkv", ".mov", ".m4v", ".avi", ".ts", ".m2ts", ".mts",
        ".webm", ".flv", ".wmv", ".mpg", ".mpeg", ".vob", ".3gp",
    ];

    /// <summary>是否为白名单内的视频文件路径（仅看扩展名，不判断文件是否存在）。</summary>
    public static bool IsVideoPath(string? path)
        => !string.IsNullOrWhiteSpace(path)
           && Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
