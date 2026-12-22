#!/usr/bin/env dotnet
// 生成自测/端到端验证用的真实测试素材：不合成画面，从开放电影 4K 母版截取真实拍摄内容，
// 再派生各编码/分辨率的测试片（内容真实、编码参数可控，便于断言时长、关键帧与硬解）。
//
// 素材来源：Tears of Steel（Mango Open Movie Project，Blender Foundation，2012），CC BY 3.0
//   https://download.blender.org/demo/movies/ToS/tearsofsteel_4k.mov.zip（本机 403，用镜像）
//   http://dk.archive.ubuntu.com/mirrors/pub/pub/mirrors/blender/demo/movies/ToS/tearsofsteel_4k.mov.zip
//   3840×1714（2.35:1），H.264 High，24 fps，734 s，AAC 44.1 kHz 立体声；解压后 6.27 GB。
//   体积大且需要手工解压，所以脚本不自动下载：先用下面的命令准备好，再跑派生。
//
//   mkdir -p .artifacts/corpus/mov
//   curl.exe -L -o .artifacts/corpus/tearsofsteel_4k.mov.zip <镜像 URL>
//   unzip .artifacts/corpus/tearsofsteel_4k.mov.zip -d .artifacts/corpus/mov
//
// 用法（仓库根目录）：
//   dotnet run scripts/make-testdata.cs                          # 用默认源派生全部四档
//   dotnet run scripts/make-testdata.cs -- --only 4k             # 只派生某一档（4k|hevc|2k|1080p）
//   dotnet run scripts/make-testdata.cs -- --source <本地素材>    # 换画面来源，派生规格不变
//   dotnet run scripts/make-testdata.cs -- --start 40            # 跳过源片头秒数（默认 25）
//
// 产物（testdata/ 已被 .gitignore 忽略，不入库），规格固定不可改，自测断言依赖它们：
//   clip_4k_h264.mp4    3840×2160 H.264 High yuv420p 30fps 12.000s 2s GOP AAC 48k 单声道
//   clip_4k_hevc10.mp4  3840×2160 HEVC Main10 yuv420p10le 30fps 12.000s 2s GOP 无音轨
//   clip_2k_h264.mp4    2560×1440 H.264 High yuv420p 30fps 12.000s 2s GOP AAC 48k 单声道
//   clip_1080p_h264.mp4 1920×1080 H.264 High yuv420p 30fps 12.000s 2s GOP AAC 48k 单声道

using System.Diagnostics;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);
string root = FindRepoRoot(Environment.CurrentDirectory);
string outDir = Path.Combine(root, "testdata");
string cacheDir = Path.Combine(root, ".artifacts", "corpus");
Directory.CreateDirectory(outDir);
Directory.CreateDirectory(cacheDir);

// 默认源：手工下载并解压后的 Tears of Steel 4K 母版
const string DefaultSource = "tearsofsteel_4k.mov";

string? localSourcePath = null;
double startOffset = 25.0;
string only = "all";
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-h" or "--help":
            Console.WriteLine("用法: dotnet run scripts/make-testdata.cs -- [--only all|4k|hevc|2k|1080p] [--source <本地素材路径>] [--start <秒>]");
            Console.WriteLine("  --source  换画面来源（默认 .artifacts/corpus/mov/tearsofsteel_4k.mov），派生规格不变");
            Console.WriteLine("  --start   跳过源片头秒数（默认 25，跳过 Tears of Steel 的 logo/字幕）");
            Console.WriteLine("  --only    只派生某一档（all|4k|hevc|2k|1080p）");
            return 0;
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
        case "--start":
            if (++i >= args.Length || !double.TryParse(args[i], out double s) || s < 0)
            {
                Console.Error.WriteLine("[testdata] 错误：--start 需要非负秒数");
                return 2;
            }
            startOffset = s;
            break;
        default:
            Console.Error.WriteLine($"[testdata] 错误：未知参数 {args[i]}（--help 查看用法）");
            return 2;
    }
}

