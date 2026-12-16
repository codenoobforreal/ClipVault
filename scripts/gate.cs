#!/usr/bin/env dotnet
// ClipVault 静态门禁：把 Rust 的 cargo check / clippy / cargo fmt --check 三件套
// 收敛成一条命令。只依赖 .NET SDK。
//
//   dotnet run scripts/gate.cs -- --fast   规则检查 + 严格构建 + 格式校验（每次改动后跑）
//   dotnet run scripts/gate.cs -- --full   再叠加裁剪分析 + 依赖漏洞审计 + 锁文件检查（提交/打包前跑）
//
// 严格档来源：src/ClipVault/ClipVault.csproj 的 AnalysisMode=Recommended +
// TreatWarningsAsErrors=true，所以「构建」这一步本身等价于 clippy 以错误级别生效；
// 依赖漏洞由 NuGetAudit（NuGetAuditMode=all）在还原/构建期报出，同样升级为错误。
// 本脚本只做编排与汇总，不改任何文件。

using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string root = FindRepoRoot(Environment.CurrentDirectory);
string csproj = Path.Combine(root, "src", "ClipVault", "ClipVault.csproj");
string lockFile = Path.Combine(root, "src", "ClipVault", "packages.lock.json");

bool full = false;
foreach (var arg in args)
{
    switch (arg)
    {
        case "-h" or "--help":
            Console.WriteLine("用法: dotnet run scripts/gate.cs -- [--fast|--full]（默认 --fast）");
            Console.WriteLine("  --fast  规则检查 + 严格构建 + 格式校验");
            Console.WriteLine("  --full  再叠加裁剪分析、依赖漏洞审计与锁文件检查");
            return 0;
        case "--full":
            full = true;
            break;
        case "--fast":
            full = false;
            break;
        default:
            Console.Error.WriteLine($"[gate] 错误：未知参数 {arg}（--help 查看用法）");
            return 2;
    }
}

var steps = new List<(string Name, Func<(bool Ok, string Detail)> Run)>
{
    ("规则", () => RunStep("dotnet", root, ["run", Path.Combine(root, "scripts", "check-repeated-mistakes.cs")])),
    ("构建", () => RunStep("dotnet", root, ["build", csproj, "-c", "Debug", "-v", "minimal"])),
    // 格式放进 fast 档：格式问题在改动当场暴露，比拖到提交时便宜（约 11 s）。
    ("格式", () => RunStep("dotnet", root,
        ["format", csproj, "--verify-no-changes", "--no-restore", "--verbosity", "minimal"])),
};
if (full)
{
    // 打包用 PublishTrimmed=true；构建期开裁剪分析，让 IL2xxx 在 gate 阶段就以错误暴露，
    // 而不是等到 pack 才发现（Avalonia + 裁剪对反射路径最敏感）。
    steps.Add(("裁剪分析", () => RunStep("dotnet", root,
        ["build", csproj, "-c", "Debug", "-p:EnableTrimAnalyzer=true", "-v", "minimal"])));
    steps.Add(("依赖审计", AuditDependencies));
    steps.Add(("锁文件", LockFileStep));
}

Console.WriteLine($"[gate] {root}");
Console.WriteLine($"[gate] 档位: {(full ? "full（规则 + 构建 + 格式 + 裁剪分析 + 审计 + 锁文件）" : "fast（规则 + 构建 + 格式）")}");

var watch = Stopwatch.StartNew();
bool allOk = true;
int index = 0;
foreach (var (name, run) in steps)
{
    index++;
    Console.WriteLine();
    Console.WriteLine($"[gate] ({index}/{steps.Count}) {name}");
    var stepWatch = Stopwatch.StartNew();
    bool ok;
    string detail;
    try
    {
        (ok, detail) = run();
    }
    catch (Exception ex)
    {
        (ok, detail) = (false, ex.Message);
    }
    stepWatch.Stop();
    allOk &= ok;
    Console.WriteLine($"[gate] ({index}/{steps.Count}) {name}: {(ok ? "PASS" : "FAIL")} ({stepWatch.Elapsed.TotalSeconds:0.0}s)"
                      + (detail.Length > 0 ? $" — {detail}" : ""));
}
watch.Stop();

Console.WriteLine();
Console.WriteLine($"[gate] {(allOk ? "PASS" : "FAIL")} wall={watch.Elapsed.TotalSeconds:0.0}s");
if (!allOk)
{
    Console.WriteLine("[gate] 修正上面的 FAIL 步骤后重跑；规则失败时按错误信息里的文件/行号与改法处理。");
}
return allOk ? 0 : 1;

// --------------------------------------------------------------------------- steps

(bool Ok, string Detail) RunStep(string exe, string workdir, string[] stepArgs)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workdir,
        UseShellExecute = false,
    };
    foreach (var a in stepArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
    proc.WaitForExit();
    return (proc.ExitCode == 0, proc.ExitCode == 0 ? "" : $"exit {proc.ExitCode}");
}

(bool Ok, string Detail) AuditDependencies()
{
    // 真正的门禁在构建期（NuGetAuditMode=all + TreatWarningsAsErrors），这里只把清单打给人看；
    // 输出语言随系统变化，所以不解析文本、不据此判失败，失败仍由构建步骤兜底。
    string output = RunCapture("dotnet", root,
        ["list", csproj, "package", "--vulnerable", "--include-transitive", "--no-restore"]);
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

(bool Ok, string Detail) LockFileStep()
{
    if (!File.Exists(lockFile))
    {
        return (false, $"缺少 {Path.GetRelativePath(root, lockFile)}；运行 dotnet restore src/ClipVault/ClipVault.csproj 生成并入库");
    }
    var info = new FileInfo(lockFile);
    return (true, $"{Path.GetRelativePath(root, lockFile)}（{info.Length / 1024} KB）");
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

static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(Path.GetFullPath(start));
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(dir.FullName, "src", "ClipVault", "ClipVault.csproj")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new InvalidOperationException("不在 ClipVault 仓库内（向上找不到 AGENTS.md 与 src/ClipVault/ClipVault.csproj）");
}
