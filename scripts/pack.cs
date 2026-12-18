#!/usr/bin/env dotnet
// ClipVault 绿色目录打包（Windows x64）
// 产物：dist/ClipVault/ （整目录拷贝即用，不写注册表/AppData）
//   ClipVault.exe + Windows App SDK 自包含运行时（WinUI 3 slim + Win2D，NativeAOT 发布）
//   runtime/ffmpeg/{ffmpeg.exe, ffprobe.exe, av*/sw*/postproc DLL}
//   runtime/libmpv/win-x64/libmpv-2.dll
//   data/ proxies/ thumbs/ backups/ config.json
//
// 发布口径：只保留 zh-CN / en-us 语言资源目录，剔除 pdb；要求 slim 包不引入 onnxruntime/DirectML。
// 运行时只需 .NET SDK。可选环境变量：
//   CONFIG=Release|Debug       构建配置（默认 Release）
//   FFMPEG_DIR=<dir>           ffmpeg.exe / ffprobe.exe 所在目录（默认优先 runtime/ffmpeg，再从 PATH 查找）
//                              支持静态构建（仅 exe）与 shared 构建（额外复制 av*/sw* 运行时 DLL）
//   LIBMPV_DLL=<path>          libmpv-2.dll 路径（默认 runtime/libmpv/win-x64/libmpv-2.dll）
//
// 用法（仓库根目录）：
//   dotnet run scripts/pack.cs

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string root = FindRepoRoot(Environment.CurrentDirectory);
string config = EnvOr("CONFIG", "Release");
const string rid = "win-x64";
string outDir = Path.Combine(root, "dist", "ClipVault");
string stagingDir = Path.Combine(root, ".artifacts", "pack", "publish");
string csproj = Path.Combine(root, "src", "ClipVault.Win", "ClipVault.Win.csproj");
string coreCsproj = Path.Combine(root, "src", "ClipVault.Core", "ClipVault.Core.csproj");

Console.WriteLine($"[pack] target: {outDir}");
if (Directory.Exists(outDir))
{
    Directory.Delete(outDir, recursive: true);
}
if (Directory.Exists(stagingDir))
{
    Directory.Delete(stagingDir, recursive: true);
}
Directory.CreateDirectory(outDir);

Console.WriteLine($"[pack] dotnet publish ({config}, {rid}, self-contained, NativeAOT, WindowsAppSDK self-contained)");
int publishExit = RunStreamed("dotnet", root, [
    "publish", csproj, "-c", config, "-o", stagingDir, "-v", "minimal",
]);
if (publishExit != 0)
{
    throw new InvalidOperationException($"dotnet publish failed (exit {publishExit})");
}
if (!File.Exists(Path.Combine(stagingDir, "ClipVault.exe")))
{
    throw new InvalidOperationException($"[pack] 错误：发布目录缺少 ClipVault.exe（{stagingDir}）");
}

