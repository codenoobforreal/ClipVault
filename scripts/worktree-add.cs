#!/usr/bin/env dotnet
// 创建或检出特性工作树并自动链接主工作树的本地资产（runtime、testdata）：
//   dotnet run scripts/worktree-add.cs -- <分支名> [--base <起点ref>] [--path <目录>] [--no-link]
//   分支已存在时直接检出该分支并链接资产；不存在时从 --base（默认 HEAD）新建再链接。
//
// 默认目录：主工作树内的 .artifacts/worktrees/<分支名（/ 替换为 -）>（git 忽略、沙箱可写）。

using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string? branch = null;
string? baseRef = null;
string? pathOpt = null;
bool noLink = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            PrintUsage();
            return 0;
        case "--base":
            if (i + 1 >= args.Length) { Console.Error.WriteLine("[worktree-add] --base 缺少起点 ref"); return 2; }
            baseRef = args[++i];
            break;
        case "--path":
            if (i + 1 >= args.Length) { Console.Error.WriteLine("[worktree-add] --path 缺少目录"); return 2; }
            pathOpt = args[++i];
            break;
        case "--no-link":
            noLink = true;
            break;
        default:
            if (args[i].StartsWith('-') || branch is not null)
            {
                Console.Error.WriteLine($"[worktree-add] 未知或多余参数：{args[i]}（--help 查看用法）");
                return 2;
            }
            branch = args[i];
            break;
    }
}

if (string.IsNullOrWhiteSpace(branch))
{
    PrintUsage();
    return 2;
}

string currentDir = Environment.CurrentDirectory;
if (!TryFindMainRoot(currentDir, out string mainRoot, out string gitError))
{
    Console.Error.WriteLine($"[worktree-add] 无法读取 git worktree 列表：{gitError}");
    return 2;
}

string safeBranch = branch.Replace('/', '-').Replace('\\', '-');
string targetDir = pathOpt is not null
    ? Path.GetFullPath(Path.Combine(currentDir, pathOpt))
    : Path.GetFullPath(Path.Combine(mainRoot, ".artifacts", "worktrees", safeBranch));
if (Directory.Exists(targetDir) || File.Exists(targetDir))
{
    Console.Error.WriteLine($"[worktree-add] 目标目录已存在：{targetDir}");
    return 2;
}

bool branchExists = Run("git", ["-C", mainRoot, "show-ref", "--verify", "--quiet", $"refs/heads/{branch}"]).ExitCode == 0;
if (branchExists && !string.IsNullOrWhiteSpace(baseRef))
{
    Console.Error.WriteLine($"[worktree-add] --base 只用于新建分支，分支 {branch} 已存在");
    return 2;
}
var addArgs = new List<string> { "-C", mainRoot, "worktree", "add" };
if (branchExists)
{
    addArgs.Add(targetDir);
    addArgs.Add(branch);
}
else
{
    addArgs.Add("-b");
    addArgs.Add(branch);
    addArgs.Add(targetDir);
    if (!string.IsNullOrWhiteSpace(baseRef)) addArgs.Add(baseRef);
}
var add = Run("git", addArgs);
if (add.StdOut.Length > 0) Console.Write(add.StdOut);
if (add.StdErr.Length > 0) Console.Error.Write(add.StdErr);
if (add.ExitCode != 0)
{
    Console.Error.WriteLine($"[worktree-add] git worktree add 失败（退出码 {add.ExitCode}）");
    return add.ExitCode == 0 ? 1 : add.ExitCode;
}

if (!noLink)
{
    string linkScript = Path.Combine(mainRoot, "scripts", "link-assets.cs");
    if (!File.Exists(linkScript))
    {
        string? currentRoot = FindRepoRoot(currentDir);
        if (currentRoot != null)
        {
            string localScript = Path.Combine(currentRoot, "scripts", "link-assets.cs");
            if (File.Exists(localScript)) linkScript = localScript;
        }
    }
    if (!File.Exists(linkScript))
    {
        Console.Error.WriteLine($"[worktree-add] 缺少 scripts/link-assets.cs：{linkScript}");
        return 1;
    }
    Console.WriteLine($"[worktree-add] 链接本地资产（源：{mainRoot}）…");
    var link = Run("dotnet", ["run", linkScript, "--", "--worktree", targetDir, "--source", mainRoot]);
    if (link.StdOut.Length > 0) Console.Write(link.StdOut);
    if (link.StdErr.Length > 0) Console.Error.Write(link.StdErr);
    if (link.ExitCode != 0)
    {
        Console.Error.WriteLine($"[worktree-add] 资产链接失败（退出码 {link.ExitCode}）；可手动运行 link-assets.cs 后重试");
        return link.ExitCode == 0 ? 1 : link.ExitCode;
    }
}

// 预建 .artifacts，门禁日志重定向等直接可用；各工作树证据独立，长期证据归档到主工作树。
Directory.CreateDirectory(Path.Combine(targetDir, ".artifacts"));
Console.WriteLine($"[worktree-add] 已创建工作树：{targetDir}（分支 {branch}，{(branchExists ? "检出已有分支" : "新建分支")}）");
Console.WriteLine($"[worktree-add] 下一步：cd \"{targetDir}\" && dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug");
return 0;

static void PrintUsage()
{
    Console.WriteLine("用法: dotnet run scripts/worktree-add.cs -- <分支名> [--base <起点ref>] [--path <目录>] [--no-link]");
    Console.WriteLine("  分支已存在时检出该分支；不存在时从 --base（默认当前 HEAD）新建");
    Console.WriteLine("  --base     新建分支的起点 ref（不能与已存在分支同用）");
    Console.WriteLine("  --path     工作树目录（默认主工作树内 .artifacts/worktrees/<分支名>，/ 替换为 -，git 忽略且在沙箱可写范围内）");
    Console.WriteLine("  --no-link  只建工作树，不链接 runtime/testdata 资产");
}

static string? FindRepoRoot(string start)
{
    string dir = Path.GetFullPath(start);
    for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
    {
        if (File.Exists(Path.Combine(d.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(d.FullName, "src", "ClipVault.Win", "ClipVault.Win.csproj")))
        {
            return d.FullName;
        }
    }
    return null;
}

static bool TryFindMainRoot(string currentDir, out string mainRoot, out string error)
{
    var res = Run("git", ["-C", currentDir, "worktree", "list", "--porcelain"]);
    if (res.ExitCode != 0)
    {
        mainRoot = "";
        error = FirstLine(res.StdErr, res.StdOut);
        return false;
    }
    var list = new List<string>();
    foreach (string raw in res.StdOut.Split('\n'))
    {
        string line = raw.Trim();
        if (line.StartsWith("worktree ", StringComparison.Ordinal))
            list.Add(Path.GetFullPath(line["worktree ".Length..]));
    }
    if (list.Count == 0)
    {
        mainRoot = "";
        error = "git worktree list 未返回工作树";
        return false;
    }
    mainRoot = list[0];
    error = "";
    return true;
}

static string FirstLine(string a, string b)
{
    string text = string.IsNullOrWhiteSpace(a) ? b : a;
    int nl = text.IndexOf('\n');
    return (nl >= 0 ? text[..nl] : text).Trim();
}

static (int ExitCode, string StdOut, string StdErr) Run(string exe, IReadOnlyList<string> arguments)
{
    var psi = new ProcessStartInfo(exe)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (string a in arguments) psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"无法启动 {exe}");
    var outTask = proc.StandardOutput.ReadToEndAsync();
    var errTask = proc.StandardError.ReadToEndAsync();
    proc.WaitForExit();
    return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
}
