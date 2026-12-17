using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>
/// 无窗口流程验证接入 <c>dotnet test</c>：直接驱动 Verification 模块（独立临时库与目录、不启动窗口和 libmpv），
/// 让 M1–M3 与媒体进程 module 的业务流程随 gate 自动回归；需要窗口的界面壳检查仍由 --selftest* 覆盖。
/// 缺少测试素材或 ffmpeg 时标记 Inconclusive，不把环境缺失伪装成通过。
/// </summary>
[TestClass]
public sealed class WindowlessVerificationTests
{
    private static void AssertPassed(SelfTestReport report)
    {
        var failed = report.Checks.Where(c => !c.Passed).ToList();
        string details = string.Join("；", failed.Select(c => $"{c.Name}：{c.Detail}"));
        bool ok = report.Errors.Count == 0 && report.Checks.Count > 0 && failed.Count == 0;
        Assert.IsTrue(ok,
            $"验证报告未通过：检查 {report.Checks.Count - failed.Count}/{report.Checks.Count}，错误 {report.Errors.Count}"
            + (details.Length > 0 ? "。失败项：" + details : "")
            + (report.Errors.Count > 0 ? "。错误：" + string.Join(" | ", report.Errors) : ""));
    }

    [TestMethod]
    public async Task LibraryCorePasses()
    {
        var tools = TestEnvironment.TryTools(out var reason);
        if (tools == null) { Assert.Inconclusive(reason); return; }
        string reportRoot = Path.Combine(TestEnvironment.Root, "m1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(reportRoot);
        var report = new SelfTestReport { VideoPath = TestEnvironment.FindVideo()!, LibmpvPath = tools.LibmpvPath };
        await new LibraryCoreVerification(tools).RunAsync(TestEnvironment.FindVideo()!, reportRoot, report);
        AssertPassed(report);
    }

    [TestMethod]
    public async Task SearchAndRelocationPasses()
    {
        var tools = TestEnvironment.TryTools(out var reason);
        if (tools == null) { Assert.Inconclusive(reason); return; }
        var report = await new SearchVerification(tools)
            .RunAsync(TestEnvironment.FindVideo()!, TestEnvironment.NewReportPath("search"));
        AssertPassed(report);
    }

    [TestMethod]
    public async Task BackupAndImportPasses()
    {
        var tools = TestEnvironment.TryTools(out var reason);
        if (tools == null) { Assert.Inconclusive(reason); return; }
        var report = await new BackupVerification(tools)
            .RunAsync(TestEnvironment.FindVideo()!, TestEnvironment.NewReportPath("backup"));
        AssertPassed(report);
    }

    [TestMethod]
    public async Task MediaProcessModulePasses()
    {
        var tools = TestEnvironment.TryTools(out var reason);
        if (tools == null) { Assert.Inconclusive(reason); return; }
        var report = await new MediaVerification(tools)
            .RunAsync(TestEnvironment.FindVideo()!, TestEnvironment.NewReportPath("media"));
        AssertPassed(report);
    }

    [TestMethod]
    public async Task BulkImportAndBackupPasses()
    {
        if (Environment.GetEnvironmentVariable("CLIPVAULT_RUN_BENCHMARK") != "1")
        {
            Assert.Inconclusive("M5 批量压测默认不随 dotnet test 运行；设置 CLIPVAULT_RUN_BENCHMARK=1 或运行 --selftest-m5");
            return;
        }
        var tools = TestEnvironment.TryTools(out var reason);
        if (tools == null) { Assert.Inconclusive(reason); return; }
        // 与 --selftest-m5 默认一致（验证内部分页/偏移断言按 1000 条设计）。
        var report = await new ImportBenchmarkVerification(tools, 1000)
            .RunAsync(TestEnvironment.FindVideo()!, TestEnvironment.NewReportPath("m5"));
        AssertPassed(report);
    }
}
