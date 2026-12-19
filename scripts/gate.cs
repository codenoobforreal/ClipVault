#!/usr/bin/env dotnet
// ClipVault 静态门禁：把 Rust 的 cargo check / clippy / cargo fmt --check 三件套
// 收敛成一条命令。只依赖 .NET SDK。
//
//   dotnet run scripts/gate.cs -- --fast   规则检查 + 严格构建 + 格式校验 + 单元测试（快速：Unit + Integration，零外部依赖/零跳过）
//   dotnet run scripts/gate.cs -- --full   再叠加裁剪分析 + 真实媒体集成（EndToEnd：ffmpeg/libmpv/testdata）+ 端到端冒烟（default/eof/proxy-failure）+ 审计 + 锁文件 + 性能阈值
//                                          （本地提交/打包前跑；真实媒体集成、冒烟与性能阈值需要桌面会话、runtime 工具与 testdata 测试片）
//   --fresh                                忽略已有 PASS 记录，强制全部步骤重跑（默认按步骤输入指纹复用，见下）
//
// 证据复用：每个可复用步骤把「输入指纹 + PASS 结论」记到 .artifacts/gate/stamps/<步骤>.json；
// 再次运行时只要该步骤声明的输入（源码/工程配置/运行时/测试片/场景参数 + dotnet 版本）内容未变且
// 产物仍在，就直接沿用上次 PASS 并打印 [REUSE ...]，不重复编译/测试/启动窗口。任何输入变化都会让
// 指纹失效自动重跑；FAIL 结论从不复用；--full 的 PASS 可被同输入的 --fast 复用，反之不行。
//
// 严格档来源：src/ClipVault.Win/ClipVault.Win.csproj 的 AnalysisMode=Recommended +
// TreatWarningsAsErrors=true，所以「构建」这一步本身等价于 clippy 以错误级别生效；
// 依赖漏洞由 NuGetAudit（NuGetAuditMode=all）在还原/构建期报出，同样升级为错误。
// 本脚本只做编排与汇总，不改仓库源码；并行批次的子进程输出按步骤缓冲后按序打印，任一步失败仍使 gate 非零退出。

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

// 子进程统一关闭 dotnet CLI 遥测/首次体验提示：遥测落盘在受限网络下会阻塞约 10 秒，
// 足以让测试步骤（阈值 5s）假失败；这里设进程级环境变量，所有子进程继承。
Environment.SetEnvironmentVariable("DOTNET_CLI_TELEMETRY_OPTOUT", "1");
Environment.SetEnvironmentVariable("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1");
Environment.SetEnvironmentVariable("DOTNET_NOLOGO", "1");

string root = FindRepoRoot(Environment.CurrentDirectory);
string winProj = Path.Combine(root, "src", "ClipVault.Win", "ClipVault.Win.csproj");
string coreProj = Path.Combine(root, "src", "ClipVault.Core", "ClipVault.Core.csproj");
string testProj = Path.Combine(root, "tests", "ClipVault.Tests", "ClipVault.Tests.csproj");
string testFastSettings = Path.Combine(root, "tests", "ClipVault.Tests", "ClipVault.Tests.runsettings");
string testEndToEndSettings = Path.Combine(root, "tests", "ClipVault.Tests", "ClipVault.Tests.e2e.runsettings");
string controlHelper = Path.Combine(root, ".agents", "skills", "verify-clipvault", "scripts", "control_clipvault.cs");
string coreLockFile = Path.Combine(root, "src", "ClipVault.Core", "packages.lock.json");
string winLockFile = Path.Combine(root, "src", "ClipVault.Win", "packages.lock.json");

// 性能阈值（冷启动中位数与工作集）：回归护栏，不是微基准。
// 阈值刻意留出数倍余量；当前实测值由「性能阈值」步骤每次运行打印，这里不写基线数字（会漂移）。
// 快速套件时间阈值：基线 gate --full 的测试步骤 10.5s（102 用例、全部含真实媒体验证同跑），
// 分层后快速套件（Unit + Integration，97 用例）目标降幅 ≥ 50%，阈值取 5.0s（实测约 2–3s，含 dotnet test 启动与 TRX 落盘）。
const double MaxFastTestStepSeconds = 5.0;
// 真实媒体集成（EndToEnd，5 用例）单独成步：基线整步 10.5s 中约 5s 来自该层；阈值留余量防环境抖动。
const double MaxEndToEndTestSeconds = 12.0;
const double MaxReadyMs = 4000;
const double MaxWorkingSetMib = 700;
const double MaxPrivateMib = 500;
const string SmokeVideo = "testdata/clip_4k_h264.mp4";
const string SmokeFixHint = "先运行 dotnet run scripts/make-testdata.cs 生成 testdata/clip_4k_h264.mp4，并确认 runtime/ffmpeg、runtime/libmpv 与桌面会话可用";
string[] smokeScenarios = ["default", "eof", "proxy-failure"];

