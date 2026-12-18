using System.Diagnostics;
using System.Globalization;

namespace ClipVault.Library;

/// <summary>用系统默认播放器打开原片（Shell 关联）。</summary>
public static class SystemPlayer
{
    /// <summary>打开失败时返回错误信息，成功返回 null。launcher / started 仅供自测观察，生产传 null。</summary>
    public static string? Open(string path, Action<string>? launcher = null, Action<Process>? started = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return "原片路径为空";
            var full = Path.GetFullPath(path);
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
