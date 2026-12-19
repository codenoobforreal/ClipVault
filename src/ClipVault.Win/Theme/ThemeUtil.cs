using Microsoft.UI.Xaml;

namespace ClipVault.Win;

/// <summary>主题应用：dark=暗色、light=亮色、system=跟随启动时系统主题（ElementTheme.Default）。</summary>
internal static class ThemeUtil
{
    public static ElementTheme ToElementTheme(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static void Apply(FrameworkElement root, string? mode) => root.RequestedTheme = ToElementTheme(mode);
}
