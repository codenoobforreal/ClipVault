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
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = args;
        ClipVault.AppServices.Initialize();
        _window = new MainWindow();
        _window.Activate();
    }
}
