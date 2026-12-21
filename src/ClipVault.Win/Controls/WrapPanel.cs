using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClipVault.Win.Controls;

/// <summary>自动换行面板：按可用宽度把子项从左到右排列，放不下时换行；用于预览图/人员照片等列表，避免横向滚动条。</summary>
public sealed partial class WrapPanel : Panel
{
    public double Spacing { get; set; } = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        double limit = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width);
        double x = 0, y = 0, rowHeight = 0, maxWidth = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(limit, double.PositiveInfinity));
            Size desired = child.DesiredSize;
            double advance = desired.Width;
            if (x > 0 && x + advance > limit)
            {
                maxWidth = Math.Max(maxWidth, x - Spacing);
                x = 0;
                y += rowHeight + Spacing;
                rowHeight = 0;
            }
            x += advance + Spacing;
            rowHeight = Math.Max(rowHeight, desired.Height);
        }
        maxWidth = Math.Max(maxWidth, x > 0 ? x - Spacing : 0);
        return new Size(maxWidth, y + rowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double limit = Math.Max(0, finalSize.Width);
        double x = 0, y = 0, rowHeight = 0;
        foreach (UIElement child in Children)
        {
            Size desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > limit)
            {
                x = 0;
                y += rowHeight + Spacing;
                rowHeight = 0;
            }
            child.Arrange(new Rect(x, y, desired.Width, desired.Height));
            x += desired.Width + Spacing;
            rowHeight = Math.Max(rowHeight, desired.Height);
        }
        return finalSize;
    }
}