string tier = "fast";
bool fresh = false;
foreach (var arg in args)
{
    switch (arg)
    {
        case "-h" or "--help":
            Console.WriteLine("用法: dotnet run scripts/gate.cs -- [--fast|--full] [--fresh]（默认 --fast）");
            Console.WriteLine("  --fast   规则检查 + 严格构建 + 格式校验 + 单元测试（快速：Unit + Integration，零外部依赖/零跳过）");
            Console.WriteLine("  --full   再叠加裁剪分析、真实媒体集成（EndToEnd：ffmpeg/libmpv/testdata 流程验证）、端到端冒烟（default/eof/proxy-failure，真实窗口 + libmpv/FFmpeg）、依赖漏洞审计、锁文件与性能阈值（真实媒体集成、冒烟与性能阈值需要桌面会话、runtime 工具与 testdata 测试片）");
            Console.WriteLine("  --fresh  忽略已有 PASS 记录强制重跑（默认输入指纹未变的步骤复用 .artifacts/gate/stamps/ 里的 PASS 并标注 REUSE）");
            return 0;
        case "--fast":
            tier = "fast";
            break;
        case "--full":
            tier = "full";
            break;
        case "--fresh":
            fresh = true;
            break;
        default:
            Console.Error.WriteLine($"[gate] 错误：未知参数 {arg}（--help 查看用法）");
            return 2;
    }
}

// 生成门禁工作区：一次 MSBuild 调用同时构建 WinUI 壳、核心层与测试工程，并让后续 format/test 进程复用产物。
// 文件放在忽略的 .artifacts/gate/ 下，绝对项目路径与仓库位置无关。
string gateWorkspace = Path.Combine(root, ".artifacts", "gate", "ClipVault.gate.slnx");
string trimLockFile = Path.Combine(root, ".artifacts", "gate", "ClipVault.trim.lock.json");
Directory.CreateDirectory(Path.GetDirectoryName(gateWorkspace)!);
File.WriteAllText(gateWorkspace,
    "<Solution>\n" +
    $"  <Project Path=\"{System.Security.SecurityElement.Escape(coreProj)}\" />\n" +
    $"  <Project Path=\"{System.Security.SecurityElement.Escape(winProj)}\" />\n" +
    $"  <Project Path=\"{System.Security.SecurityElement.Escape(testProj)}\" />\n" +
    "</Solution>\n",
    new UTF8Encoding(false));

Task<(bool Ok, string Detail, string[] Lines)>?[] formatTasks = new Task<(bool, string, string[])>?[3];
Task<string>? auditTask = null;
string? auditOutput = null;

string tfmWin = ReadCsprojProperty(winProj, "TargetFramework");
string ridWin = ReadCsprojProperty(winProj, "RuntimeIdentifier", "win-x64");
string tfmTests = ReadCsprojProperty(testProj, "TargetFramework");
string winExeRel = Path.Combine("src", "ClipVault.Win", "bin", "Debug", tfmWin, ridWin, "ClipVault.exe");
string testsDllRel = Path.Combine("tests", "ClipVault.Tests", "bin", "Debug", tfmTests, "ClipVault.Tests.dll");

// 步骤输入集合：只声明真正影响该步结论的文件/目录，步内输入变化才让该步的 PASS 记录失效。
// 拿不准归属的新输入就加进对应步骤（宁可多失效，不可漏失效）；未列入的文档改动不会触发构建/测试重跑。
string[] rootConfigFiles = ["global.json", "ClipVault.slnx", ".editorconfig", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];
string[] codeDirs = ["src", "tests"];
string[] winDirs = ["src"];
string[] runtimeDirs = ["runtime/ffmpeg"];
string[] runtimeFiles = ["runtime/libmpv/win-x64/libmpv-2.dll", SmokeVideo];
string[] runtimeInputFiles = [.. rootConfigFiles, .. runtimeFiles];
string controlHelperRel = ".agents/skills/verify-clipvault/scripts/control_clipvault.cs";
// 规则步还依赖 git 状态（历史提交主题、主工作树洁净、hooks 配置、HEAD），这些不是普通文件，单独计入指纹。
string rulesGitState = string.Join("\n", [
    "head=" + GitOutput(root, "rev-parse", "HEAD"),
    "branch=" + GitOutput(root, "rev-parse", "--abbrev-ref", "HEAD"),
    "hooks=" + GitOutput(root, "config", "core.hooksPath"),
    "subjects=" + GitOutput(root, "log", "-20", "--pretty=%s"),
    "status=" + GitOutput(root, "status", "--porcelain=v1", "--untracked-files=normal"),
]);

