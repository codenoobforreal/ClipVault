#!/usr/bin/env dotnet
// 创建特性工作树并自动链接主工作树的本地资产（runtime、testdata）：
//   git worktree add ../clipvault-dev/<分支名> -b <分支名>
//   link-assets.cs 挂 runtime/ffmpeg、runtime/libmpv/win-x64 与 testdata/*.mp4
//
// 用法（主工作树根目录）：
//   dotnet run scripts/worktree-add.cs -- <分支名> [--base <起点ref>] [--path <目录>] [--no-link]
//
// 默认目录：主工作树同级 ../clipvault-dev/<分支名（/ 替换为 -）>。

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
    : Path.GetFullPath(Path.Combine(mainRoot, "..", "clipvault-dev", safeBranch));
if (Directory.Exists(targetDir) || File.Exists(targetDir))
{
    Console.Error.WriteLine($"[worktree-add] 目标目录已存在：{targetDir}");
    return 2;
}

var addArgs = new List<string> { "-C", mainRoot, "worktree", "add", "-b", branch, targetDir };
if (!string.IsNullOrWhiteSpace(baseRef)) addArgs.Add(baseRef);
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

Console.WriteLine($"[worktree-add] 已创建工作树：{targetDir}（分支 {branch}）");
Console.WriteLine($"[worktree-add] 下一步：cd \"{targetDir}\" && dotnet test tests/ClipVault.Tests/ClipVault.Tests.csproj -c Debug");
return 0;

static void PrintUsage()
{
    Console.WriteLine("用法: dotnet run scripts/worktree-add.cs -- <分支名> [--base <起点ref>] [--path <目录>] [--no-link]");
    Console.WriteLine("  --base     创建分支的起点 ref（默认当前 HEAD）");
    Console.WriteLine("  --path     工作树目录（默认 ../clipvault-dev/<分支名>，/ 替换为 -）");
    Console.WriteLine("  --no-link  只建工作树，不链接 runtime/testdata 资产");
}

static string? FindRepoRoot(string start)
{
    string dir = Path.GetFullPath(start);
    for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
    {
        if (File.Exists(Path.Combine(d.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(d.FullName, "src", "ClipVault", "ClipVault.csproj")))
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
