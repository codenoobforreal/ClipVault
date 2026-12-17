using ClipVault.Config;

namespace ClipVault.Media;

/// <summary>定位随包分发的 FFmpeg / FFprobe / libmpv，支持 config.json 覆盖与 PATH 回退。</summary>
public sealed class MediaTools
{
    public string FfmpegPath { get; private init; } = "";
    public string FfprobePath { get; private init; } = "";
    public string LibmpvPath { get; private init; } = "";
    public List<string> Problems { get; } = new();

    public static MediaTools Create(AppConfig cfg)
    {
        var tools = new MediaTools
        {
            FfmpegPath = LocateTool(cfg.FfmpegPath, "ffmpeg.exe") ?? "",
            FfprobePath = LocateTool(cfg.FfprobePath, "ffprobe.exe") ?? "",
            LibmpvPath = LocateLibmpv(cfg.LibmpvPath) ?? "",
        };

        if (tools.FfmpegPath.Length == 0)
            tools.Problems.Add("未找到 ffmpeg.exe（runtime/ffmpeg、config.json 或 PATH）");
        if (tools.FfprobePath.Length == 0)
            tools.Problems.Add("未找到 ffprobe.exe（runtime/ffmpeg、config.json 或 PATH）");
        if (tools.LibmpvPath.Length == 0)
            tools.Problems.Add("未找到 libmpv-2.dll（runtime/libmpv/win-x64 或 config.json）");

        return tools;
    }

    private static string? LocateTool(string? overridePath, string exeName)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return Path.GetFullPath(overridePath);

        var bundled = Path.Combine(AppPaths.RuntimeDir, "ffmpeg", exeName);
        if (File.Exists(bundled))
            return bundled;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var raw in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                var candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch
            {
                // 非法 PATH 项忽略
            }
        }

        return null;
    }

    private static string? LocateLibmpv(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return Path.GetFullPath(overridePath);

        var candidates = new[]
        {
            Path.Combine(AppPaths.Root, "runtime", "libmpv", "win-x64", "libmpv-2.dll"),
            Path.Combine(AppPaths.Root, "runtime", "libmpv", "libmpv-2.dll"),
            Path.Combine(AppPaths.BundleRoot, "runtime", "libmpv", "win-x64", "libmpv-2.dll"),
            Path.Combine(AppPaths.BundleRoot, "runtime", "libmpv", "libmpv-2.dll"),
            Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"),
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return Path.GetFullPath(c);

        return null;
    }
}
