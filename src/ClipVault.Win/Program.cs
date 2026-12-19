namespace ClipVault.Win;

internal static class Program
{
    public static long MainTimestamp { get; private set; }
    public static string[] RawArgs { get; private set; } = [];

    [STAThread]
    public static int Main(string[] args)
    {
        MainTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        RawArgs = args;
        try
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
        }
        catch
        {
            /* 无控制台时忽略 */
        }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(callbackParams =>
        {
            // WinUI 3 必须在回调内设置同步上下文，否则 await 续体落线程池，触碰 XAML 抛 0x8001010E
            SynchronizationContext.SetSynchronizationContext(
                new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                    Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return App.ExitCode;
    }
}
