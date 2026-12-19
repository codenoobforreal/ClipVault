#!/usr/bin/env dotnet
// ClipVault 用户视角发布包：在 dist/ 下维护唯一一个带版本号的 zip。
//
// 版本标识 = 当前 HEAD 上的 tag（如 v0.1.3），反馈时直接报 tag 即可对上发布历史：
//   - 以 git tag 为准，因为 csproj 的 <Version> 在历史 tag 中未随版本更新，不可信；
//   - 只认 HEAD 指向的 tag（git tag --points-at HEAD），不带 commit 短码或 -dirty，
//     让 zip 名严格等于发布 tag；
//   - HEAD 没打 tag 时直接报错，要求先按发布流程打 tag 再打包——版本变动由发布动作
//     决定，不由脚本自动推断。
// 仅当对应 zip 不存在或失效时才重新 publish + 压缩；否则秒级跳过。
//
// 产物：dist/ClipVault-<tag>.zip（zip 内顶层为 ClipVault/，解压即用）。
// 每次成功打包后清理其他 ClipVault-*.zip，只保留最新一个。
//
// 用法（仓库根目录，须先打 tag）：
//   git tag -a vX.Y.Z -m "vX.Y.Z"
//   dotnet run scripts/pack-zip.cs [-- --verify]
//   --verify 在打包完成后对 dist 产物跑 doctor 与全部 --selftest* 场景（使用隔离根目录）。
//   dotnet run scripts/pack-zip.cs -- --check-note <file>
//   --check-note 只校验指定发布说明文本（占位符与易变指标）不打包；通过返回 0，失败返回 1。
//
// 发布说明只引用稳定的门禁阶段与检查计数；wall/ready/内存/耗时等随重跑漂移的数值
// 留在 .artifacts/gate-full-*.log 证据里，打包与 --check-note 都会拒绝这类易变指标。

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

bool verify = false;
string? checkNotePath = null;
for (int i = 0; i < args.Length; i++)
{
    string arg = args[i];
    if (arg.StartsWith("--check-note=", StringComparison.Ordinal))
    {
        checkNotePath = arg["--check-note=".Length..];
        if (checkNotePath.Length == 0)
        {
            Console.Error.WriteLine("[pack-zip] 错误：--check-note 缺少文件路径（--help 查看用法）");
            return 2;
        }
        continue;
    }
    switch (arg)
    {
        case "-h" or "--help":
            PrintUsage();
            return 0;
        case "--verify":
            verify = true;
            break;
        case "--check-note":
            if (i + 1 >= args.Length)
            {
                Console.Error.WriteLine("[pack-zip] 错误：--check-note 缺少文件路径（--help 查看用法）");
                return 2;
            }
            checkNotePath = args[++i];
            break;
        default:
            Console.Error.WriteLine($"[pack-zip] 错误：未知参数 {arg}（--help 查看用法）");
            return 2;
    }
}

if (checkNotePath is not null)
{
    if (!File.Exists(checkNotePath))
    {
        Console.Error.WriteLine($"[pack-zip] 错误：找不到发布说明文件 {checkNotePath}");
        return 1;
    }
    string? noteError = ValidateReleaseNote(checkNotePath, File.ReadAllText(checkNotePath));
    if (noteError is not null)
    {
        Console.Error.WriteLine(noteError);
        return 1;
    }
    Console.WriteLine($"[pack-zip] PASS: 发布说明 {checkNotePath} 校验通过（无占位符与易变指标）");
    return 0;
}

string root = FindRepoRoot(Environment.CurrentDirectory);
string distDir = Path.Combine(root, "dist");
string outDir = Path.Combine(distDir, "ClipVault");

string version = Describe(root);
if (version.Length == 0)
{
    throw new InvalidOperationException("[pack-zip] 错误：当前 HEAD 没有版本 tag，请先按发布流程打 tag（git tag -a vX.Y.Z -m \"vX.Y.Z\"）再打包");
}
string zipName = $"ClipVault-{version}.zip";
string zipPath = Path.Combine(distDir, zipName);

// 发布说明必须存在且不能残留占位符或易变指标：tag 与发布说明在发布点必须闭合，不能事后 amend 重打标签
string releaseNote = Path.Combine(root, "docs", "releases", version + ".md");
if (!File.Exists(releaseNote))
{
    throw new InvalidOperationException(
        $"[pack-zip] 错误：缺少发布说明 docs/releases/{version}.md；先按发布流程写发布说明并提交，再打 tag 打包");
}
string? releaseNoteError = ValidateReleaseNote($"docs/releases/{version}.md", File.ReadAllText(releaseNote));
if (releaseNoteError is not null)
{
    throw new InvalidOperationException(releaseNoteError);
}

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
    return Finish(verify, root, version);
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
    "ClipVault.exe", "ClipVault.pri", "e_sqlite3.dll", "config.json", "runtime/VERSIONS.txt",
    "runtime/ffmpeg/ffmpeg.exe", "runtime/ffmpeg/ffprobe.exe",
    "runtime/libmpv/win-x64/libmpv-2.dll",
    "THIRD-PARTY-NOTICES.txt", "licenses/GPL-3.0.txt", "licenses/LGPL-2.1.txt",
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
return Finish(verify, root, version);

