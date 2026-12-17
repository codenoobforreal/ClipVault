namespace ClipVault;

/// <summary>
/// 绿色目录布局：所有可写数据都位于程序根目录（打包后即 exe 所在目录），不写注册表 / AppData。
/// 环境变量 CLIPVAULT_ROOT 可把可写根目录重定向到任意目录（验证隔离 / 多实例），工具仍从捆绑目录解析。
/// </summary>
public static class AppPaths
{
    /// <summary>程序自带的捆绑根目录（含 runtime/）。开发运行时向上回溯到含 runtime/libmpv 的工作区根。</summary>
    public static string BundleRoot { get; } = ResolveBundleRoot();

    /// <summary>可写数据根目录：默认等于 BundleRoot；设置 CLIPVAULT_ROOT 时使用该目录。</summary>
    public static string Root { get; } = ResolveRoot();

    public static string RuntimeDir => Path.Combine(BundleRoot, "runtime");
    public static string DataDir => EnsureDir("data");
    public static string ProxiesDir => EnsureDir("proxies");
    public static string ThumbsDir => EnsureDir("thumbs");
    public static string BackupsDir => EnsureDir("backups");
    public static string ConfigPath => Path.Combine(Root, "config.json");
    public static string LogPath => Path.Combine(DataDir, "clipvault.log");
    public static string LibraryDbPath => Path.Combine(DataDir, "library.db");

    private static string ResolveRoot()
    {
        var overridden = Environment.GetEnvironmentVariable("CLIPVAULT_ROOT");
        if (!string.IsNullOrWhiteSpace(overridden))
            return Path.GetFullPath(overridden.Trim().Trim('"'));
        return BundleRoot;
    }

    private static string ResolveBundleRoot()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dir = new DirectoryInfo(baseDir);
        for (var d = dir; d != null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "runtime", "libmpv")))
                return d.FullName;
        }
        return baseDir;
    }

    private static string EnsureDir(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
