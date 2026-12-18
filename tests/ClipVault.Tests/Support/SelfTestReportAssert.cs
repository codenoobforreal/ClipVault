using ClipVault.Verification;

namespace ClipVault.Tests;

/// <summary>流程自测报告断言：失败时汇总未通过检查与错误，避免只看到布尔 false。</summary>
internal static class SelfTestReportAssert
{
    public static void Passed(SelfTestReport report)
    {
        var failed = report.Checks.Where(c => !c.Passed).ToList();
        if (report.Errors.Count == 0 && report.Checks.Count > 0 && failed.Count == 0)
        {
            return;
        }
        string details = string.Join("；", failed.Select(c => $"{c.Name}：{c.Detail}"));
        Assert.Fail(
            $"验证报告未通过：检查 {report.Checks.Count - failed.Count}/{report.Checks.Count}，错误 {report.Errors.Count}"
            + (details.Length > 0 ? "。失败项：" + details : "")
            + (report.Errors.Count > 0 ? "。错误：" + string.Join(" | ", report.Errors) : ""));
    }
}
