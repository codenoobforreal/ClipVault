using System.Diagnostics;
using System.Globalization;
using ClipVault.Media;

namespace ClipVault.Library;

/// <summary>用系统默认播放器打开原片（Shell 关联）；入口自校验视频扩展名，任何调用方都不会把非视频文件交给 ShellExecute。</summary>
public static class SystemPlayer
{
    /// <summary>打开失败时返回错误信息，成功返回 null。launcher / started 仅供自测观察，生产传 null。</summary>
    public static string? Open(string path, Action<string>? launcher = null, Action<Process>? started = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return "原片路径为空";
            var full = Path.GetFullPath(path);
            if (!VideoFormats.IsVideoPath(full)) return "仅支持用系统播放器打开视频文件：" + full;
            if (!File.Exists(full)) return "原片不存在：" + full;
            if (launcher != null)
            {
                launcher(full);
                return null;
            }
            var proc = Process.Start(new ProcessStartInfo { FileName = full, UseShellExecute = true });
            if (proc != null) started?.Invoke(proc);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