string ffmpeg = ResolveTool(root, "ffmpeg.exe");
string ffprobe = ResolveTool(root, "ffprobe.exe");
Console.WriteLine($"[testdata] ffmpeg: {ffmpeg}");

// ---- 1. 源素材：--source 优先，否则用默认路径下的 Tears of Steel 母版
string source = localSourcePath is not null
    ? Path.GetFullPath(localSourcePath)
    : Path.Combine(cacheDir, "mov", DefaultSource);
if (!File.Exists(source))
{
    Console.Error.WriteLine($"[testdata] 错误：找不到源素材 {Rel(root, source)}");
    Console.Error.WriteLine("  先准备好 Tears of Steel 4K 母版（约 6.3 GB 压缩包，解压后 6.27 GB）：");
    Console.Error.WriteLine("    mkdir -p .artifacts/corpus/mov");
    Console.Error.WriteLine("    curl.exe -L -o .artifacts/corpus/tearsofsteel_4k.mov.zip \\");
    Console.Error.WriteLine("      http://dk.archive.ubuntu.com/mirrors/pub/pub/mirrors/blender/demo/movies/ToS/tearsofsteel_4k.mov.zip");
    Console.Error.WriteLine("    unzip .artifacts/corpus/tearsofsteel_4k.mov.zip -d .artifacts/corpus/mov");
    Console.Error.WriteLine("  或者用 --source <已下载的素材> 指向任意本地 4K 视频。");
    return 1;
}
Console.WriteLine($"[testdata] 源素材 {Rel(root, source)}（{new FileInfo(source).Length / 1024.0 / 1024.0:0.0} MB）");

// ---- 2. 派生：内容来自真实序列，编码参数固定，便于断言时长/关键帧/硬解
// 三个固定规格（与自测断言绑定，不要改）：
//   - 30 fps 重采样：关键帧要精确落在 0/2/4/6/8/10s（剪辑台吸附断言容差 0.002s）
//   - 12.000s：剪辑台自测要求「关键帧 >= 6 个且含 10.0s」
//   - -g 60：每 2.000s 一个关键帧
// 源素材的属性（帧率/宽高比/有无音轨）由 ffprobe 探测后自适应：
//   非 16:9 源（如 Tears of Steel 2.35:1 的 3840×1714）用 scale+pad 补齐到目标分辨率，不裁剪画面
//   源自带音轨就保留真实音轨（下混单声道 AAC 48k），无声源才补 440Hz 正弦
var probe = ProbeSource(ffprobe, source);
Console.WriteLine($"[testdata] 源探测：{probe.Width}×{probe.Height} {probe.FrameRate} fps，时长 {probe.Duration:0.00}s，" +
    $"音轨={(probe.HasAudio ? "有" : "无")}");

var jobs = new List<Job>
{
    new("4k", "clip_4k_h264.mp4", 3840, 2160, true),
    new("hevc", "clip_4k_hevc10.mp4", 3840, 2160, false),
    new("2k", "clip_2k_h264.mp4", 2560, 1440, true),
    new("1080p", "clip_1080p_h264.mp4", 1920, 1080, true),
};

int built = 0;

string FilterFor(int width, int height) =>
    $"fps=30,scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2";

