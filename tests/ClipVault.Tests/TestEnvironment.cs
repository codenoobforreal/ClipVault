using ClipVault.Media;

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

    /// <summary>测试素材：仓库 testdata 下的 4K H.264 样本（由 scripts/make-testdata.cs 生成，不入库）。</summary>
    public static string? FindVideo()
    {
        var path = Path.Combine(AppPaths.BundleRoot, "testdata", "clip_4k_h264.mp4");
        return File.Exists(path) ? path : null;
    }

    /// <summary>外部工具与视频素材齐备时返回工具集，否则返回 null 并给出跳过原因。</summary>
    public static MediaTools? TryTools(out string skipReason)
    {
        var tools = MediaTools.Create(new ClipVault.Config.AppConfig());
        if (FindVideo() == null)
        {
            skipReason = "缺少 testdata/clip_4k_h264.mp4（先运行 dotnet run scripts/make-testdata.cs）";
            return null;
        }
        if (tools.FfmpegPath.Length == 0 || tools.FfprobePath.Length == 0)
        {
            skipReason = "缺少 runtime/ffmpeg 或 PATH 中的 ffmpeg.exe / ffprobe.exe";
            return null;
        }
        skipReason = "";
        return tools;
    }

    public static string NewReportPath(string name)
        => Path.Combine(_root, "reports", name + ".json");
}
