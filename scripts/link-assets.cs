#!/usr/bin/env dotnet
// 把主工作树里被 .gitignore 忽略的本地资产挂到当前工作树，避免每个 worktree 重复复制：
//   runtime/ffmpeg/          → 目录 junction
//   runtime/libmpv/win-x64/  → 目录 junction
//   testdata/*.mp4           → 硬链接（同卷免管理员；失败时回退复制）
//
// 用法（当前工作树或任意目录）：
//   dotnet run scripts/link-assets.cs
//   dotnet run scripts/link-assets.cs -- --worktree <工作树目录> [--source <主工作树目录>] [--force]
//
// 默认源工作树取 `git worktree list --porcelain` 的第一项（主工作树）。已有正确链接跳过；
// 目标处是普通目录/文件时默认不覆盖（--force 只替换已存在的链接/硬链接目标）。

using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string? worktreeOpt = null;
string? sourceOpt = null;
bool force = false;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            PrintUsage();
            return 0;
        case "--worktree":
            if (i + 1 >= args.Length) { Console.Error.WriteLine("[link-assets] --worktree 缺少目录"); return 2; }
            worktreeOpt = args[++i];
            break;
        case "--source":
            if (i + 1 >= args.Length) { Console.Error.WriteLine("[link-assets] --source 缺少目录"); return 2; }
            sourceOpt = args[++i];
            break;
        case "--force":
            force = true;
            break;
        default:
            Console.Error.WriteLine($"[link-assets] 未知参数：{args[i]}（--help 查看用法）");
            return 2;
    }
}

string targetRoot;
try
{
    targetRoot = FindRepoRoot(worktreeOpt ?? Environment.CurrentDirectory);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[link-assets] 错误：{ex.Message}");
    return 2;
}

if (!TryFindMainWorktree(targetRoot, out string mainRoot, out string gitError))
{
    Console.Error.WriteLine($"[link-assets] 无法读取 git worktree 列表：{gitError}");
    return 2;
}

string sourceRoot = sourceOpt is not null
    ? Path.GetFullPath(sourceOpt)
    : mainRoot;

if (SamePath(sourceRoot, targetRoot))
{
    Console.WriteLine("[link-assets] 当前就是主工作树（或 --source 与目标相同），无需链接");
    return 0;
}
if (!Directory.Exists(sourceRoot))
{
    Console.Error.WriteLine($"[link-assets] 源工作树不存在：{sourceRoot}");
    return 2;
}

Console.WriteLine($"[link-assets] 目标：{targetRoot}");
Console.WriteLine($"[link-assets] 源：  {sourceRoot}");

int errors = 0;
int linked = 0;
int skipped = 0;
int warnings = 0;

(string Rel, string Kind, string Probe)[] assets =
[
    ("runtime/ffmpeg", "junction", "ffmpeg.exe"),
    ("runtime/libmpv/win-x64", "junction", "libmpv-2.dll"),
];
foreach (var (rel, kind, probe) in assets)
{
    string src = Path.Combine(sourceRoot, rel);
    string dst = Path.Combine(targetRoot, rel);
    if (!Directory.Exists(src))
    {
        Console.WriteLine($"[link-assets] WARN 源缺少 {rel}：{src}（跳过；先运行 dotnet run scripts/fetch-runtime.cs）");
        warnings++;
        continue;
    }
    bool dstIsLink = IsReparsePoint(dst);
    if (dstIsLink || Directory.Exists(dst))
    {
        if (dstIsLink)
        {
            if (File.Exists(Path.Combine(dst, probe)))
            {
                if (force)
                {
                    if (!TryDeleteLink(dst, rel, ref errors)) continue;
                }
                else
                {
                    Console.WriteLine($"[link-assets] 跳过已存在的链接：{rel}");
                    skipped++;
                    continue;
                }
            }
            else
            {
                if (!TryDeleteLink(dst, rel, ref errors)) continue;
                if (CopyAsset(src, dst, rel, ref errors)) linked++;
                continue;
            }
        }
        else
        {
            Console.WriteLine($"[link-assets] WARN 目标已是普通目录，未覆盖：{rel}（确认后手动删除再重跑）");
            skipped++;
            continue;
        }
    }
    try
    {
        string? parent = Path.GetDirectoryName(dst);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        var res = RunCmd($"mklink /J \"{dst}\" \"{src}\"");
        if (res.ExitCode != 0)
        {
            Console.Error.WriteLine($"[link-assets] ERROR 创建目录 junction 失败：{rel}：{FirstLine(res.StdErr, res.StdOut)}");
            errors++;
            continue;
        }
        if (!File.Exists(Path.Combine(dst, probe)))
        {
            if (!TryDeleteLink(dst, rel, ref errors)) continue;
            if (CopyAsset(src, dst, rel, ref errors)) linked++;
            continue;
        }
        Console.WriteLine($"[link-assets] LINK {kind} {rel} → {src}");
        linked++;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[link-assets] ERROR 创建链接失败 {rel}：{ex.Message}");
        errors++;
    }
}

