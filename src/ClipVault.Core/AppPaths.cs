namespace ClipVault;

/// <summary>
/// 生产环境路径解析：把可写根与捆绑根解析成 <see cref="WorkspaceLayout"/>。
/// 业务代码只使用注入的布局实例；本类仅负责生产环境的根目录推导。
/// </summary>
public static class AppPaths
{
    /// <summary>按当前环境创建生产布局：CLIPVAULT_ROOT 覆盖可写根，工具仍从捆绑根解析。</summary>
    public static WorkspaceLayout Create() => new(ResolveRoot(), ResolveBundleRoot());

    /// <summary>可写数据根目录：默认等于捆绑根；设置 CLIPVAULT_ROOT 时使用该目录。</summary>
    public static string ResolveRoot()
        => Environment.GetEnvironmentVariable("CLIPVAULT_ROOT") is { } overridden && !string.IsNullOrWhiteSpace(overridden)
            ? Path.GetFullPath(overridden.Trim().Trim('"'))
            : ResolveBundleRoot();

    /// <summary>程序自带的捆绑根目录（含 runtime/）。开发运行时向上回溯到含 runtime/libmpv 的工作区根。</summary>
    public static string ResolveBundleRoot()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var d = new DirectoryInfo(baseDir); d != null; d = d.Parent)
        {
            if (Directory.Exists(Path.Combine(d.FullName, "runtime", "libmpv"))) return d.FullName;
        }
        return baseDir;
    }
}
