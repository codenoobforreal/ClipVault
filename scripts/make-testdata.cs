#!/usr/bin/env dotnet
// 生成自测/端到端验证用的真实测试素材：不再合成画面，改为下载一段 CC BY-SA 4.0 的真实 4K 拍摄序列，
// 再在本地派生各编码/分辨率的派生片（内容真实、编码参数可控，便于断言时长、关键帧与硬解）。
//
// 素材来源：https://media.xiph.org/video/av2/av1/Neon1224_3840x2160_30fps.y4m.mp4
//   3840×2160，AV1 Main，29.97 fps，10.01 s，CC BY-SA 4.0（归属见 THIRD-PARTY-NOTICES.md）
//   原片是 AV1：多数消费级 GPU 没有 AV1 硬解，所以必须派生 H.264 / HEVC 才能验证硬解链路。
//
// 用法（仓库根目录）：
//   dotnet run scripts/make-testdata.cs                 # 有缓存就离线派生
//   dotnet run scripts/make-testdata.cs -- --force      # 忽略缓存重新下载
//   dotnet run scripts/make-testdata.cs -- --offline    # 只允许用本地缓存（CI/断网）
//   dotnet run scripts/make-testdata.cs -- --only 4k    # 只派生某一档（4k|hevc|2k|1080p）
//   dotnet run scripts/make-testdata.cs -- --source <本地 4K 素材>  # 换画面来源，派生规格不变
//
// 产物（testdata/ 已被 .gitignore 忽略，不入库）：
//   clip_4k_h264.mp4    3840×2160 H.264 High yuv420p 29.97fps 2s GOP AAC 48k 单声道
//   clip_4k_hevc10.mp4  3840×2160 HEVC Main10 yuv420p10le 2s GOP 无音轨
//   clip_2k_h264.mp4    2560×1440 H.264 High yuv420p 2s GOP AAC
//   clip_1080p_h264.mp4 1920×1080 H.264 High yuv420p 2s GOP AAC

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);
string root = FindRepoRoot(Environment.CurrentDirectory);
string outDir = Path.Combine(root, "testdata");
string cacheDir = Path.Combine(root, ".artifacts", "corpus");
Directory.CreateDirectory(outDir);
Directory.CreateDirectory(cacheDir);

const string SourceUrl = "https://media.xiph.org/video/av2/av1/Neon1224_3840x2160_30fps.y4m.mp4";
const string SourceName = "Neon1224_3840x2160_30fps.mp4";
const string SourceSha256 = "9f45ba9e09ae60b20d37ae450398fe77a5436f213ebd485d6688fd332e396a41";

bool force = false, offline = false;
string? localSourcePath = null;
string only = "all";
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            Console.WriteLine("用法: dotnet run scripts/make-testdata.cs -- [--force] [--offline] [--only all|4k|hevc|2k|1080p] [--source <本地素材路径>]");
            Console.WriteLine("  --source  用本地已下载的素材代替内置 URL（跳过下载与 SHA256 校验），派生规格不变");
            return 0;
        case "--force":
            force = true;
            break;
        case "--offline":
            offline = true;
            break;
        case "--only":
            if (++i >= args.Length || args[i] is not ("all" or "4k" or "hevc" or "2k" or "1080p"))
            {
                Console.Error.WriteLine("[testdata] 错误：--only 只接受 all|4k|hevc|2k|1080p");
                return 2;
            }
            only = args[i];
            break;
        case "--source":
            if (++i >= args.Length)
            {
                Console.Error.WriteLine("[testdata] 错误：--source 需要文件路径");
                return 2;
            }
            localSourcePath = args[i];
            break;
        default:
            Console.Error.WriteLine($"[testdata] 错误：未知参数 {args[i]}（--help 查看用法）");
            return 2;
    }
}

string ffmpeg = ResolveTool(root, "ffmpeg.exe");
string ffprobe = ResolveTool(root, "ffprobe.exe");
Console.WriteLine($"[testdata] ffmpeg: {ffmpeg}");

