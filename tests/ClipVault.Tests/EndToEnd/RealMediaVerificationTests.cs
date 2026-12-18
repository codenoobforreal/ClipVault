using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>
/// 真实媒体工具集成层（TestCategory=EndToEnd）：驱动 Core.Verification 的无窗口流程，
/// 需要 runtime/ffmpeg、runtime/libmpv 与 testdata 测试片；不启动窗口。
/// 缺资源时直接失败并给出修复命令（不跳过）；默认快速套件不包含该类别。
/// </summary>
[TestClass]
[TestCategory("EndToEnd")]
public sealed class RealMediaVerificationTests
{
    [TestMethod]
    public async Task LibraryCorePasses()
    {
        var tools = RealMediaEnvironment.Tools();
        string video = RealMediaEnvironment.VideoPath();
        string reportRoot = TestPaths.NewDirectory("m1");
        var report = new SelfTestReport { VideoPath = video, LibmpvPath = tools.LibmpvPath };
        await new LibraryCoreVerification(tools).RunAsync(video, reportRoot, report);
        SelfTestReportAssert.Passed(report);
    }

    [TestMethod]
    public async Task SearchAndRelocationPasses()
    {
        var tools = RealMediaEnvironment.Tools();
        var report = await new SearchVerification(tools)
            .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("search"));
        SelfTestReportAssert.Passed(report);
    }

    [TestMethod]
    public async Task BackupAndImportPasses()
    {
        var tools = RealMediaEnvironment.Tools();
        var report = await new BackupVerification(tools)
            .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("backup"));
        SelfTestReportAssert.Passed(report);
    }

    [TestMethod]
    public async Task MediaProcessModulePasses()
    {
        var tools = RealMediaEnvironment.Tools();
        var report = await new MediaVerification(tools)
            .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("media"));
        SelfTestReportAssert.Passed(report);
    }

    [TestMethod]
    public async Task BulkImportAndBackupPasses()
    {
        var tools = RealMediaEnvironment.Tools();
        // 与 --selftest-m5 默认一致（验证内部分页/偏移断言按 1000 条设计）。
        var report = await new ImportBenchmarkVerification(tools, 1000)
            .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("m5"));
        SelfTestReportAssert.Passed(report);
    }
}
