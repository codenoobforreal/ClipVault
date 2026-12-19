using Microsoft.UI.Xaml;

namespace ClipVault.Win;

public sealed partial class App : Application
{
    public static int ExitCode { get; set; }
    private Window? _window;

    public App()
    {
        InitializeComponent();
        RequestedTheme = DetectSystemTheme();
        UnhandledException += (_, e) =>
            ClipVault.DiagLog.Write("unhandled: " + e.Message + " | " + e.Exception);
    }

    /// <summary>应用级基准主题取系统亮/暗（设置里的 system 模式经 ElementTheme.Default 跟随这里）。</summary>
    private static ApplicationTheme DetectSystemTheme()
    {
        try
        {
            var ui = new Windows.UI.ViewManagement.UISettings();
            var background = ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return background.R + background.G + background.B > 382 ? ApplicationTheme.Light : ApplicationTheme.Dark;
        }
        catch
        {
            return ApplicationTheme.Dark;
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ClipVault.AppServices.Initialize();
        _window = Array.Exists(Program.RawArgs, a => string.Equals(a, "--phase1-validate", StringComparison.Ordinal))
            ? new Phase1ValidationWindow()
            : new MainWindow();
        _window.Activate();
    }
}