string srcTestdata = Path.Combine(sourceRoot, "testdata");
if (!Directory.Exists(srcTestdata))
{
    Console.WriteLine("[link-assets] WARN 源缺少 testdata 目录（跳过 *.mp4；先运行 dotnet run scripts/make-testdata.cs）");
    warnings++;
}
else
{
    foreach (string src in Directory.EnumerateFiles(srcTestdata, "*.mp4").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
    {
        string fileName = Path.GetFileName(src);
        string dst = Path.Combine(targetRoot, "testdata", fileName);
        if (File.Exists(dst))
        {
            if (force)
            {
                try { File.Delete(dst); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[link-assets] ERROR 无法移除旧文件 {dst}：{ex.Message}");
                    errors++;
                    continue;
                }
            }
            else
            {
                Console.WriteLine($"[link-assets] 跳过已存在的测试片：{fileName}");
                skipped++;
                continue;
            }
        }
        try
        {
            Directory.CreateDirectory(Path.Combine(targetRoot, "testdata"));
            var res = RunCmd($"mklink /H \"{dst}\" \"{src}\"");
            if (res.ExitCode == 0)
            {
                Console.WriteLine($"[link-assets] LINK hardlink testdata/{fileName} → {src}");
            }
            else
            {
                File.Copy(src, dst, overwrite: false);
                Console.WriteLine($"[link-assets] COPY testdata/{fileName}（跨卷或硬链接不可用，已回退复制）");
            }
            linked++;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[link-assets] ERROR 链接测试片失败 {fileName}：{ex.Message}");
            errors++;
        }
    }
}

Console.WriteLine($"[link-assets] 完成：新建 {linked}，跳过 {skipped}，警告 {warnings}，错误 {errors}");
return errors == 0 ? 0 : 1;

static void PrintUsage()
{
    Console.WriteLine("用法: dotnet run scripts/link-assets.cs -- [--worktree <目录>] [--source <主工作树目录>] [--force]");
    Console.WriteLine("  --worktree  目标工作树根目录（默认从当前目录向上查找仓库根）");
    Console.WriteLine("  --source    源工作树根目录（默认 git worktree list 的第一项，即主工作树）");
    Console.WriteLine("  --force     替换目标处已存在的链接/硬链接文件");
}

static string FindRepoRoot(string start)
{
    string dir = Path.GetFullPath(start);
    if (File.Exists(dir)) dir = Path.GetDirectoryName(dir)!;
    for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
    {
        if (File.Exists(Path.Combine(d.FullName, "AGENTS.md")) &&
            File.Exists(Path.Combine(d.FullName, "src", "ClipVault.Win", "ClipVault.Win.csproj")))
        {
            return d.FullName;
        }
    }
    throw new InvalidOperationException("未找到 ClipVault 仓库根目录（需要 AGENTS.md 与 src/ClipVault.Win/ClipVault.Win.csproj）");
}

static bool TryFindMainWorktree(string targetRoot, out string mainRoot, out string error)
{
    var res = Run("git", ["-C", targetRoot, "worktree", "list", "--porcelain"]);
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
    mainRoot = list.FirstOrDefault(p => !SamePath(p, targetRoot)) ?? list[0];
    error = "";
    return true;
}

static bool IsReparsePoint(string path)
{
    try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
    catch { return false; }
}

static bool TryDeleteLink(string dst, string rel, ref int errors)
{
    try
    {
        Directory.Delete(dst, recursive: false);
        return true;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[link-assets] ERROR 无法移除旧链接 {dst}（{rel}）：{ex.Message}");
        errors++;
        return false;
    }
}

static bool CopyAsset(string src, string dst, string rel, ref int errors)
{
    try
    {
        CopyDirectory(src, dst);
        Console.WriteLine($"[link-assets] COPY {rel}（junction 不可达，已回退复制）");
        return true;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[link-assets] ERROR 复制失败 {rel}：{ex.Message}");
        errors++;
        return false;
    }
}

static void CopyDirectory(string src, string dst)
{
    Directory.CreateDirectory(dst);
    foreach (string file in Directory.EnumerateFiles(src))
    {
        File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), overwrite: true);
    }
    foreach (string dir in Directory.EnumerateDirectories(src))
    {
        CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)));
    }
}

static bool SamePath(string a, string b)
    => string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
        Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
        StringComparison.OrdinalIgnoreCase);

static string FirstLine(string a, string b)
{
    string text = string.IsNullOrWhiteSpace(a) ? b : a;
    int nl = text.IndexOf('\n');
    return (nl >= 0 ? text[..nl] : text).Trim();
}

static (int ExitCode, string StdOut, string StdErr) RunCmd(string commandLine)
{
    var psi = new ProcessStartInfo("cmd.exe")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
        Arguments = "/d /c " + commandLine,
    };
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 cmd.exe");
    var outTask = proc.StandardOutput.ReadToEndAsync();
    var errTask = proc.StandardError.ReadToEndAsync();
    proc.WaitForExit();
    return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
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