var steps = new List<Step>
{
    new("rules", "规则", true,
        ["src", "tests", "scripts", ".agents", ".githooks", "docs/releases"],
        ["README.md", "AGENTS.md", "GLOSSARY.md", "GLOSSARY-MAP.md", "THIRD-PARTY-NOTICES.md", ".editorconfig", "global.json"],
        ["rules-git:" + rulesGitState], [],
        () => RunStep("dotnet", root, ["run", Path.Combine(root, "scripts", "check-repeated-mistakes.cs")])),
    new("build", "构建", true, codeDirs, rootConfigFiles, [], [winExeRel, testsDllRel],
        () =>
        {
            var buildResult = RunStep("dotnet", root, ["build", gateWorkspace, "-c", "Debug", "-v", "minimal"]);
            if (tier == "full") StartAudit();
            return buildResult;
        }),
    // 格式放进 fast 档：格式问题在改动当场暴露，比拖到提交时便宜。
    // 三个工程互不写文件，各自声明输入；复用时未改动工程不再跑 dotnet format。
    new("format-win", "格式（WinUI 壳）", true, ["src/ClipVault.Win"], [".editorconfig"], [], [], () => FormatStep(0)),
    new("format-core", "格式（核心层）", true, ["src/ClipVault.Core"], [".editorconfig"], [], [], () => FormatStep(1)),
    new("format-tests", "格式（单元测试）", true, ["tests/ClipVault.Tests"], [".editorconfig"], [], [], () => FormatStep(2)),
    // 快速套件默认只含 Unit + Integration（TestCategory!=EndToEnd，runsettings：ClipVault.Tests.runsettings）：
    // 纯逻辑 + 本地 SQLite/文件/假 adapter，不接触 runtime 与 testdata，要求零跳过；耗时阈值见 MaxFastTestStepSeconds。
    new("tests-fast", "单元测试（快速：Unit + Integration，零跳过）", true, codeDirs, rootConfigFiles, [], [testsDllRel], FastTestStep),
};
if (tier == "full")
{
    // WinUI 壳用 PublishAot=true 发布；构建期开裁剪分析，让 IL2xxx 在 gate 阶段就以错误暴露，
    // 而不是等到 pack 才发现（AOT/裁剪对反射路径最敏感）。
    steps.Add(new("trim", "裁剪分析", true, codeDirs, rootConfigFiles, [], [winExeRel], TrimAnalyzeStep));
    // 真实媒体工具流程验证：需要 runtime/ffmpeg、runtime/libmpv 与 testdata 测试片；缺资源直接失败并提示修复命令（不跳过）。
    // 与快速套件分步运行，避免它们的真实进程耗时掩盖纯逻辑回归的耗时信号。
    steps.Add(new("tests-e2e", "真实媒体集成（EndToEnd，零跳过）", true,
        [.. codeDirs, .. runtimeDirs], runtimeInputFiles, [], [testsDllRel], EndToEndTestStep));
    // 端到端冒烟只收高风险 + 低成本场景：default 守播放/快捷键/代理切换，eof 守片尾状态竞争，proxy-failure 守失败回退；
    // library/m2/m3/m4/m5 的窗口壳流程依赖外部进程且耗时较长，逻辑已由 dotnet test 覆盖，留到发布前全量验证。
    // 冒烟按串行独占运行，且开始前确认后台审计已落地，避免 CPU/网络负载污染真实播放与性能断言。
    foreach (var scenario in smokeScenarios)
    {
        string label = "gate-smoke-" + scenario;
        string scenarioName = scenario;
        steps.Add(new("smoke-" + scenarioName, $"端到端冒烟（{scenarioName}）", true,
            winDirs, [.. runtimeInputFiles, controlHelperRel], [],
            [Path.Combine(".artifacts", "verify-clipvault", label, "report.json")],
            () =>
            {
                if (scenarioName == smokeScenarios[0]) EnsureAuditSettled();
                return RunStep("dotnet", root,
                    ["run", controlHelper, "--", "selftest", "--video", SmokeVideo,
                     "--name", label, "--scenario", scenarioName, "--target", "dev",
                     "--root", ".artifacts/verify-clipvault/roots/" + label],
                    SmokeFixHint);
            }));
    }
    steps.Add(new("audit", "依赖审计", false, [], [], [], [], AuditDependencies));
    steps.Add(new("lockfiles", "锁文件", false, [], [], [], [], LockFileStep));
    steps.Add(new("perf", "性能阈值", true,
        winDirs, [.. runtimeInputFiles, controlHelperRel], [], [winExeRel], PerfThresholdStep));
}

Console.WriteLine($"[gate] {root}");
string tierLabel = tier switch
{
    "full" => "full（规则 + 构建 + 格式 + 单元测试快速套件 + 裁剪分析 + 真实媒体集成 EndToEnd + 端到端冒烟 default/eof/proxy-failure + 审计 + 锁文件 + 性能阈值）",
    _ => "fast（规则 + 构建 + 格式）",


};
Console.WriteLine($"[gate] 档位: {tierLabel}");

