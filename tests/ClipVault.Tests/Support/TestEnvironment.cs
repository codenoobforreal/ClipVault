namespace ClipVault.Tests;

/// <summary>测试进程级隔离：把可写根目录重定向到独立临时目录并清理；必须在访问 AppPaths 之前设置 CLIPVAULT_ROOT。</summary>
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
        string? env = Environment.GetEnvironmentVariable("CLIPVAULT_ROOT");
        if (!string.IsNullOrWhiteSpace(env))
        {
            _root = Path.GetFullPath(env);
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
        if (!_owned || _root.Length == 0)
        {
            return;
        }
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static string NewReportPath(string name) => Path.Combine(_root, "reports", name + ".json");
}