// ---- 1. 源素材：--source 指定本地文件（手工下载的大素材）优先，否则固定 URL + SHA256 缓存
string source;
if (localSourcePath is not null)
{
    source = Path.GetFullPath(localSourcePath);
    if (!File.Exists(source))
    {
        Console.Error.WriteLine($"[testdata] 错误：--source 指向的文件不存在 {localSourcePath}");
        return 1;
    }
    Console.WriteLine($"[testdata] 使用本地源 {Rel(root, source)}（跳过下载与 SHA256 校验；{new FileInfo(source).Length / 1024.0 / 1024.0:0.0} MB）");
}
else
{
    source = Path.Combine(cacheDir, SourceName);
    if (force || !File.Exists(source) || !Sha256Matches(source, SourceSha256))
    {
    if (offline)
    {
        Console.Error.WriteLine($"[testdata] 错误：--offline 但没有可用缓存 {Rel(root, source)}；先联网跑一次 dotnet run scripts/make-testdata.cs");
        return 1;
    }
    Console.WriteLine($"[testdata] 下载真实素材 {SourceUrl}");
    if (!Download(ffmpeg, SourceUrl, source))
    {
        Console.Error.WriteLine("[testdata] 错误：下载失败；检查网络，或手动放到 " + Rel(root, source) + " 后重跑（SHA256 必须为 " + SourceSha256 + "）");
        return 1;
    }
    if (!Sha256Matches(source, SourceSha256))
    {
        Console.Error.WriteLine($"[testdata] 错误：{SourceName} 的 SHA256 与固定值不符（文件被替换或下载损坏）；删除该文件后重试");
        return 1;
    }
    }
    Console.WriteLine($"[testdata] 源素材 {Rel(root, source)}（{new FileInfo(source).Length / 1024.0 / 1024.0:0.0} MB，SHA256 校验通过）");
}

// ---- 2. 派生：内容来自真实序列，编码参数固定，便于断言时长/关键帧/硬解
// 音轨：源序列无声，播放/剪辑台自测需要真实可解码的音轨，这里补一条 440Hz 正弦 AAC（内容与画面无关）。
// 帧率：源是 29.97fps，重采样为 30fps 让关键帧精确落在 0/2/4/6/8s——剪辑台自测按整秒吸附断言，帧率不是被测对象。
var jobs = new List<Job>
{
    new("4k", "clip_4k_h264.mp4",
        ["-vf", "fps=30,scale=3840:2160", "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p",
         "-g", "60", "-keyint_min", "60", "-sc_threshold", "0",
         "-c:a", "aac", "-b:a", "128k", "-ac", "1", "-ar", "48000"],
        true),
    new("hevc", "clip_4k_hevc10.mp4",
        ["-vf", "fps=30,scale=3840:2160", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p10le",
         "-x265-params", "keyint=60:min-keyint=60:scenecut=0:log-level=error", "-tag:v", "hvc1"],
        false),
    new("2k", "clip_2k_h264.mp4",
        ["-vf", "fps=30,scale=2560:1440", "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p",
         "-g", "60", "-keyint_min", "60", "-sc_threshold", "0",
         "-c:a", "aac", "-b:a", "128k", "-ac", "1", "-ar", "48000"],
        true),
    new("1080p", "clip_1080p_h264.mp4",
        ["-vf", "fps=30,scale=1920:1080", "-c:v", "libx264", "-preset", "veryfast", "-crf", "24", "-pix_fmt", "yuv420p",
         "-g", "60", "-keyint_min", "60", "-sc_threshold", "0",
         "-c:a", "aac", "-b:a", "128k", "-ac", "1", "-ar", "48000"],
        true),
};