// 门禁自身不得留下副作用：运行前后各取一次 git 状态，任何被跟踪/未忽略文件的改写都判 FAIL。
// 典型事例是 EnableTrimAnalyzer 的隐式 ILLink.Tasks 经 restore 改写已入库的 packages.lock.json。
string? statusBefore = ReadGitStatus(root);
var watch = Stopwatch.StartNew();
bool allOk = true;
int index = 0;
int reusedSteps = 0;
int ranSteps = 0;
var fileHashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
string unreadableSalt = Guid.NewGuid().ToString("N");
string? dotnetVersion = null;
foreach (var step in steps)
{
    index++;
    Console.WriteLine();
    Console.WriteLine($"[gate] ({index}/{steps.Count}) {step.Name}");
    var stepWatch = Stopwatch.StartNew();
    bool ok = true;
    string detail = "";
    string? reusedAt = null;
    string? fingerprint = null;
    if (step.Reusable)
    {
        fingerprint = ComputeFingerprint(step);
        bool outputsReady = step.Outputs.All(o => File.Exists(Path.Combine(root, o)));
        if (!fresh && outputsReady && TryReadStamp(step, fingerprint) is { } stamp)
        {
            (ok, detail) = (true, stamp.Detail);
            reusedAt = stamp.FinishedAt;
            reusedSteps++;
        }
    }
    if (reusedAt is null)
    {
        ranSteps++;
        try
        {
            (ok, detail) = step.Run();
        }
        catch (Exception ex)
        {
            (ok, detail) = (false, ex.Message);
        }
        if (fingerprint is not null)
        {
            if (ok)
            {
                SaveStamp(step, fingerprint, detail);
            }
            else
            {
                DeleteStamp(step);
            }
        }
    }
    stepWatch.Stop();
    allOk &= ok;
    string reuseNote = reusedAt is not null
        ? $" [REUSE 沿用 {reusedAt} 的 PASS，记录 {Path.GetRelativePath(root, StampPath(step.Key))}]"
        : "";
    Console.WriteLine($"[gate] ({index}/{steps.Count}) {step.Name}: {(ok ? "PASS" : "FAIL")}{reuseNote} ({stepWatch.Elapsed.TotalSeconds:0.0}s)"
                      + (detail.Length > 0 ? $" — {detail}" : ""));
}
watch.Stop();

if (statusBefore is not null)
{
    string? statusAfter = ReadGitStatus(root);
    if (statusAfter is null || !string.Equals(statusBefore, statusAfter, StringComparison.Ordinal))
    {
        allOk = false;
        Console.WriteLine();
        Console.WriteLine($"[gate] FAIL 工作区污染：本次运行改写了仓库文件（{DescribeStatusDelta(statusBefore, statusAfter ?? "")}）；" +
                          "构建/脚本必须把产物与锁文件写进忽略目录 .artifacts 或临时目录（例如 -p:NuGetLockFilePath=...），" +
                          "或先提交/还原这些改动再跑 gate");
    }
}

Console.WriteLine();
Console.WriteLine($"[gate] {(allOk ? "PASS" : "FAIL")} wall={watch.Elapsed.TotalSeconds:0.0}s（复用 {reusedSteps} 步，重跑 {ranSteps} 步）");
if (!allOk)
{
    Console.WriteLine("[gate] 修正上面的 FAIL 步骤后重跑；规则失败时按错误信息里的文件/行号与改法处理。");
}
return allOk ? 0 : 1;

// --------------------------------------------------------------------------- stamps

string GetDotnetVersion() => dotnetVersion ??= RunCapture("dotnet", root, ["--version"]).Trim();

string StampPath(string key) => Path.Combine(root, ".artifacts", "gate", "stamps", key + ".json");

string FileContentHash(string fullPath)
{
    var info = new FileInfo(fullPath);
    string cacheKey = fullPath + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
    if (fileHashCache.TryGetValue(cacheKey, out string? cached))
    {
        return cached;
    }
    string hash;
    try
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        hash = Convert.ToHexString(SHA256.HashData(stream));
    }
    catch (Exception)
    {
        // 读不到的文件给本次运行专属盐值：下次指纹必然不同，不会基于不确定输入复用。
        hash = "unreadable-" + unreadableSalt;
    }
    fileHashCache[cacheKey] = hash;
    return hash;
}

