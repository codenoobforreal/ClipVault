using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ClipVault.Win.Views;

/// <summary>媒体库条目模板的 x:Bind 函数：把条目状态映射为 Visibility 与主题 brush（随应用资源解析）。</summary>
public static class EntryVisuals
{
    public static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility VisibleWhenText(string? text)
        => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>在线用成功色，丢失/待关联用警示色。</summary>
    public static Brush StatusBrush(bool isOnline)
    {
        string key = isOnline ? "Status.Success" : "Status.Warning";
        ResourceDictionary? resources = Application.Current?.Resources;
        if (resources is not null && resources.TryGetValue(key, out object? value) && value is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }
}