// --- 应用本体：剔除 pdb；语言资源只保留 zh-CN / en-us，非语言目录（如 Microsoft.UI.Xaml 资产）原样复制 ---
var languageDirRe = new Regex(@"^[a-z]{2,3}(-[A-Za-z0-9]+)+$", RegexOptions.IgnoreCase);
string[] keptLanguages = ["zh-CN", "en-us"];
int appFileCount = 0;
foreach (var file in Directory.EnumerateFiles(stagingDir))
{
    if (!string.Equals(Path.GetExtension(file), ".pdb", StringComparison.OrdinalIgnoreCase))
    {
        File.Copy(file, Path.Combine(outDir, Path.GetFileName(file)), overwrite: true);
        appFileCount++;
    }
}
foreach (var dir in Directory.EnumerateDirectories(stagingDir))
{
    string name = Path.GetFileName(dir);
    if (!keptLanguages.Contains(name, StringComparer.OrdinalIgnoreCase) && languageDirRe.IsMatch(name))
    {
        continue;
    }
    foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
    {
        string rel = Path.GetRelativePath(stagingDir, file);
        string dest = Path.Combine(outDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(file, dest, overwrite: true);
        appFileCount++;
    }
}

// --- FFmpeg / FFprobe 随包分发 ---
string ffmpegDir = Environment.GetEnvironmentVariable("FFMPEG_DIR") ?? "";
if (ffmpegDir.Length == 0)
{
    string bundled = Path.Combine(root, "runtime", "ffmpeg");
    if (File.Exists(Path.Combine(bundled, "ffmpeg.exe")) && File.Exists(Path.Combine(bundled, "ffprobe.exe")))
    {
        ffmpegDir = bundled;
    }
    else
    {
        string? ffmpegOnPath = FindOnPath("ffmpeg.exe");
        string? ffprobeOnPath = FindOnPath("ffprobe.exe");
        if (ffmpegOnPath is null || ffprobeOnPath is null)
        {
            throw new InvalidOperationException("[pack] 错误：PATH 中找不到 ffmpeg/ffprobe，请设置 FFMPEG_DIR");
        }
        ffmpegDir = Path.GetDirectoryName(ffmpegOnPath)!;
    }
}
foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
{
    if (!File.Exists(Path.Combine(ffmpegDir, name)))
    {
        throw new InvalidOperationException($"[pack] 错误：缺少 {Path.Combine(ffmpegDir, name)}");
    }
}
string ffmpegOut = Path.Combine(outDir, "runtime", "ffmpeg");
Directory.CreateDirectory(ffmpegOut);
File.Copy(Path.Combine(ffmpegDir, "ffmpeg.exe"), Path.Combine(ffmpegOut, "ffmpeg.exe"), overwrite: true);
File.Copy(Path.Combine(ffmpegDir, "ffprobe.exe"), Path.Combine(ffmpegOut, "ffprobe.exe"), overwrite: true);

string[] dllFamilies =
[
    "avcodec-*.dll", "avdevice-*.dll", "avfilter-*.dll", "avformat-*.dll",
    "avutil-*.dll", "postproc-*.dll", "swresample-*.dll", "swscale-*.dll",
];
int dllCount = 0;
foreach (var family in dllFamilies)
{
    foreach (var dll in Directory.EnumerateFiles(ffmpegDir, family))
    {
        File.Copy(dll, Path.Combine(ffmpegOut, Path.GetFileName(dll)), overwrite: true);
        dllCount++;
    }
}
string ffmpegLayout = dllCount > 0 ? $"shared ({dllCount} dll)" : "static";

// --- libmpv ---
string libmpvSrc = Environment.GetEnvironmentVariable("LIBMPV_DLL") is { Length: > 0 } over
    ? over
    : Path.Combine(root, "runtime", "libmpv", "win-x64", "libmpv-2.dll");
if (!File.Exists(libmpvSrc))
{
    throw new InvalidOperationException($"[pack] 错误：缺少 {libmpvSrc}");
}
string libmpvOut = Path.Combine(outDir, "runtime", "libmpv", "win-x64");
Directory.CreateDirectory(libmpvOut);
File.Copy(libmpvSrc, Path.Combine(libmpvOut, "libmpv-2.dll"), overwrite: true);

// --- 第三方许可声明与许可证全文 ---
File.Copy(Path.Combine(root, "THIRD-PARTY-NOTICES.md"), Path.Combine(outDir, "THIRD-PARTY-NOTICES.txt"), overwrite: true);
string licensesOut = Path.Combine(outDir, "licenses");
Directory.CreateDirectory(licensesOut);
foreach (var license in new[] { "GPL-3.0.txt", "LGPL-2.1.txt" })
{
    File.Copy(Path.Combine(root, "licenses", license), Path.Combine(licensesOut, license), overwrite: true);
}

// --- 可写目录与默认配置 ---
foreach (var dir in new[] { "data", "proxies", "thumbs", "backups" })
{
    Directory.CreateDirectory(Path.Combine(outDir, dir));
}
WriteTextIfChanged(Path.Combine(outDir, "config.json"),
    "{\n  \"ffmpegPath\": null,\n  \"ffprobePath\": null,\n  \"libmpvPath\": null,\n  \"defaultQuality\": \"source\"\n}\n");

// --- 依赖版本与校验记录 ---
string csprojText = File.ReadAllText(csproj);
string appVersion = FirstMatch(csprojText, @"<Version>(.*?)</Version>");
// Microsoft.Data.Sqlite 归核心层管，版本从 ClipVault.Core.csproj 读
string sqlitePackageVersion = FirstMatch(File.ReadAllText(coreCsproj),
    "<PackageReference Include=\"Microsoft.Data.Sqlite\" Version=\"([^\"]*)\"");
string assetsPath = Path.Combine(root, "src", "ClipVault.Core", "obj", "project.assets.json");
string sqliteBundleVersion = File.Exists(assetsPath)
    ? FirstMatch(File.ReadAllText(assetsPath), "\"SQLitePCLRaw.bundle_e_sqlite3/([^\"]*)\"")
    : "";
string ffmpegVersion = FirstLine(Path.Combine(ffmpegOut, "ffmpeg.exe"));
string ffprobeVersion = FirstLine(Path.Combine(ffmpegOut, "ffprobe.exe"));
string libmpvSha = Sha256(Path.Combine(libmpvOut, "libmpv-2.dll"));
string ffmpegSha = Sha256(Path.Combine(ffmpegOut, "ffmpeg.exe"));
string ffprobeSha = Sha256(Path.Combine(ffmpegOut, "ffprobe.exe"));
string sqliteDll = Path.Combine(outDir, "e_sqlite3.dll");
string sqliteSha = File.Exists(sqliteDll) ? Sha256(sqliteDll) : "";
string dotnetVersion = FirstLineOfProcess("dotnet", root, ["--version"]) is { Length: > 0 } dv ? dv : "unknown";

var versions = new StringBuilder();
versions.Append("ClipVault portable package (Windows x64)\n");
versions.Append($"app_version: {appVersion}\n");
versions.Append($"build_config: {config}\n");
versions.Append("app_publish: self-contained nativeaot windowsappsdk-self-contained (WinUI 3 slim + Win2D)\n");
versions.Append($"built_at_utc: {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}\n");
versions.Append($"dotnet_sdk: {dotnetVersion}\n");
versions.Append($"ffmpeg: {ffmpegVersion}\n");
versions.Append($"ffmpeg_layout: {ffmpegLayout}\n");
versions.Append($"ffmpeg_sha256: {ffmpegSha}\n");
versions.Append($"ffprobe: {ffprobeVersion}\n");
versions.Append($"ffprobe_sha256: {ffprobeSha}\n");
versions.Append($"libmpv_dll_sha256: {libmpvSha}\n");
versions.Append($"sqlite: Microsoft.Data.Sqlite {sqlitePackageVersion} / SQLitePCLRaw.bundle_e_sqlite3 {sqliteBundleVersion}\n");
versions.Append($"e_sqlite3_dll_sha256: {sqliteSha}\n");
WriteTextIfChanged(Path.Combine(outDir, "runtime", "VERSIONS.txt"), versions.ToString());

// --- 打包后必需文件校验 ---
string[] required =
[
    "ClipVault.exe", "ClipVault.pri", "e_sqlite3.dll",
    "Microsoft.WindowsAppRuntime.dll", "Microsoft.ui.xaml.dll", "Microsoft.Graphics.Canvas.dll",
    "config.json", "runtime/ffmpeg/ffmpeg.exe", "runtime/ffmpeg/ffprobe.exe",
    "runtime/libmpv/win-x64/libmpv-2.dll", "runtime/VERSIONS.txt",
    "THIRD-PARTY-NOTICES.txt", "licenses/GPL-3.0.txt", "licenses/LGPL-2.1.txt",
];
foreach (var rel in required)
{
    if (!File.Exists(Path.Combine(outDir, rel)))
    {
        throw new InvalidOperationException($"[pack] 错误：打包产物缺少 {rel}");
    }
}
foreach (var dir in new[] { "data", "proxies", "thumbs", "backups" })
{
    if (!Directory.Exists(Path.Combine(outDir, dir)))
    {
        throw new InvalidOperationException($"[pack] 错误：打包产物缺少目录 {dir}");
    }
}

// --- 发布口径校验：不含 pdb；slim 包不得带入 onnxruntime / DirectML ---
var allFiles = Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).ToList();
var pdbFiles = allFiles.Where(f => f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)).ToList();
if (pdbFiles.Count > 0)
{
    throw new InvalidOperationException($"[pack] 错误：打包产物仍含 pdb：{string.Join("、", pdbFiles.Take(3).Select(Path.GetFileName))}");
}
var bloatFiles = allFiles
    .Where(f =>
    {
        string name = Path.GetFileName(f);
        return name.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("DirectML", StringComparison.OrdinalIgnoreCase);
    })
    .ToList();