string ComputeFingerprint(Step step)
{
    static bool IsBuildOutput(string rel)
    {
        foreach (var segment in rel.Split('/', '\\'))
        {
            if (segment is "bin" or "obj" or ".artifacts" or ".git")
            {
                return true;
            }
        }
        return false;
    }

    var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
    foreach (var dir in step.Dirs)
    {
        string fullDir = Path.Combine(root, dir);
        if (!Directory.Exists(fullDir))
        {
            entries["missing-dir:" + dir.Replace('\\', '/')] = "1";
            continue;
        }
        foreach (var file in Directory.EnumerateFiles(fullDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (IsBuildOutput(rel))
            {
                continue;
            }
            entries[rel] = FileContentHash(file);
        }
    }
    foreach (var file in step.Files)
    {
        string rel = file.Replace('\\', '/');
        string full = Path.Combine(root, file);
        entries[rel] = File.Exists(full) ? FileContentHash(full) : "missing";
    }
    var manifest = new StringBuilder();
    manifest.Append("step=").Append(step.Key).Append('\n');
    manifest.Append("dotnet=").Append(GetDotnetVersion()).Append('\n');
    foreach (var token in step.ExtraTokens)
    {
        manifest.Append("extra=").Append(token.Replace("\r", "")).Append('\n');
    }
    foreach (var (rel, hash) in entries)
    {
        manifest.Append(rel).Append('\0').Append(hash).Append('\n');
    }
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())));
}

StampInfo? TryReadStamp(Step step, string fingerprint)
{
    string path = StampPath(step.Key);
    if (!File.Exists(path))
    {
        return null;
    }
    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var el = doc.RootElement;
        if (el.TryGetProperty("passed", out var passed) && passed.ValueKind == JsonValueKind.True &&
            el.TryGetProperty("fingerprint", out var fp) && fp.GetString() == fingerprint &&
            el.TryGetProperty("finishedAt", out var at) && at.GetString() is { Length: > 0 } finishedAt)
        {
            return new StampInfo(finishedAt, el.TryGetProperty("detail", out var detail) ? detail.GetString() ?? "" : "");
        }
    }
    catch (Exception)
    {
        // 记录损坏按无记录处理，重跑并覆盖
    }
    return null;
}

