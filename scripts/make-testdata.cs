#!/usr/bin/env dotnet
// 生成 M0 自测用 4K 测试片（H.264 8-bit 4K 12s，含 AAC 音频；HEVC Main10 4K 8s）。
// 运行时只需 .NET SDK：FFmpeg 先找仓库 runtime/ffmpeg/（打包用的固定构建，含 libx264/libx265），
// 其次 PATH。产物 testdata/*.mp4 不入库。
//
// 用法（仓库根目录）：
//   dotnet run scripts/make-testdata.cs

using System.Diagnostics;
using System.Text;

Console.OutputEncoding = Console.IsOutputRedirected ? Console.OutputEncoding : new UTF8Encoding(false);

string root = FindRepoRoot(Environment.CurrentDirectory);
string outDir = Path.Combine(root, "testdata");
Directory.CreateDirectory(outDir);

string ffmpeg = ResolveFfmpeg(root);
Console.WriteLine($"[testdata] ffmpeg: {ffmpeg}");

string h264 = Path.Combine(outDir, "clip_4k_h264.mp4");
Console.WriteLine("[testdata] clip_4k_h264.mp4 (3840x2160@30, H.264 High, yuv420p, 12s, AAC)");
Run(ffmpeg, [
    "-hide_banner", "-loglevel", "error", "-y",
    "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30",
    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
    "-t", "12",
    "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p",
    "-g", "60", "-keyint_min", "60", "-sc_threshold", "0",
    "-c:a", "aac", "-b:a", "128k", "-shortest",
    h264,
]);

string hevc = Path.Combine(outDir, "clip_4k_hevc10.mp4");
Console.WriteLine("[testdata] clip_4k_hevc10.mp4 (3840x2160@30, HEVC Main10, yuv420p10le, 8s, no audio)");
Run(ffmpeg, [
    "-hide_banner", "-loglevel", "error", "-y",
    "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30",
    "-t", "8",
    "-c:v", "libx265", "-preset", "ultrafast", "-crf", "28", "-pix_fmt", "yuv420p10le",
    "-x265-params", "keyint=60:min-keyint=60:scenecut=0:log-level=error",
    "-tag:v", "hvc1", "-an",
    hevc,
]);

foreach (var f in new[] { h264, hevc })
{
    var info = new FileInfo(f);
    Console.WriteLine(info.Exists
        ? $"{(info.Length / 1024.0 / 1024.0):0.0} MB  {info.Name}"
        : $"MISSING  {info.Name}");
}
return 0;

static string ResolveFfmpeg(string root)
{
    var bundled = Path.Combine(root, "runtime", "ffmpeg", "ffmpeg.exe");
    if (File.Exists(bundled))
    {
        return bundled;
    }
    foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
    {
        var candidate = Path.Combine(dir.Trim().Trim('"'), "ffmpeg.exe");
        if (File.Exists(candidate))
        {
            return candidate;
        }
    }
    throw new InvalidOperationException(
        "找不到 ffmpeg.exe：请放到 runtime/ffmpeg/（推荐，见 scripts/fetch-runtime.cs）或加入 PATH");
}

static void Run(string exe, string[] ffmpegArgs)
{
    var psi = new ProcessStartInfo(exe)
    {
        UseShellExecute = false,
        RedirectStandardError = true,
        RedirectStandardOutput = true,
        StandardErrorEncoding = Encoding.UTF8,
        StandardOutputEncoding = Encoding.UTF8,
    };
    foreach (var a in ffmpegArgs)
    {
        psi.ArgumentList.Add(a);
    }
    using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"cannot start {exe}");
    var stderr = proc.StandardError.ReadToEnd();
    proc.StandardOutput.ReadToEnd();
    proc.WaitForExit();
    if (proc.ExitCode != 0)
    {
        throw new InvalidOperationException($"ffmpeg failed (exit {proc.ExitCode}): {stderr.Trim()}");
    }
    if (stderr.Trim().Length > 0)
    {
        Console.WriteLine("[testdata] ffmpeg: " + stderr.Trim());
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