if (bloatFiles.Count > 0)
{
    throw new InvalidOperationException(
        $"[pack] 错误：打包产物出现 onnxruntime/DirectML（应只引 slim 包 Microsoft.WindowsAppSDK.WinUI）：{string.Join("、", bloatFiles.Take(3).Select(Path.GetFileName))}");
}

string runtimePrefix = Path.Combine(outDir, "runtime") + Path.DirectorySeparatorChar;
long runtimeBytes = allFiles.Where(f => f.StartsWith(runtimePrefix, StringComparison.OrdinalIgnoreCase))
    .Sum(f => new FileInfo(f).Length);
long appBytes = allFiles.Where(f => !f.StartsWith(runtimePrefix, StringComparison.OrdinalIgnoreCase))
    .Sum(f => new FileInfo(f).Length);
long totalBytes = appBytes + runtimeBytes;
Directory.Delete(stagingDir, recursive: true);
Console.WriteLine("[pack] done.");
Console.WriteLine($"[pack] size: {totalBytes / 1024.0 / 1024.0:0.0} MB" +
                  $" (app {appBytes / 1024.0 / 1024.0:0.0} MB / {appFileCount} files, runtime {runtimeBytes / 1024.0 / 1024.0:0.0} MB)");
foreach (var entry in Directory.EnumerateFileSystemEntries(outDir).Order(StringComparer.Ordinal).Take(20))
{
    Console.WriteLine("  " + Path.GetFileName(entry));
}
return 0;

static string EnvOr(string name, string fallback) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

static string? FindOnPath(string exeName)
{
    foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
    {
        var candidate = Path.Combine(dir.Trim().Trim('"'), exeName);
        if (File.Exists(candidate))
        {
            return candidate;
        }
    }
    return null;
}

static string FirstMatch(string text, string pattern)
{
    var m = Regex.Match(text, pattern);
    return m.Success ? m.Groups[1].Value.Trim() : "";
}

static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

static string FirstLine(string exe)
{
    try
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-version");
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return "";
        }
        var first = proc.StandardOutput.ReadLine() ?? "";
        proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return first.Trim();
    }
    catch (Exception)
    {
        return "";
    }
}

static string FirstLineOfProcess(string exe, string workdir, string[] processArgs)
{
    try
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workdir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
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
        var first = proc.StandardOutput.ReadLine() ?? "";
        proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return first.Trim();
    }
    catch (Exception)
    {
        return "";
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

static void WriteTextIfChanged(string path, string content)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    if (File.Exists(path) && File.ReadAllText(path) == content)
    {
        return;
    }
    File.WriteAllText(path, content, new UTF8Encoding(false));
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
