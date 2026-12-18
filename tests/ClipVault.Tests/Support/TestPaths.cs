using ClipVault.Library;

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

    public static string NewFile(string directory, string name, int size = 64)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    public static LibraryStore NewStore(string prefix = "store")
        => NewStoreIn(NewDirectory(prefix));

    public static LibraryStore NewStoreIn(string directory, string dbName = "library.db")
    {
        var store = new LibraryStore(Path.Combine(directory, dbName));
        store.Initialize();
        return store;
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
            // 清理失败不影响断言
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }
}