void SaveStamp(Step step, string fingerprint, string detail)
{
    string path = StampPath(step.Key);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    var payload = new JsonObject
    {
        ["step"] = step.Key,
        ["fingerprint"] = fingerprint,
        ["passed"] = true,
        ["tier"] = tier,
        ["finishedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
        ["detail"] = detail,
    };
    File.WriteAllText(path, payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
}

void DeleteStamp(Step step)
{
    try
    {
        string path = StampPath(step.Key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
    catch (IOException)
    {
        // 删除旧记录失败不影响本次结论
    }
}

static string ReadCsprojProperty(string csprojPath, string name, string? fallback = null)
{
    try
    {
        string? value = XDocument.Load(csprojPath).Descendants()
            .FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
        if (!string.IsNullOrEmpty(value))
        {
            return value;
        }
    }
    catch (Exception)
    {
        // 读取失败走 fallback / 抛错
    }
    return fallback ?? throw new InvalidOperationException($"无法从 {csprojPath} 读取 <{name}>");
}

static string GitOutput(string workdir, params string[] gitArgs) => RunCapture("git", workdir, gitArgs).Trim();

// --------------------------------------------------------------------------- steps

(bool Ok, string Detail) RunStep(string exe, string workdir, string[] stepArgs, string fixHint = "")
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workdir,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in stepArgs)
    {
        psi.ArgumentList.Add(a);
    }

    // MSBuild 会把同一条诊断输出两次（编译期 + 汇总），逐行数会翻倍。
    // 门禁是诊断数的唯一口径：这里按整行去重后报数，避免人手数错。
    var diagnostics = new HashSet<string>(StringComparer.Ordinal);
    void Consume(string? line)
    {
        if (line is null)
        {
            return;
        }
        Console.WriteLine("    " + line);
        if (line.Contains(": error ", StringComparison.Ordinal) || line.Contains(": warning ", StringComparison.Ordinal))
        {
            diagnostics.Add(line.Trim());
        }
    }

    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
    var outTask = Task.Run(() =>
    {
        string? line;
        while ((line = proc.StandardOutput.ReadLine()) is not null)
        {
            Consume(line);
        }
    });
    var errTask = Task.Run(() =>
    {
        string? line;
        while ((line = proc.StandardError.ReadLine()) is not null)
        {
            Consume(line);
        }
    });
    proc.WaitForExit();
    Task.WaitAll(outTask, errTask);

    int errors = diagnostics.Count(d => d.Contains(": error ", StringComparison.Ordinal));
    int warnings = diagnostics.Count - errors;
    string counts = diagnostics.Count == 0 ? "无诊断" : $"去重后 {errors} 错误 / {warnings} 警告";
    if (proc.ExitCode == 0)
    {
        return (true, counts);
    }
    string detail = $"exit {proc.ExitCode}（{counts}）";
    return (false, fixHint.Length > 0 ? detail + "；" + fixHint : detail);
}

(bool Ok, string Detail) AuditDependencies()
{
    // 真正的门禁在构建期（NuGetAuditMode=all + TreatWarningsAsErrors），这里只把清单打给人看；
    // 输出语言随系统变化，所以不解析文本、不据此判失败，失败仍由构建步骤兜底。
    if (auditTask is null)
    {
        return (true, "构建步骤已复用上次 PASS，依赖清点沿用原构建期 NuGetAudit 结论");
    }
    string output = EnsureAuditSettled();
    string[] lines = output.Replace("\r\n", "\n").Split('\n')
        .Where(l => l.Trim().Length > 0)
        .TakeLast(4)
        .ToArray();
    foreach (var line in lines)
    {
        Console.WriteLine("    " + line.Trim());
    }
    return (true, lines.Length > 0 ? "" : "（无输出）");
}

void StartAudit()
{
    auditTask ??= Task.Run(() => RunCapture("dotnet", root,
        ["list", winProj, "package", "--vulnerable", "--include-transitive", "--no-restore"]));
}

string EnsureAuditSettled()
{
    if (auditOutput is not null) return auditOutput;
    if (auditTask is null) return "";
    auditOutput = auditTask.GetAwaiter().GetResult();
    return auditOutput;
}

(bool Ok, string Detail) FormatStep(int index)
{
    // 每个工程独立起任务：复用的工程不再启动 dotnet format，未复用的照常校验。
    formatTasks[index] ??= Task.Run(() => index switch
    {
        0 => RunCaptured("dotnet", root,
            ["format", winProj, "--verify-no-changes", "--no-restore", "--verbosity", "minimal"],
            "运行 dotnet format src/ClipVault.Win/ClipVault.Win.csproj whitespace 修复后重跑"),
        1 => RunCaptured("dotnet", root,
            ["format", coreProj, "--verify-no-changes", "--no-restore", "--verbosity", "minimal"],
            "运行 dotnet format src/ClipVault.Core/ClipVault.Core.csproj whitespace 修复后重跑"),
        _ => RunCaptured("dotnet", root,
            ["format", testProj, "--verify-no-changes", "--no-restore", "--verbosity", "minimal"],
            "运行 dotnet format tests/ClipVault.Tests/ClipVault.Tests.csproj whitespace 修复后重跑"),
    });
    var res = formatTasks[index]!.GetAwaiter().GetResult();
    PrintCaptured(res.Lines);
    return (res.Ok, res.Detail);
}

(bool Ok, string Detail) TrimAnalyzeStep()
{
    // EnableTrimAnalyzer 的隐式 ILLink.Tasks 会被 restore 写进锁定文件；本次构建使用独立锁文件副本，
    // 保证真实裁剪分析运行且不改写仓库里已入库的 packages.lock.json。
    string trimCoreLockFile = Path.Combine(root, ".artifacts", "gate", "ClipVault.Core.trim.lock.json");
    if (File.Exists(coreLockFile))
    {
        File.Copy(coreLockFile, trimCoreLockFile, overwrite: true);
    }
    if (File.Exists(winLockFile))
    {
        File.Copy(winLockFile, trimLockFile, overwrite: true);
    }
    // 核心层与应用工程各自用独立锁文件副本还原（RestoreRecursive=false 避免互相覆盖），
    // 再用 --no-restore 统一构建做裁剪分析；否则第二个工程的还原会把第一个工程的锁文件覆盖掉。
    var coreRestore = RunStep("dotnet", root,
        ["restore", coreProj, "-p:RestoreRecursive=false", "-p:EnableTrimAnalyzer=true",
         $"-p:NuGetLockFilePath={trimCoreLockFile}", "-v", "minimal"]);
    if (!coreRestore.Ok)
    {
        return coreRestore;
    }
    var appRestore = RunStep("dotnet", root,
        ["restore", winProj, "-p:RestoreRecursive=false", "-p:EnableTrimAnalyzer=true",
         $"-p:NuGetLockFilePath={trimLockFile}", "-v", "minimal"]);
    if (!appRestore.Ok)
    {
        return appRestore;
    }
    return RunStep("dotnet", root,
        ["build", winProj, "-c", "Debug", "--no-restore", "-p:EnableTrimAnalyzer=true",
         $"-p:NuGetLockFilePath={trimLockFile}", "-v", "minimal"]);
}

(bool Ok, string Detail) FastTestStep()
    => RunTests("fast", testFastSettings, MaxFastTestStepSeconds,
        "快速套件应只跑 Unit + Integration（TestCategory!=EndToEnd）；若测试误依赖 runtime/testdata 或耗时超标，先看上面的失败用例与筛选输出");

(bool Ok, string Detail) EndToEndTestStep()
    => RunTests("e2e", testEndToEndSettings, MaxEndToEndTestSeconds,
        "先运行 dotnet run scripts/make-testdata.cs 生成 testdata/clip_4k_h264.mp4，并确认 runtime/ffmpeg 与 runtime/libmpv 可用");

(bool Ok, string Detail) RunTests(string label, string settingsFile, double maxSeconds, string fixHint)
{
    if (!File.Exists(settingsFile))
    {
        return (false, $"缺少测试运行设置文件：{Path.GetRelativePath(root, settingsFile)}");
    }
    string resultsDir = Path.Combine(root, ".artifacts", "gate", "trx");
    Directory.CreateDirectory(resultsDir);
    string trxName = label + ".trx";
    string trxPath = Path.Combine(resultsDir, trxName);
    try
    {
        if (File.Exists(trxPath)) File.Delete(trxPath);
    }
    catch (IOException)
    {
        return (false, $"无法清理旧 TRX：{Path.GetRelativePath(root, trxPath)}");
    }

    var args = new List<string>
    {
        "test", testProj, "-c", "Debug", "--no-build", "--no-restore", "-v", "minimal",
        "--settings", settingsFile,
        "--logger", "trx;LogFileName=" + trxName,
        "--results-directory", resultsDir,
    };
    var sw = Stopwatch.StartNew();
    var res = RunCaptured("dotnet", root, args.ToArray(), fixHint);
    sw.Stop();
    PrintCaptured(res.Lines);
    if (!res.Ok)
    {
        return (false, res.Detail + $"（耗时 {sw.Elapsed.TotalSeconds:0.0}s）");
    }
    if (!File.Exists(trxPath))
    {
        return (false, $"测试进程退出 0 但未生成 TRX：{Path.GetRelativePath(root, trxPath)}");
    }

    // TRX Counters 是语言无关的唯一口径：全部用例必须 Passed，且 skipped/inconclusive/failed/error 均为 0（零跳过）。
    var counters = XDocument.Load(trxPath).Descendants()
        .FirstOrDefault(e => e.Name.LocalName == "Counters");
    if (counters is null)
    {
        return (false, $"TRX 缺少 Counters：{Path.GetRelativePath(root, trxPath)}");
    }
    int total = Counter(counters, "total");
    int passed = Counter(counters, "passed");
    int failed = Counter(counters, "failed");
    int error = Counter(counters, "error");
    int notExecuted = Counter(counters, "notExecuted");
    int inconclusive = Counter(counters, "inconclusive");
    int timeout = Counter(counters, "timeout");
    int aborted = Counter(counters, "aborted");
    string counts = $"{passed}/{total} 通过";
    if (total <= 0 || passed != total || failed + error + notExecuted + inconclusive + timeout + aborted > 0)
    {
        return (false, $"{counts}，失败 {failed}，错误 {error}，跳过/未执行 {notExecuted}，不确定 {inconclusive}，超时 {timeout}，中止 {aborted}（要求全部通过且零跳过）");
    }
    if (sw.Elapsed.TotalSeconds > maxSeconds)
    {
        return (false, $"{counts}，跳过 0，耗时 {sw.Elapsed.TotalSeconds:0.0}s 超过阈值 {maxSeconds:0.0}s");
    }
    return (true, $"{counts}，跳过 0，耗时 {sw.Elapsed.TotalSeconds:0.0}s（阈值 {maxSeconds:0.0}s）");
}

static int Counter(XElement counters, string name)
    => int.TryParse(counters.Attribute(name)?.Value, System.Globalization.NumberStyles.Integer,
        System.Globalization.CultureInfo.InvariantCulture, out int value) ? value : 0;

static void PrintCaptured(string[] lines)
{
    foreach (var line in lines)
    {
        Console.WriteLine("    " + line);
    }
}

(bool Ok, string Detail, string[] Lines) RunCaptured(string exe, string workdir, string[] stepArgs, string fixHint = "")
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workdir,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in stepArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
    var outTask = proc.StandardOutput.ReadToEndAsync();
    var errTask = proc.StandardError.ReadToEndAsync();
    proc.WaitForExit();
    string stdout = outTask.GetAwaiter().GetResult();
    string stderr = errTask.GetAwaiter().GetResult();
    string combined = stdout;
    if (stderr.Length > 0)
    {
        if (combined.Length > 0 && !combined.EndsWith('\n')) combined += "\n";
        combined += stderr;
    }
    string[] lines = combined.Replace("\r\n", "\n").Split('\n');
    if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];

    var diagnostics = new HashSet<string>(StringComparer.Ordinal);
    foreach (var line in lines)
    {
        if (line.Contains(": error ", StringComparison.Ordinal) || line.Contains(": warning ", StringComparison.Ordinal))
            diagnostics.Add(line.Trim());
    }
    int errors = diagnostics.Count(d => d.Contains(": error ", StringComparison.Ordinal));
    int warnings = diagnostics.Count - errors;
    string counts = diagnostics.Count == 0 ? "无诊断" : $"去重后 {errors} 错误 / {warnings} 警告";
    if (proc.ExitCode == 0) return (true, counts, lines);
    string detail = $"exit {proc.ExitCode}（{counts}）";
    return (false, fixHint.Length > 0 ? detail + "；" + fixHint : detail, lines);
}

