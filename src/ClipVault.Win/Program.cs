using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ClipVault.Win;

internal static class Program
{
    /// <summary>进程入口时刻（Main 第一行），供启动/验证耗时参考。</summary>
    public static long MainTimestamp { get; private set; }

    public static string[] RawArgs { get; private set; } = [];

    [STAThread]
    public static int Main(string[] args)
    {
        MainTimestamp = Stopwatch.GetTimestamp();
        RawArgs = args;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // 无控制台时忽略
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            _ = callbackParams;
            // WinUI 3 必须在回调内设置同步上下文，否则 await 续体落线程池，触碰 XAML 抛 0x8001010E
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return App.ExitCode;
    }
}