foreach (var job in jobs)
{
    if (only != "all" && only != job.Key) continue;
    string target = Path.Combine(outDir, job.FileName);
    Console.WriteLine($"[testdata] {job.FileName}（{job.Width}×{job.Height}）");

    var ffArgs = new List<string> { "-hide_banner", "-loglevel", "error", "-y" };
    // 跳过片头 logo/字幕：默认从 25s 起（Tears of Steel 的片头约 25 秒），可用 --start 覆盖。
    // 起点放在 -i 前做关键帧级 seek（快），-t 12 保证产出 12.000s。
    if (startOffset > 0) ffArgs.AddRange(["-ss", startOffset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)]);
    // 源不足 12s 就循环一遍再截断；源够长（如 Tears of Steel 734s）就不需要
    if (probe.Duration < 12.0) ffArgs.AddRange(["-stream_loop", "1"]);
    ffArgs.AddRange(["-i", source, "-t", "12"]);

    if (job.WithAudio)
    {
        if (probe.HasAudio)
            // 显式 -map 会关闭默认流选择，必须把视频流一起 map 上
            ffArgs.AddRange(["-map", "0:v:0", "-map", "0:a:0", "-c:a", "aac", "-b:a", "128k", "-ac", "1", "-ar", "48000"]);
        else
            ffArgs.AddRange(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                             "-c:a", "aac", "-b:a", "128k", "-ac", "1", "-ar", "48000", "-shortest"]);
    }
    else
    {
        ffArgs.Add("-an");
    }

    if (job.Key == "hevc")
        ffArgs.AddRange(["-vf", FilterFor(job.Width, job.Height),
            "-c:v", "libx265", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p10le",
            "-x265-params", "keyint=60:min-keyint=60:scenecut=0:log-level=error", "-tag:v", "hvc1"]);
    else
        ffArgs.AddRange(["-vf", FilterFor(job.Width, job.Height),
            "-c:v", "libx264", "-preset", "veryfast", "-crf", job.Key == "1080p" ? "24" : "26", "-pix_fmt", "yuv420p",
            "-g", "60", "-keyint_min", "60", "-sc_threshold", "0"]);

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

/// <summary>解析 ffprobe 的分数帧率（如 "24/1"、"30000/1001"）。</summary>
static double ParseFraction(string raw)
{
    int slash = raw.IndexOf('/');
    if (slash < 0) return double.TryParse(raw, out double v) ? v : 0;
    return double.TryParse(raw[..slash], out double num) && double.TryParse(raw[(slash + 1)..], out double den) && den > 0
        ? num / den
        : 0;
}

/// <summary>用 ffprobe 探测源素材的宽高、帧率、时长与有无音轨，派生逻辑按此自适应。</summary>
static SourceInfo ProbeSource(string ffprobe, string source)
{
    var psi = new ProcessStartInfo(ffprobe)
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in new[] { "-v", "error",
        "-show_entries", "stream=width,height,r_frame_rate,codec_type",
        "-show_entries", "format=duration",
        "-of", "json", source })
        psi.ArgumentList.Add(a);
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {ffprobe}");
    string json = proc.StandardOutput.ReadToEnd();
    proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    if (proc.ExitCode != 0) throw new InvalidOperationException($"ffprobe 探测源失败：{json.Trim()}");

    var root = JsonDocument.Parse(json);
    var streams = root.RootElement.GetProperty("streams").EnumerateArray();
    int width = 0, height = 0;
    double frameRate = 0;
    bool hasAudio = false;
    foreach (var s in streams)
    {
        if (s.GetProperty("codec_type").GetString() == "audio") { hasAudio = true; continue; }
        width = s.GetProperty("width").GetInt32();
        height = s.GetProperty("height").GetInt32();
        var fr = s.GetProperty("r_frame_rate").GetString();
        if (fr is not null) frameRate = ParseFraction(fr);
    }
    // ffprobe 的 duration 在不同容器里可能是 number 也可能是 string
    double duration = 0;
    var durEl = root.RootElement.GetProperty("format").GetProperty("duration");
    if (durEl.ValueKind == JsonValueKind.Number) duration = durEl.GetDouble();
    else if (durEl.ValueKind == JsonValueKind.String && double.TryParse(durEl.GetString(), out double d)) duration = d;
    return new SourceInfo(width, height, frameRate, duration, hasAudio);
}

internal sealed record SourceInfo(int Width, int Height, double FrameRate, double Duration, bool HasAudio);

internal sealed record Job(string Key, string FileName, int Width, int Height, bool WithAudio);
