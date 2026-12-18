#!/usr/bin/env dotnet
#:package SharpCompress@0.39.0
// ClipVault 第三方运行时一键获取（FFmpeg / libmpv）
// - 固定 URL + SHA256 校验（哈希来自 .artifacts/verify-clipvault/size-baseline/vendor-verification.json）
// - GitHub 直连慢时按 gh-proxy 镜像顺序回退（gh-proxy.org -> gh-proxy.com -> ghfast.top -> 直连）
// - FFmpeg 成套安装：先删除 runtime/ffmpeg/ 旧 exe 与 av*/sw*/postproc DLL，再整套复制，
//   绝不逐文件混装（见 AGENTS.md 防复发规则 8，scripts/check-repeated-mistakes.cs 规则 8 校验）
// - 下载缓存于 .artifacts/runtime-downloads/（已 gitignore），命中哈希则不重复下载
// - 运行时只需 .NET SDK：下载走 HttpClient，解压 7z 用 SharpCompress（唯一的脚本级 NuGet 依赖，
//   restore 自动完成），不再需要 7z.exe / tar.exe / curl.exe
//
// 用法（仓库根目录）：
//   dotnet run scripts/fetch-runtime.cs                          # 安装 ffmpeg + libmpv
//   dotnet run scripts/fetch-runtime.cs -- --component ffmpeg
//   dotnet run scripts/fetch-runtime.cs -- --force               # 忽略缓存重新下载

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Common;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string root = FindRepoRoot(Environment.CurrentDirectory);
string component = "all";
string destRoot = Path.Combine(root, "runtime");
string cacheDir = Path.Combine(root, ".artifacts", "runtime-downloads");
bool force = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            Console.WriteLine("用法: dotnet run scripts/fetch-runtime.cs -- [--component all|ffmpeg|libmpv] [--dest-root <dir>] [--cache-dir <dir>] [--force]");
            return 0;
        case "--component":
            component = NextValue(args, ref i);
            if (component is not ("all" or "ffmpeg" or "libmpv"))
            {
                Console.Error.WriteLine($"[fetch] 错误：--component 只接受 all|ffmpeg|libmpv（收到 {component}）");
                return 2;
            }
            break;
        case "--dest-root":
            destRoot = Path.GetFullPath(NextValue(args, ref i));
            break;
        case "--cache-dir":
            cacheDir = Path.GetFullPath(NextValue(args, ref i));
            break;
        case "--force":
            force = true;
            break;
        default:
            Console.Error.WriteLine($"[fetch] 错误：未知参数 {args[i]}（--help 查看用法）");
            return 2;
    }
}

// 固定版本（升级时同步更新 URL 与 SHA256，并跑 scripts/check-repeated-mistakes.cs 规则 8）
Asset[] assets =
[
    new(
        "ffmpeg",
        "ffmpeg-7.1-full_build-shared.7z",
        "https://github.com/GyanD/codexffmpeg/releases/download/7.1/ffmpeg-7.1-full_build-shared.7z",
        "01915dfe8591248be20d3d83453c91c1f71cfd10c07460e6fa2d2e667f513606"),
    new(
        "libmpv",
        "mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z",
        "https://github.com/zhongfly/mpv-winbuild/releases/download/2026-12-15-9880c3f7a5/mpv-dev-lgpl-x86_64-20261215-git-9880c3f7a5.7z",
        "a5036bf918ccc1f2d0c02d249ab7303ae8c79c0d5a2e36b16f2e1c87f7a50479"),
];
// gh-proxy 镜像优先（实测 gh-proxy.org 约 185-255 KB/s；ghfast.top 后期对 GyanD 返回 302/空，靠哈希兜底）
string[] mirrors = ["https://gh-proxy.org/", "https://gh-proxy.com/", "https://ghfast.top/"];

