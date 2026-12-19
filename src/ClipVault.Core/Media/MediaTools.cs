using ClipVault.Config;

namespace ClipVault.Media;

public sealed class MediaTools
{
    public string FfmpegPath { get; private init; } = "";
    public string FfprobePath { get; private init; } = "";
    public string LibmpvPath { get; private init; } = "";
    public List<string> Problems { get; } = new();

    public static MediaTools Create(AppConfig cfg, WorkspaceLayout layout)
    {
        var tools = new MediaTools
        {
            FfmpegPath = LocateTool(cfg.FfmpegPath, "ffmpeg.exe", layout) ?? "",
            FfprobePath = LocateTool(cfg.FfprobePath, "ffprobe.exe", layout) ?? "",
            LibmpvPath = LocateLibmpv(cfg.LibmpvPath, layout) ?? ""
        };
        if (tools.FfmpegPath.Length == 0) tools.Problems.Add("未找到 ffmpeg.exe（runtime/ffmpeg、config.json 或 PATH）");
        if (tools.FfprobePath.Length == 0) tools.Problems.Add("未找到 ffprobe.exe（runtime/ffmpeg、config.json 或 PATH）");
        if (tools.LibmpvPath.Length == 0) tools.Problems.Add("未找到 libmpv-2.dll（runtime/libmpv/win-x64 或 config.json）");
        return tools;
    }

    private static string? LocateTool(string? overridePath, string exeName, WorkspaceLayout layout)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return Path.GetFullPath(overridePath);
        var bundled = Path.Combine(layout.RuntimeDir, "ffmpeg", exeName);
        return File.Exists(bundled) ? bundled : FindInPath(exeName);
    }

    private static string? FindInPath(string exeName)
    {
        foreach (var raw in (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var dir = raw.Trim().Trim('"');
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, exeName))) return Path.GetFullPath(Path.Combine(dir, exeName));
            }
            catch
            {
                /* 非法 PATH 项忽略 */
            }
        }
        return null;
    }

    private static string? LocateLibmpv(string? overridePath, WorkspaceLayout layout)
    {
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return Path.GetFullPath(overridePath);
        string[] candidates = [
            Path.Combine(layout.Root, "runtime", "libmpv", "win-x64", "libmpv-2.dll"),
            Path.Combine(layout.Root, "runtime", "libmpv", "libmpv-2.dll"),
            Path.Combine(layout.BundleRoot, "runtime", "libmpv", "win-x64", "libmpv-2.dll"),
            Path.Combine(layout.BundleRoot, "runtime", "libmpv", "libmpv-2.dll"),
            Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll")];
        return candidates.FirstOrDefault(File.Exists) is { } hit ? Path.GetFullPath(hit) : null;
    }
}
