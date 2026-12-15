using System.Text;
using Avalonia;

namespace ClipVault;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        App.CommandLineArgs = args;
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // 无控制台时忽略
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
