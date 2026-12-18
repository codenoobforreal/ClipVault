using Microsoft.UI.Xaml;

namespace ClipVault.Win;

public sealed partial class App : Application
{
    public static int ExitCode { get; set; }

    private Window? _window;

    public App()
    {
        InitializeComponent();
        RequestedTheme = ApplicationTheme.Dark;
        UnhandledException += (_, e) => ClipVault.DiagLog.Write("unhandled: " + e.Message + " | " + e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = args;
        ClipVault.AppServices.Initialize();
        bool validation = Array.Exists(Program.RawArgs, a => string.Equals(a, "--phase1-validate", StringComparison.Ordinal));
        _window = validation ? new Phase1ValidationWindow() : new MainWindow();
        _window.Activate();
    }
}
