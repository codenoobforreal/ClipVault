#!/usr/bin/env dotnet
// ClipVault 绿色目录打包（Windows x64）
// 产物：dist/ClipVault/ （整目录拷贝即用，不写注册表/AppData）
//   ClipVault.exe + .NET 自包含运行时
//   runtime/ffmpeg/{ffmpeg.exe, ffprobe.exe, av*/sw*/postproc DLL}
//   runtime/libmpv/win-x64/libmpv-2.dll
//   data/ proxies/ thumbs/ backups/ config.json
//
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
string csproj = Path.Combine(root, "src", "ClipVault", "ClipVault.csproj");
string coreCsproj = Path.Combine(root, "src", "ClipVault.Core", "ClipVault.Core.csproj");

Console.WriteLine($"[pack] target: {outDir}");
if (Directory.Exists(outDir))
{
    Directory.Delete(outDir, recursive: true);
}
Directory.CreateDirectory(outDir);

Console.WriteLine($"[pack] dotnet publish ({config}, {rid}, self-contained, trimmed, R2R, single-file compressed)");
int publishExit = RunStreamed("dotnet", root, [
    "publish", csproj, "-c", config, "-r", rid, "--self-contained", "true",
    "-p:PublishTrimmed=true", "-p:PublishReadyToRun=true",
    "-p:PublishSingleFile=true", "-p:EnableCompressionInSingleFile=true",
    "-o", outDir, "-v", "minimal",
]);
if (publishExit != 0)
{
    throw new InvalidOperationException($"dotnet publish failed (exit {publishExit})");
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
versions.Append("app_publish: self-contained trimmed r2r single-file compressed\n");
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
    "ClipVault.exe", "e_sqlite3.dll", "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll",
    "config.json", "runtime/ffmpeg/ffmpeg.exe", "runtime/ffmpeg/ffprobe.exe",
    "runtime/libmpv/win-x64/libmpv-2.dll", "runtime/VERSIONS.txt",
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

long totalBytes = Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
Console.WriteLine("[pack] done.");
Console.WriteLine($"[pack] size: {totalBytes / 1024.0 / 1024.0:0.0} MB");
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
            File.Exists(Path.Combine(dir.FullName, "src", "ClipVault", "ClipVault.csproj")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new InvalidOperationException("不在 ClipVault 仓库内（向上找不到 AGENTS.md 与 src/ClipVault/ClipVault.csproj）");
}
