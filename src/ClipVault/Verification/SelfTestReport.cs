namespace ClipVault.Verification;

/// <summary>自测检查项：名称、是否通过、证据详情。</summary>
public sealed class SelfTestCheck
{
    public string Name { get; set; } = "";
    public bool Passed { get; set; }
    public string Detail { get; set; } = "";
}

/// <summary>自测报告：检查项、指标、错误与 mpv 相关日志，落盘为 JSON。</summary>
public sealed class SelfTestReport
{
    public string Timestamp { get; set; } = DateTimeOffset.Now.ToString("o");
    public string App { get; set; } = "ClipVault 0.1.0 (M0)";
    public string VideoPath { get; set; } = "";
    public string LibmpvPath { get; set; } = "";
    public string MpvApiVersion { get; set; } = "";
    public bool Passed { get; set; }
    public long TotalMs { get; set; }
    public List<SelfTestCheck> Checks { get; set; } = new();
    public Dictionary<string, object?> Metrics { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public List<string> RelevantMpvLogs { get; set; } = new();

    public void AddCheck(string name, bool passed, string detail)
    {
        Checks.Add(new SelfTestCheck { Name = name, Passed = passed, Detail = detail });
        Console.WriteLine($"[SELFTEST] {(passed ? "PASS" : "FAIL")} | {name} | {detail}");
        DiagLog.Write($"selftest {(passed ? "PASS" : "FAIL")} | {name} | {detail}");
    }
}
