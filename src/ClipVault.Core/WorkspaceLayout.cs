namespace ClipVault;

/// <summary>
/// 工作区布局：可写根（root）与捆绑根（bundleRoot）决定全部落盘路径。
/// 业务 module 通过构造注入拿到本布局，不再直接读进程级静态路径。
/// </summary>
public sealed class WorkspaceLayout
{
    public WorkspaceLayout(string root, string bundleRoot)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("可写根目录为空", nameof(root));
        if (string.IsNullOrWhiteSpace(bundleRoot)) throw new ArgumentException("捆绑根目录为空", nameof(bundleRoot));
        Root = Path.GetFullPath(root);
        BundleRoot = Path.GetFullPath(bundleRoot);
    }

    /// <summary>可写数据根目录（打包后即 exe 所在目录）。</summary>
    public string Root { get; }

    /// <summary>程序自带的捆绑根目录（含 runtime/）。</summary>
    public string BundleRoot { get; }

    /// <summary>捆绑工具目录（ffmpeg/libmpv）。</summary>
    public string RuntimeDir => Path.Combine(BundleRoot, "runtime");

    public string DataDir => EnsureDir("data");
    public string ProxiesDir => EnsureDir("proxies");
    public string ThumbsDir => EnsureDir("thumbs");
    public string BackupsDir => EnsureDir("backups");

    /// <summary>媒体库用户资产（条目预览图、人员头像与图片）；与 proxies/thumbs 缓存不同，会随 .mblib 备份导出。</summary>
    public string AssetsDir => EnsureDir(Path.Combine("data", "assets"));

    /// <summary>剪辑工程回退目录（原片旁置 sidecar 不可写时使用）。</summary>
    public string ProjectsDir => EnsureDir(Path.Combine("data", "projects"));

    public string ConfigPath => Path.Combine(Root, "config.json");
    public string LogPath => Path.Combine(DataDir, "clipvault.log");
    public string LibraryDbPath => Path.Combine(DataDir, "library.db");

    private string EnsureDir(string name)
    {
        string path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
