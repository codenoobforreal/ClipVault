#!/usr/bin/env dotnet
// 删除已合并的特性工作树与分支，并清理 link-assets 留下的 runtime 符号链接：
//   dotnet run scripts/worktree-remove.cs -- <分支名> [--force]
//   - 只接受已合并进 main 的分支；主工作树（main）自身拒绝操作
//   - 工作树有未提交改动时默认拒绝，--force 才强制删除（仍要求分支已合并）
//   - 工作树清理与分支删除属于需操作者批准的清理动作；脚本只做这一条路径的机械化收尾
//
// 工作目录可在主工作树或任意 linked worktree 内（脚本会定位主工作树执行 git 命令）。

using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string? branch = null;
bool force = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            PrintUsage();
            return 0;
        case "--force":
            force = true;
            break;
        default:
            if (args[i].StartsWith('-') || branch is not null)
            {
                Console.Error.WriteLine($"[worktree-remove] 未知或多余参数：{args[i]}（--help 查看用法）");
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
if (!TryFindMainRoot(currentDir, out string mainRoot, out string error))
{
    Console.Error.WriteLine($"[worktree-remove] 无法读取 git worktree 列表：{error}");
    return 2;
}

if (!TryFindWorktree(mainRoot, branch, out string targetDir, out bool branchExists))
{
    if (!branchExists)
    {
        Console.Error.WriteLine($"[worktree-remove] 分支不存在：{branch}");
        return 1;
    }
    // 分支存在但没有工作树：直接按已合并规则删分支
    targetDir = "";
}

if (targetDir.Length > 0 && PathsEqual(targetDir, mainRoot))
{
    Console.Error.WriteLine("[worktree-remove] 拒绝操作主工作树（main）；本脚本只清理由 worktree-add.cs 创建的特性工作树");
    return 1;
}

if (branchExists && !IsMergedIntoMain(mainRoot, branch!))
{
    Console.Error.WriteLine($"[worktree-remove] 分支 {branch} 尚未合并进 main：拒绝删除（先在分支上过门禁并合并，再清理）");
    return 1;
}

if (targetDir.Length > 0)
{
    if (!force)
    {
        var status = Run("git", ["-C", targetDir, "status", "--porcelain"]);
        if (status.ExitCode != 0)
        {
            Console.Error.WriteLine($"[worktree-remove] git status 失败：{FirstLine(status.StdErr, status.StdOut)}");
            return 1;
        }
        if (status.StdOut.Trim().Length > 0)
        {
            Console.Error.WriteLine($"[worktree-remove] 工作树有未提交改动：{targetDir}");
            Console.Error.WriteLine("  先提交/合并，或确认丢弃后加 --force 重试（分支已合并是硬性前提）");
            return 1;
        }
    }

    // 先解除 link-assets 创建的目录符号链接：git worktree remove 会留下这些链接与空父目录
    foreach (string rel in new[] { "runtime/ffmpeg", "runtime/libmpv/win-x64" })
    {
        string linkPath = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
        if (IsDirectoryLink(linkPath))
        {
            try
            {
                Directory.Delete(linkPath, recursive: false);
                Console.WriteLine($"[worktree-remove] 解除链接 {rel}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[worktree-remove] 解除链接失败 {linkPath}：{ex.Message}");
                return 1;
            }
        }
    }

    var removeArgs = new List<string> { "-C", mainRoot, "worktree", "remove" };
    if (force) removeArgs.Add("--force");
    removeArgs.Add(targetDir);
    var remove = Run("git", removeArgs);
    if (remove.ExitCode != 0)
    {
        Console.Error.WriteLine($"[worktree-remove] git worktree remove 失败：{FirstLine(remove.StdErr, remove.StdOut)}");
        return remove.ExitCode;
    }
    Console.WriteLine($"[worktree-remove] 已移除工作树：{targetDir}");

    // git 删除后仍可能有剩余的空目录/被忽略产物目录：仅删除已从 worktree 列表摘除的该目录
    if (Directory.Exists(targetDir))
    {
        try
        {
            Directory.Delete(targetDir, recursive: true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[worktree-remove] 清理残留目录失败 {targetDir}：{ex.Message}");
            return 1;
        }
        Console.WriteLine($"[worktree-remove] 已清理残留目录：{targetDir}");
    }

    // 空父目录（.artifacts/worktrees 或旧版 ../clipvault-dev）顺带移除，不留空壳
    string? parent = Path.GetDirectoryName(targetDir);
    if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
    {
        try
        {
            Directory.Delete(parent, recursive: false);
            Console.WriteLine($"[worktree-remove] 已移除空父目录：{parent}");
        }
        catch
        {
            // 父目录非空或正被占用时保留
        }
    }
}

if (branchExists)
{
    var del = Run("git", ["-C", mainRoot, "branch", "-d", branch!]);
    if (del.ExitCode != 0)
    {
        Console.Error.WriteLine($"[worktree-remove] git branch -d 失败：{FirstLine(del.StdErr, del.StdOut)}");
        return del.ExitCode;
    }
    Console.WriteLine($"[worktree-remove] 已删除分支：{branch}");
}
Console.WriteLine("[worktree-remove] 完成");
return 0;

static void PrintUsage()
{
    Console.WriteLine("用法: dotnet run scripts/worktree-remove.cs -- <分支名> [--force]");
    Console.WriteLine("  删除已合并进 main 的特性工作树与分支，并清理 link-assets 的 runtime 符号链接");
    Console.WriteLine("  --force  工作树有未提交改动时强制移除（仍要求分支已合并进 main）");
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

static bool TryFindWorktree(string mainRoot, string branch, out string path, out bool branchExists)
{
    string? found = null;
    string branchRef = "refs/heads/" + branch;
    var list = Run("git", ["-C", mainRoot, "worktree", "list", "--porcelain"]);
    string? curPath = null;
    foreach (string raw in list.StdOut.Split('\n'))
    {
        string line = raw.Trim();
        if (line.StartsWith("worktree ", StringComparison.Ordinal))
        {
            curPath = Path.GetFullPath(line["worktree ".Length..]);
        }
        else if (line.StartsWith("branch ", StringComparison.Ordinal) && curPath is not null)
        {
            if (string.Equals(line["branch ".Length..].Trim(), branchRef, StringComparison.Ordinal))
            {
                found = curPath;
                break;
            }
        }
    }
    var exists = Run("git", ["-C", mainRoot, "show-ref", "--verify", "--quiet", branchRef]);
    branchExists = exists.ExitCode == 0;
    path = found ?? "";
    return found is not null;
}

static bool IsMergedIntoMain(string mainRoot, string branch)
{
    var merged = Run("git", ["-C", mainRoot, "branch", "--merged", "main", "--format=%(refname:short)"]);
    if (merged.ExitCode != 0) return false;
    return merged.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Any(l => string.Equals(l.Trim(), branch, StringComparison.Ordinal));
}

static bool IsDirectoryLink(string path)
{
    try
    {
        if (!Directory.Exists(path)) return false;
        var attrs = File.GetAttributes(path);
        return (attrs & FileAttributes.ReparsePoint) != 0;
    }
    catch
    {
        return false;
    }
}

static bool PathsEqual(string a, string b) =>
    string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
        Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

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
