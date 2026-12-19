using ClipVault.Media;

namespace ClipVault.Tests;

/// <summary>
/// 测试进程级隔离：建立独立临时根，配置媒体缓存目录与诊断日志路径并在结束时清理。
/// 用例级隔离由 TestPaths.NewLayout()/NewStoreIn()/NewAssetsIn() 提供，不依赖进程环境变量。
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
        string? env = Environment.GetEnvironmentVariable("CLIPVAULT_ROOT");
        if (!string.IsNullOrWhiteSpace(env))
        {
            _root = Path.GetFullPath(env);
            _owned = false;
        }
        else
        {
            _root = Path.Combine(Path.GetTempPath(), "clipvault-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            _owned = true;
        }
        var layout = new WorkspaceLayout(_root, AppPaths.ResolveBundleRoot());
        MediaCache.Configure(layout);
        DiagLog.Initialize(layout.LogPath);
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
