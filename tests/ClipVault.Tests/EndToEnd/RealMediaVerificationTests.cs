using ClipVault.Media;
using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>真实媒体工具集成层（EndToEnd）：驱动 Core.Verification 的无窗口流程，需要 runtime/ffmpeg、runtime/libmpv 与 testdata；缺资源直接失败（不跳过）。</summary>
[TestClass]
[TestCategory("EndToEnd")]
public sealed class RealMediaVerificationTests
{
    [TestMethod]
    public async Task LibraryCorePasses()
    {
        var tools = RealMediaEnvironment.Tools();
        string video = RealMediaEnvironment.VideoPath();
        var report = new SelfTestReport { VideoPath = video, LibmpvPath = tools.LibmpvPath };
        await new LibraryCoreVerification(tools).RunAsync(video, TestPaths.NewDirectory("m1"), report);
        SelfTestReportAssert.Passed(report);
    }

    [TestMethod]
    public Task SearchAndRelocationPasses() => AssertPassedAsync(tools => new SearchVerification(tools)
        .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("search")));

    [TestMethod]
    public Task BackupAndImportPasses() => AssertPassedAsync(tools => new BackupVerification(tools)
        .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("backup")));

    [TestMethod]
    public Task MediaProcessModulePasses() => AssertPassedAsync(tools => new MediaVerification(tools)
        .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("media")));

    // 与 --selftest-import-benchmark 默认一致（验证内部分页/偏移断言按 1000 条设计）。
    [TestMethod]
    public Task BulkImportAndBackupPasses() => AssertPassedAsync(tools => new ImportBenchmarkVerification(tools, 1000)
        .RunAsync(RealMediaEnvironment.VideoPath(), TestEnvironment.NewReportPath("import-benchmark")));

    private static async Task AssertPassedAsync(Func<MediaTools, Task<SelfTestReport>> run) => SelfTestReportAssert.Passed(await run(RealMediaEnvironment.Tools()));
}
