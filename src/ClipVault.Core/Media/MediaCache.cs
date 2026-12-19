namespace ClipVault.Media;

/// <summary>
/// 媒体缓存目录：代理（proxies/）与缩略图/声波（thumbs/）。
/// 启动时由工作区布局配置一次；测试可用独立目录覆盖，不依赖进程级静态路径解析。
/// </summary>
public static class MediaCache
{
    /// <summary>代理缓存目录。</summary>
    public static string ProxiesDirectory { get; set; } = "";

    /// <summary>缩略图与声波缓存目录。</summary>
    public static string ThumbsDirectory { get; set; } = "";

    /// <summary>按工作区布局配置缓存目录（启动时调用一次）。</summary>
    public static void Configure(WorkspaceLayout layout)
    {
        ProxiesDirectory = layout.ProxiesDir;
        ThumbsDirectory = layout.ThumbsDir;
    }
}