int built = 0;
foreach (var job in jobs)
{
    if (only != "all" && only != job.Key) continue;
    string target = Path.Combine(outDir, job.FileName);
    Console.WriteLine($"[testdata] {job.FileName}");
    // 源序列只有 10.01s：循环一遍并截到 12.0s，让关键帧落在 0/2/4/6/8/10 共 6 个——
    // 剪辑台自测要求「关键帧 >= 6 个且含 10.0s」，这条契约与素材时长绑定，不是任意素材都能换。
    var ffArgs = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-stream_loop", "1", "-i", source, "-t", "12" };
    if (job.WithAudio)
        ffArgs.AddRange(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000"]);
    ffArgs.AddRange(job.Args);
    ffArgs.AddRange(job.WithAudio ? ["-shortest"] : ["-an"]);
    ffArgs.Add(target);
    Run(ffmpeg, [.. ffArgs]);
    built++;
}

// ---- 3. 报告产物形状（doctor 会用同样的期望校验）
foreach (var job in jobs)
{
    if (only != "all" && only != job.Key) continue;
    string target = Path.Combine(outDir, job.FileName);
    var info = new FileInfo(target);
    if (!info.Exists)
    {
        Console.WriteLine($"MISSING  {job.FileName}");
        continue;
    }
    Console.WriteLine($"{info.Length / 1024.0 / 1024.0:0.0} MB  {job.FileName}  {Shape(ffprobe, target)}");
}
Console.WriteLine(built == 0 ? "[testdata] 没有需要派生的档位" : $"[testdata] 完成：{built} 个文件写入 testdata/");
return 0;

static string Shape(string ffprobe, string path)
{
    var psi = new ProcessStartInfo(ffprobe)
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in new[] { "-v", "error", "-select_streams", "v:0",
        "-show_entries", "stream=codec_name,width,height,pix_fmt",
        "-show_entries", "format=duration", "-of", "default=nw=1", path })
        psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {ffprobe}");
    string text = proc.StandardOutput.ReadToEnd();
    proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    string Pick(string key)
    {
        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith(key + "=", StringComparison.Ordinal)) continue;
            return line[(key.Length + 1)..].Trim();
        }
        return "";
    }
    return $"{Pick("codec_name")} {Pick("width")}x{Pick("height")} {Pick("pix_fmt")} {Pick("duration")}s";
}

static bool Download(string ffmpeg, string url, string dest)
{
    var psi = new ProcessStartInfo(ffmpeg)
    {
        UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
        StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
    };
    foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", url, "-c", "copy", dest })
        psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {ffmpeg}");
    var stderrTask = proc.StandardError.ReadToEndAsync();
    proc.StandardOutput.ReadToEnd();
    proc.WaitForExit();
    string stderr = stderrTask.GetAwaiter().GetResult();
    if (proc.ExitCode != 0 || !File.Exists(dest) || new FileInfo(dest).Length == 0)
    {
        Console.Error.WriteLine("[testdata] ffmpeg 下载失败：" + stderr.Trim());
        return false;
    }
    return true;
}

static bool Sha256Matches(string path, string expected)
{
    try
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
    catch (IOException)
    {
        return false;
    }
}

static string ResolveTool(string root, string exe)
{
    string bundled = Path.Combine(root, "runtime", "ffmpeg", exe);
    if (File.Exists(bundled)) return bundled;
    foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
    {
        var candidate = Path.Combine(dir.Trim().Trim('"'), exe);
        if (File.Exists(candidate)) return candidate;
    }
    throw new InvalidOperationException($"找不到 {exe}：请放到 runtime/ffmpeg/（推荐，见 scripts/fetch-runtime.cs）或加入 PATH");
}

static void Run(string exe, string[] ffmpegArgs)
{
    var psi = new ProcessStartInfo(exe)
    {
        UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
        StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
    };
    foreach (var a in ffmpegArgs) psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {exe}");
    var stderrTask = proc.StandardError.ReadToEndAsync();
    proc.StandardOutput.ReadToEnd();
    proc.WaitForExit();
    string stderr = stderrTask.GetAwaiter().GetResult();
    if (proc.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed (exit {proc.ExitCode}): {stderr.Trim()}");
    if (stderr.Trim().Length > 0) Console.WriteLine("[testdata] ffmpeg: " + stderr.Trim());
}

static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

static string FindRepoRoot(string start)
{
    for (var dir = new DirectoryInfo(Path.GetFullPath(start)); dir is not null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) && File.Exists(Path.Combine(dir.FullName, "src", "ClipVault.Win", "ClipVault.Win.csproj")))
            return dir.FullName;
    throw new InvalidOperationException("不在 ClipVault 仓库内（向上找不到 AGENTS.md 与 src/ClipVault.Win/ClipVault.Win.csproj）");
}

internal sealed record Job(string Key, string FileName, string[] Args, bool WithAudio);
