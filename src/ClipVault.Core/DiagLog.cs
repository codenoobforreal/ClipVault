namespace ClipVault;

/// <summary>诊断日志：启动时配置一次日志路径；未配置时静默丢弃。</summary>
public static class DiagLog
{
    private static readonly object Gate = new();
    private static string _logPath = "";

    /// <summary>配置日志文件路径（启动时调用一次）。</summary>
    public static void Initialize(string logPath) => _logPath = logPath ?? "";

    public static void Write(string message)
    {
        if (_logPath.Length == 0) return;
        try
        {
            lock (Gate)
            {
                File.AppendAllText(_logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            /* 日志失败不影响主流程 */
        }
    }
}
