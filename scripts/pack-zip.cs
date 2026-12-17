#!/usr/bin/env dotnet
// ClipVault 用户视角发布包：在 dist/ 下维护唯一一个带版本号的 zip。
//
// 版本标识取「最新 tag + HEAD 短码」（如 v0.1.2-g1a698cc，脏工作树再加 -dirty）：
//   - 以 git tag 为准，因为 csproj 的 <Version> 在历史 tag 中未随版本更新，不可信；
//   - 取最新 tag 用 `git tag --sort=-v:refname` 而非 `git describe`，因为历史改写后旧 tag
//     可能不在 HEAD 祖先链上，describe 会退化成裸 hash，反馈时读不出版本；
//   - 带 commit 短码，反馈问题时可精确定位到代码；
//   - dirty 让未提交改动也触发重打包，避免用户拿到的 zip 与当前源码不符。
// 仅当版本标识变化（或旧 zip 损坏）时才重新 publish + 压缩；否则秒级跳过。
//
// 产物：dist/ClipVault-<版本>.zip（zip 内顶层为 ClipVault/，解压即用）。
// 每次成功打包后清理其他 ClipVault-v*.zip，只保留最新一个。
//
// 用法（仓库根目录）：
//   dotnet run scripts/pack-zip.cs

using System.Diagnostics;
using System.IO.Compression;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string root = FindRepoRoot(Environment.CurrentDirectory);
string distDir = Path.Combine(root, "dist");
string outDir = Path.Combine(distDir, "ClipVault");

string version = Describe(root);
if (version.Length == 0)
{
    throw new InvalidOperationException("[pack-zip] 错误：git describe 失败，无法确定版本号");
}
string zipName = $"ClipVault-{version}.zip";
string zipPath = Path.Combine(distDir, zipName);

Console.WriteLine($"[pack-zip] version: {version}");
Console.WriteLine($"[pack-zip] target: {zipPath}");

if (File.Exists(zipPath) && IsUsableZip(zipPath))
{
    int skippedRemoved = KeepOnlyLatest(distDir, zipName);
    Console.WriteLine("[pack-zip] 已是最新版本，跳过构建与压缩。");
    Console.WriteLine($"[pack-zip] 用户包：{zipPath}");
    if (skippedRemoved > 0)
    {
        Console.WriteLine($"[pack-zip] 已清理 {skippedRemoved} 个旧版本包");
    }
    return 0;
}

Console.WriteLine("[pack-zip] 版本变动或旧包失效，重新构建绿色目录…");
int packExit = RunStreamed("dotnet", root, ["run", "scripts/pack.cs"]);
if (packExit != 0)
{
    throw new InvalidOperationException($"[pack-zip] pack.cs 失败（exit {packExit}）");
}

// 打包前的最小校验：缺关键文件就不生成 zip，避免产出不可用的发布包
string[] required =
[
    "ClipVault.exe", "config.json", "runtime/VERSIONS.txt",
    "runtime/ffmpeg/ffmpeg.exe", "runtime/ffmpeg/ffprobe.exe",
    "runtime/libmpv/win-x64/libmpv-2.dll",
];
foreach (var rel in required)
{
    if (!File.Exists(Path.Combine(outDir, rel)))
    {
        throw new InvalidOperationException($"[pack-zip] 错误：绿色目录缺少 {rel}");
    }
}

Directory.CreateDirectory(distDir);
if (File.Exists(zipPath))
{
    File.Delete(zipPath);
}

Console.WriteLine("[pack-zip] 压缩中…");
var sw = Stopwatch.StartNew();
ZipFile.CreateFromDirectory(outDir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: true);
sw.Stop();

if (!IsUsableZip(zipPath))
{
    throw new InvalidOperationException("[pack-zip] 错误：生成的 zip 校验失败");
}

int removed = KeepOnlyLatest(distDir, zipName);

long bytes = new FileInfo(zipPath).Length;
Console.WriteLine("[pack-zip] done.");
Console.WriteLine($"[pack-zip] version: {version}");
Console.WriteLine($"[pack-zip] zip: {zipPath} ({bytes / 1024.0 / 1024.0:0.0} MB, {sw.Elapsed.TotalSeconds:0.0}s)");
if (removed > 0)
{
    Console.WriteLine($"[pack-zip] 已清理 {removed} 个旧版本包");
}
return 0;

// 只保留最新版本包，返回清理掉的个数
static int KeepOnlyLatest(string distDir, string keepName)
{
    int removed = 0;
    foreach (var old in Directory.EnumerateFiles(distDir, "ClipVault-*.zip"))
    {
        if (Path.GetFileName(old) == keepName)
        {
            continue;
        }
        File.Delete(old);
        removed++;
    }
    return removed;
}

static string Describe(string workdir)
{
    // 最新 tag（按版本号排序，不要求在 HEAD 祖先链上——历史改写后旧 tag 可能已分叉）
    string latestTag = RunGit(workdir, ["tag", "--list", "v*", "--sort=-v:refname"])
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
    // HEAD 短码；tag 与短码之间用 -g 分隔，便于阅读（如 v0.1.2-g1a698cc）
    string shortHash = RunGit(workdir, ["rev-parse", "--short", "HEAD"]).Trim();
    bool dirty = RunGit(workdir, ["status", "--porcelain", "--untracked-files=no"]).Trim().Length > 0;

    string tagPart = latestTag.Length > 0 ? latestTag : "v0.0.0";
    string hashPart = shortHash.Length > 0 ? $"-g{shortHash}" : "";
    string dirtyPart = dirty ? "-dirty" : "";
    return tagPart + hashPart + dirtyPart;
}

static string RunGit(string workdir, string[] processArgs)
{
    try
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workdir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in processArgs)
        {
            psi.ArgumentList.Add(a);
        }
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return "";
        }
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return proc.ExitCode == 0 ? stdout : "";
    }
    catch (Exception)
    {
        return "";
    }
}

static bool IsUsableZip(string path)
{
    try
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry("ClipVault/ClipVault.exe") is not null &&
               zip.GetEntry("ClipVault/runtime/VERSIONS.txt") is not null;
    }
    catch (Exception)
    {
        return false;
    }
}

static int RunStreamed(string exe, string workdir, string[] processArgs)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = workdir,
        UseShellExecute = false,
    };
    foreach (var a in processArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {exe}");
    proc.WaitForExit();
    return proc.ExitCode;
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
