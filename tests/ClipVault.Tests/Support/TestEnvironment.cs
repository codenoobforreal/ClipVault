namespace ClipVault.Tests;

/// <summary>
/// 测试进程级隔离：把可写根目录（data/proxies/thumbs/logs）重定向到独立临时目录，
/// 避免无窗口流程测试污染开发目录；结束时清理。必须在任何测试访问 AppPaths 之前设置 CLIPVAULT_ROOT。
/// </summary>
[TestClass]
public sealed class TestEnvironment
{
    private static string _root = "";
    private static bool _owned;

    public static string Root => _root;

    [AssemblyInitialize]
    public static void Initialize(TestContext context)
    {
        _ = context;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLIPVAULT_ROOT")))
        {
            _root = Path.GetFullPath(Environment.GetEnvironmentVariable("CLIPVAULT_ROOT")!);
            _owned = false;
            return;
        }
        _root = Path.Combine(Path.GetTempPath(), "clipvault-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("CLIPVAULT_ROOT", _root);
        _owned = true;
    }

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (!_owned || _root.Length == 0) return;
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结论
        }
        catch (UnauthorizedAccessException)
        {
            // 同上
        }
    }

    public static string NewReportPath(string name)
        => Path.Combine(_root, "reports", name + ".json");
}