(bool Ok, string Detail) LockFileStep()
{
    string[] lockFiles =
    [
        coreLockFile,
        winLockFile,
        Path.Combine(root, "tests", "ClipVault.Tests", "packages.lock.json"),
    ];
    var missing = lockFiles.Where(f => !File.Exists(f)).Select(f => Path.GetRelativePath(root, f)).ToList();
    if (missing.Count > 0)
    {
        return (false, $"缺少 {string.Join("、", missing)}；运行对应 csproj 的 dotnet restore 生成并入库");
    }
    long totalKb = lockFiles.Sum(f => new FileInfo(f).Length / 1024);
    return (true, $"{string.Join("、", lockFiles.Select(f => Path.GetRelativePath(root, f)))}（共 {totalKb} KB）");
}

(bool Ok, string Detail) PerfThresholdStep()
{
    string outPath = Path.Combine(Path.GetTempPath(), $"clipvault-bench-{Guid.NewGuid():N}.json");
    try
    {
        var (benchOk, _) = RunStep("dotnet", root,
            ["run", controlHelper, "--", "bench", "--target", "dev", "--runs", "1", "--out", outPath]);
        if (!benchOk || !File.Exists(outPath))
        {
            return (false, "bench 未能完成（需要桌面会话启动一次应用，见 data/clipvault.log）");
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
        if (!doc.RootElement.TryGetProperty("summary", out var summary) ||
            !summary.TryGetProperty("library", out var library))
        {
            return (false, "bench 证据里没有 library 模式的中位数");
        }
        double readyMs = library.GetProperty("median_ready_ms").GetDouble();
        double wsMib = library.GetProperty("median_ws_mib").GetDouble();
        double privMib = library.GetProperty("median_priv_mib").GetDouble();
        string measured = $"ready={readyMs:0} ms / ws={wsMib:0.0} MiB / priv={privMib:0.0} MiB";
        bool withinBudget = readyMs <= MaxReadyMs && wsMib <= MaxWorkingSetMib && privMib <= MaxPrivateMib;
        return (withinBudget, withinBudget
            ? measured
            : $"{measured} 超过阈值 ready<={MaxReadyMs:0} ms / ws<={MaxWorkingSetMib:0} MiB / priv<={MaxPrivateMib:0} MiB");
    }
    finally
    {
        try
        {
            File.Delete(outPath);
        }
        catch (IOException)
        {
            // 临时证据清理失败不影响结论
        }
    }
}

static string RunCapture(string exe, string workdir, string[] exeArgs)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workdir,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in exeArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi);
    if (proc is null)
    {
        return "";
    }
    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
    var stderrTask = proc.StandardError.ReadToEndAsync();
    proc.WaitForExit();
    return stdoutTask.GetAwaiter().GetResult() + stderrTask.GetAwaiter().GetResult();
}

