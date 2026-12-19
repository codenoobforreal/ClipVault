using ClipVault.Library;
using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>测试目录、文件与空白媒体库的公共构造入口，统一落在进程级临时根下。</summary>
internal static class TestPaths
{
    public static string NewDirectory(string prefix)
    {
        string dir = Path.Combine(TestEnvironment.Root, prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void WithDir(string prefix, Action<string> body, Action? cleanup = null)
    {
        string dir = NewDirectory(prefix);
        try
        {
            body(dir);
        }
        finally
        {
            cleanup?.Invoke();
            TryDeleteDirectory(dir);
        }
    }

    public static async Task WithDirAsync(string prefix, Func<string, Task> body, Action? cleanup = null)
    {
        string dir = NewDirectory(prefix);
        try
        {
            await body(dir);
        }
        finally
        {
            cleanup?.Invoke();
            TryDeleteDirectory(dir);
        }
    }

    public static Task WithMediaDirAsync(string prefix, string fpPrefix, Func<string, string, Task> body) =>
        WithMediaDirAsync(prefix, [fpPrefix], (dir, fps) => body(dir, fps[0]));

    public static Task WithMediaDirAsync(string prefix, string[] fpPrefixes, Func<string, string[], Task> body)
    {
        string[] fps = fpPrefixes.Select(p => p + Guid.NewGuid().ToString("N")).ToArray();
        return WithDirAsync(prefix, dir => body(dir, fps), () => CleanupCaches(fps));
    }

    public static string NewFile(string directory, string name, int size = 64)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    public static AssetStore NewAssets() => NewAssetsIn(TestEnvironment.Root);

    /// <summary>为单个用例创建独立的工作区布局（独立可写根 + 共享捆绑根）。</summary>
    public static WorkspaceLayout NewLayout(string prefix = "layout")
        => new(NewDirectory(prefix), AppPaths.ResolveBundleRoot());

    /// <summary>在给定根目录下建独立资产目录，供需要隔离资产的用例使用。</summary>
    public static AssetStore NewAssetsIn(string root) => new(Path.Combine(root, "assets"));

    public static LibraryStore NewStore(string prefix = "store") => NewStoreIn(NewDirectory(prefix));
    public static LibraryStore NewStoreIn(string directory, string dbName = "library.db")
    {
        var store = new LibraryStore(Path.Combine(directory, dbName), NewAssetsIn(directory));
        store.Initialize();
        return store;
    }

    public static void CleanupCaches(params string[] fingerprints)
    {
        foreach (string fp in fingerprints)
        {
            foreach (string dir in new[] { MediaCache.ProxiesDirectory, MediaCache.ThumbsDirectory })
            {
                if (Directory.Exists(dir))
                {
                    foreach (string path in Directory.EnumerateFiles(dir, fp + "*"))
                    {
                        MediaFiles.TryDelete(path);
                    }
                }
            }
        }
    }

    public static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
