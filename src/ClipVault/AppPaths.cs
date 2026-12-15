namespace ClipVault;

/// <summary>
/// 绿色目录布局：所有可写数据都位于程序根目录（打包后即 exe 所在目录），不写注册表 / AppData。
/// </summary>
public static class AppPaths
{
    /// <summary>程序根目录。开发运行时向上回溯到含 runtime/libmpv 的工作区根。</summary>
    public static string Root { get; } = ResolveRoot();

    public static string RuntimeDir => Path.Combine(Root, "runtime");
    public static string DataDir => EnsureDir("data");
    public static string ProxiesDir => EnsureDir("proxies");
    public static string ThumbsDir => EnsureDir("thumbs");
    public static string BackupsDir => EnsureDir("backups");
    public static string ConfigPath => Path.Combine(Root, "config.json");
    public static string LogPath => Path.Combine(DataDir, "clipvault.log");

    private static string ResolveRoot()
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