static string? ReadGitStatus(string root)
{
    var psi = new ProcessStartInfo("git")
    {
        WorkingDirectory = root,
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    psi.ArgumentList.Add("status");
    psi.ArgumentList.Add("--porcelain=v1");
    psi.ArgumentList.Add("--untracked-files=normal");
    try
    {
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return null;
        }
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return proc.ExitCode == 0 ? stdout : null;
    }
    catch (Exception)
    {
        return null;
    }
}

static string DescribeStatusDelta(string before, string after)
{
    static string[] Lines(string s) => s.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    var beforeSet = Lines(before).ToHashSet(StringComparer.Ordinal);
    var afterSet = Lines(after).ToHashSet(StringComparer.Ordinal);
    var added = Lines(after).Where(l => !beforeSet.Contains(l)).ToList();
    var gone = Lines(before).Where(l => !afterSet.Contains(l)).ToList();
    var parts = new List<string>();
    if (added.Count > 0)
    {
        parts.Add("新增/变更 " + string.Join("、", added.Take(5)) + (added.Count > 5 ? $" 等 {added.Count} 项" : ""));
    }
    if (gone.Count > 0)
    {
        parts.Add("消失/状态变化 " + string.Join("、", gone.Take(5)) + (gone.Count > 5 ? $" 等 {gone.Count} 项" : ""));
    }
    return parts.Count > 0 ? string.Join("；", parts) : "状态不一致";
}

static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(Path.GetFullPath(start));
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(dir.FullName, "src", "ClipVault.Win", "ClipVault.Win.csproj")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new InvalidOperationException("不在 ClipVault 仓库内（向上找不到 AGENTS.md 与 src/ClipVault.Win/ClipVault.Win.csproj）");
}

// --------------------------------------------------------------------------- types

sealed record Step(
    string Key,
    string Name,
    bool Reusable,
    string[] Dirs,
    string[] Files,
    string[] ExtraTokens,
    string[] Outputs,
    Func<(bool Ok, string Detail)> Run);

readonly record struct StampInfo(string FinishedAt, string Detail);
