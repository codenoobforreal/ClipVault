using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ClipVault.Win.Views;

public static class EntryVisuals
{
    public static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisibleWhenText(string? text) => Vis(!string.IsNullOrEmpty(text));

    /// <summary>在线用成功色，丢失/待关联用警示色。</summary>
    public static Brush StatusBrush(bool isOnline) => Application.Current?.Resources is { } resources
        && resources.TryGetValue(isOnline ? "Status.Success" : "Status.Warning", out object? value)
        && value is Brush brush
            ? brush
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
}
