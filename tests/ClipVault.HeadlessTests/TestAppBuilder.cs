using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(ClipVault.HeadlessTests.TestAppBuilder))]

namespace ClipVault.HeadlessTests;

/// <summary>Headless 测试应用：直接加载真实 App.axaml（Fluent 主题 + Tokens 资源），不需要可见窗口。</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<ClipVault.App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

/// <summary>进程级隔离：把 AppPaths 可写根目录指向独立临时目录，避免 AppServices 初始化的媒体库落到开发目录。</summary>
internal static class TestRoot
{
    private static string _root = "";

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLIPVAULT_ROOT"))) return;
        _root = Path.Combine(Path.GetTempPath(), "clipvault-headless-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("CLIPVAULT_ROOT", _root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(_root)) Directory.Delete(_root, true);
            }
            catch (IOException)
            {
                // 进程退出清理失败不影响结果
            }
            catch (UnauthorizedAccessException)
            {
                // 同上
            }
        };
    }
}