foreach (var asset in assets)
{
    if (component != "all" && component != asset.Name)
    {
        continue;
    }
    if (asset.Name == "ffmpeg")
    {
        InstallFfmpeg(asset);
    }
    else
    {
        InstallLibmpv(asset);
    }
}
Console.WriteLine($"[fetch] 完成（DestRoot={destRoot}）。建议随后运行：");
Console.WriteLine("  dotnet run scripts/check-repeated-mistakes.cs            # 规则 8 校验 ffmpeg 成套性");
Console.WriteLine("  dotnet run .agents/skills/verify-clipvault/scripts/control_clipvault.cs -- doctor");
return 0;

// --------------------------------------------------------------------------- install

void InstallFfmpeg(Asset asset)
{
    string archive = GetAssetFile(asset);
    string extract = Path.Combine(Path.GetTempPath(), "clipvault-fetch-ffmpeg");
    ResetDirectory(extract);
    ExtractArchive(archive, extract, _ => true);

    string? exe = Directory.EnumerateFiles(extract, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
    if (exe is null)
    {
        throw new InvalidOperationException("归档中找不到 ffmpeg.exe");
    }
    string binDir = Path.GetDirectoryName(exe)!;

    string dest = Path.Combine(destRoot, "ffmpeg");
    Directory.CreateDirectory(dest);
    // 成套替换：旧 exe 与全部 av*/sw*/postproc DLL 一并删除，杜绝新旧系列混用
    foreach (var pattern in new[] { "ffmpeg.exe", "ffprobe.exe", "av*.dll", "sw*.dll", "postproc*.dll" })
    {
        foreach (var stale in Directory.EnumerateFiles(dest, pattern))
        {
            File.Delete(stale);
        }
    }
    File.Copy(Path.Combine(binDir, "ffmpeg.exe"), Path.Combine(dest, "ffmpeg.exe"), overwrite: true);
    File.Copy(Path.Combine(binDir, "ffprobe.exe"), Path.Combine(dest, "ffprobe.exe"), overwrite: true);

    string[] families =
    [
        "avcodec-*.dll", "avdevice-*.dll", "avfilter-*.dll", "avformat-*.dll",
        "avutil-*.dll", "postproc-*.dll", "swresample-*.dll", "swscale-*.dll",
    ];
    int dllCount = 0;
    foreach (var family in families)
    {
        var dlls = Directory.EnumerateFiles(binDir, family).ToList();
        if (dlls.Count == 0)
        {
            throw new InvalidOperationException($"归档缺少成套 DLL：{family}");
        }
        foreach (var dll in dlls)
        {
            File.Copy(dll, Path.Combine(dest, Path.GetFileName(dll)), overwrite: true);
            dllCount++;
        }
    }

    // 运行验证：exe 能启动即证明导入表所需 DLL 全部就位
    string version = FirstLine(Path.Combine(dest, "ffmpeg.exe"), dest, "-version");
    if (version.Length == 0)
    {
        throw new InvalidOperationException("ffmpeg.exe -version 运行失败（DLL 缺失或损坏）");
    }
    string probe = FirstLine(Path.Combine(dest, "ffprobe.exe"), dest, "-version");
    if (probe.Length == 0)
    {
        throw new InvalidOperationException("ffprobe.exe -version 运行失败（DLL 缺失或损坏）");
    }
    ResetDirectory(extract);
    Console.WriteLine($"[fetch] ffmpeg: 已成套安装到 {dest}（{dllCount} 个 DLL）");
    Console.WriteLine($"[fetch] ffmpeg: {version}");
}

void InstallLibmpv(Asset asset)
{
    string archive = GetAssetFile(asset);
    string extract = Path.Combine(Path.GetTempPath(), "clipvault-fetch-libmpv");
    ResetDirectory(extract);
    ExtractArchive(archive, extract, key =>
        string.Equals(Path.GetFileName(key), "libmpv-2.dll", StringComparison.OrdinalIgnoreCase));

    string dll = Path.Combine(extract, "libmpv-2.dll");
    if (!File.Exists(dll))
    {
        throw new InvalidOperationException("归档中找不到 libmpv-2.dll");
    }
    string dest = Path.Combine(destRoot, "libmpv", "win-x64");
    Directory.CreateDirectory(dest);
    string target = Path.Combine(dest, "libmpv-2.dll");
    File.Copy(dll, target, overwrite: true);
    long size = new FileInfo(target).Length;
    string sha = Sha256File(target);
    ResetDirectory(extract);
    Console.WriteLine($"[fetch] libmpv: 已安装到 {dest}（{size} 字节，SHA256={sha}）");
}

// --------------------------------------------------------------------------- download

string GetAssetFile(Asset asset)
{
    Directory.CreateDirectory(cacheDir);
    string dest = Path.Combine(cacheDir, asset.File);
    if (!force && File.Exists(dest))
    {
        string hash = Sha256File(dest);
        if (hash == asset.Sha256)
        {
            Console.WriteLine($"[fetch] {asset.Name}: 命中缓存 {dest}");
            return dest;
        }
        Console.WriteLine($"[fetch] {asset.Name}: 缓存哈希不匹配（{hash}），重新下载");
        File.Delete(dest);
    }

    var urls = new List<string>();
    foreach (var mirror in mirrors)
    {
        urls.Add(mirror + asset.Url);
    }
    urls.Add(asset.Url); // 直连兜底

    string part = dest + ".part";
    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("clipvault-fetch-runtime/1.0");
    foreach (var url in urls)
    {
        Console.WriteLine($"[fetch] {asset.Name}: 下载 {url}");
        try
        {
            DownloadTo(url, part, http);
            string hash = Sha256File(part);
            if (hash != asset.Sha256)
            {
                throw new InvalidOperationException($"SHA256 不匹配：{hash}（期望 {asset.Sha256}）");
            }
            File.Move(part, dest, overwrite: true);
            Console.WriteLine($"[fetch] {asset.Name}: 校验通过 {dest}");
            return dest;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[fetch] {asset.Name}: 失败 — {ex.Message}");
            TryDelete(part);
        }
    }
    throw new InvalidOperationException($"{asset.Name}: 所有镜像与直连均失败");
}

static void DownloadTo(string url, string path, HttpClient http)
{
    using var resp = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
    resp.EnsureSuccessStatusCode();
    long total = resp.Content.Headers.ContentLength ?? -1;
    using var source = resp.Content.ReadAsStream();
    using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
    var buffer = new byte[81920];
    long done = 0;
    int read;
    int lastReported = -10;
    while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
    {
        target.Write(buffer, 0, read);
        done += read;
        if (total > 0)
        {
            int percent = (int)(done * 100 / total);
            if (percent >= lastReported + 10)
            {
                lastReported = percent;
                Console.WriteLine($"[fetch]   已下载 {percent}%（{done / 1048576} / {total / 1048576} MB）");
            }
        }
    }
}

// --------------------------------------------------------------------------- helpers

static void ExtractArchive(string archivePath, string outDir, Func<string, bool> want)
{
    using var archive = SevenZipArchive.Open(archivePath);
    bool any = false;
    foreach (var entry in archive.Entries.Where(e => !e.IsDirectory && want(e.Key ?? "")))
    {
        entry.WriteToDirectory(outDir, new ExtractionOptions { ExtractFullPath = true, Overwrite = true });
        any = true;
    }
    if (!any)
    {
        throw new InvalidOperationException($"归档中没有需要解压的条目：{archivePath}");
    }
}

static string NextValue(string[] argv, ref int index)
{
    if (index + 1 >= argv.Length)
    {
        throw new InvalidOperationException($"参数 {argv[index]} 缺少取值");
    }
    return argv[++index];
}

static string Sha256File(string path)
{
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}

static string FirstLine(string exe, string workdir, string arg)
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
        psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi);
        if (proc is null)
        {
            return "";
        }
        var first = proc.StandardOutput.ReadLine() ?? "";
        proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return proc.ExitCode == 0 ? first.Trim() : "";
    }
    catch (Exception)
    {
        return "";
    }
}

static void ResetDirectory(string path)
{
    if (Directory.Exists(path))
    {
        Directory.Delete(path, recursive: true);
    }
    Directory.CreateDirectory(path);
}

static void TryDelete(string path)
{
    try
    {
        File.Delete(path);
    }
    catch (Exception)
    {
        // best effort
    }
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

record Asset(string Name, string File, string Url, string Sha256);