static int Finish(bool verify, string root, string version)
{
    if (!verify)
    {
        Console.WriteLine("[pack-zip] 发布后验证建议：dotnet run scripts/pack-zip.cs -- --verify");
        return 0;
    }
    return RunDistVerification(root, version);
}

static int RunDistVerification(string root, string version)
{
    string helper = Path.Combine(root, ".agents", "skills", "verify-clipvault", "scripts", "control_clipvault.cs");
    string video = Path.Combine(root, "testdata", "clip_4k_h264.mp4");
    if (!File.Exists(helper))
    {
        Console.Error.WriteLine($"[pack-zip] 错误：缺少验证助手 {helper}");
        return 1;
    }
    if (!File.Exists(video))
    {
        Console.Error.WriteLine($"[pack-zip] 错误：缺少测试片 {video}；先运行 dotnet run scripts/make-testdata.cs");
        return 1;
    }
    Console.WriteLine("[pack-zip] 在 dist 产物上运行 doctor 与全部 --selftest* 场景（隔离根目录）…");
    string doctorRoot = Path.Combine(root, ".artifacts", "verify-clipvault", "roots", $"pack-zip-{version}-doctor");
    int doctor = RunStreamed("dotnet", root,
        ["run", helper, "--", "doctor", "--target", "dist", "--root", doctorRoot]);
    if (doctor != 0)
    {
        Console.Error.WriteLine($"[pack-zip] FAIL: doctor --target dist (exit {doctor})");
        return doctor;
    }
    string[] scenarios = ["default", "eof", "proxy-failure", "library", "m2", "m3", "m4", "m5", "media"];
    foreach (var scenario in scenarios)
    {
        string name = $"pack-zip-{version}-{scenario}";
        string scenarioRoot = Path.Combine(root, ".artifacts", "verify-clipvault", "roots", name);
        int rc = RunStreamed("dotnet", root,
            ["run", helper, "--", "selftest", "--target", "dist", "--scenario", scenario,
             "--video", video, "--name", name, "--root", scenarioRoot]);
        if (rc != 0)
        {
            Console.Error.WriteLine($"[pack-zip] FAIL: selftest {scenario} (exit {rc})");
            return rc;
        }
        Console.WriteLine($"[pack-zip] selftest {scenario}: PASS");
    }
    Console.WriteLine("[pack-zip] 发布后验证 PASS（doctor + 全部自测场景）");
    return 0;
}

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
    // 只认当前 HEAD 上的 tag，取版本号最大的那个（同时存在多个 tag 时用 --sort 取最新）
    string tags = RunGit(workdir, ["tag", "--points-at", "HEAD", "--list", "v*", "--sort=-v:refname"]);
    string[] found = tags.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    return found.Length > 0 ? found[0].Trim() : "";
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

static void PrintUsage()
{
    Console.WriteLine("用法: dotnet run scripts/pack-zip.cs -- [--verify] [--check-note <file>]");
    Console.WriteLine("  --verify             打包完成后在 dist 产物上运行 doctor 与全部 --selftest* 场景（使用隔离根目录）");
    Console.WriteLine("  --check-note <file>  只校验指定发布说明文本（拒绝占位符与易变指标），不打包；通过返回 0，失败返回 1");
}

// 发布说明只允许稳定的阶段与检查计数；占位符与随重跑漂移的数值（耗时/内存/性能）一律拒绝
static string? ValidateReleaseNote(string displayPath, string text)
{
    var placeholder = Regex.Match(text,
        @"(?<![A-Za-z0-9])(PLACEHOLDER|TODO|TBD|FIXME)(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
    if (placeholder.Success)
    {
        return $"[pack-zip] 错误：发布说明 {displayPath} 含未填写占位符 '{placeholder.Value}'；" +
               "先填入实测值或删掉该数字，再按发布流程提交与打 tag";
    }
    string[] volatilePatterns =
    [
        @"\bwall\s*=",
        @"\bready\s*=",
        @"\bmedian_ready\b",
        @"\bws\s*=",
        @"\bpriv\s*=",
        @"\bMiB\b",
        @"耗时\s*\d+(?:\.\d+)?\s*(?:s|ms|秒)",
    ];
    foreach (string pattern in volatilePatterns)
    {
        var hit = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        if (hit.Success)
        {
            return $"[pack-zip] 错误：发布说明 {displayPath} 含易变指标 '{hit.Value}'（匹配 {pattern}）；" +
                   "发布说明只引用稳定的门禁阶段与检查计数，wall/ready/内存/耗时等数值留在 .artifacts/gate-full-*.log 证据里";
        }
    }
    return null;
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
