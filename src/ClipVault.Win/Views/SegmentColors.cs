using ClipVault.Editing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ClipVault.Win.Views;

/// <summary>片段色位（1..10）→ 主题调色板刷子（Timeline.SegmentColor.1..10）：与时间轴自绘共用同一套 token，不在 C# 写色值。</summary>
public static class SegmentColors
{
    public static Brush? BrushForSlot(int slot)
    {
        int wrapped = ((slot - 1) % SegmentPalette.ColorCount + SegmentPalette.ColorCount) % SegmentPalette.ColorCount + 1;
        try
        {
            if (Application.Current?.Resources.TryGetValue($"Timeline.SegmentColor.{wrapped}", out object? value) == true
                && value is Brush brush)
            {
                return brush;
            }
        }
        catch
        {
            // 应用资源尚未就绪时保持默认背景
        }
        return null;
    }
}
