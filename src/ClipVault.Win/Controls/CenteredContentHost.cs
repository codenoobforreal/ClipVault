using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClipVault.Win.Controls;

/// <summary>
/// 最大宽度居中容器：自身撑满可用宽度（含外部 Margin 后的画面区域），子元素宽度取
/// min(可用宽度, MaxContentWidth) 并水平居中。用于替代 ScrollViewer 内 Stretch + MaxWidth
/// 在 WinUI 中不按上限居中的行为。
/// </summary>
public sealed partial class CenteredContentHost : Panel
{
    public static readonly DependencyProperty MaxContentWidthProperty =
        DependencyProperty.Register(
            nameof(MaxContentWidth), typeof(double), typeof(CenteredContentHost),
            new PropertyMetadata(double.PositiveInfinity, (d, _) => ((CenteredContentHost)d).InvalidateMeasure()));

    public double MaxContentWidth
    {
        get => (double)GetValue(MaxContentWidthProperty);
        set => SetValue(MaxContentWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double limit = NormalizeLimit(MaxContentWidth);
        double slotWidth = double.IsInfinity(availableSize.Width) ? limit : availableSize.Width;
        double childWidth = Math.Min(slotWidth, limit);
        double availableHeight = double.IsInfinity(availableSize.Height) ? double.PositiveInfinity : availableSize.Height;
        double height = 0;
        foreach (UIElement child in Children)
        {
            child.Measure(new Size(childWidth, availableHeight));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(slotWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double target = Math.Min(finalSize.Width, NormalizeLimit(MaxContentWidth));
        double x = Math.Max(0, (finalSize.Width - target) / 2);
        foreach (UIElement child in Children)
        {
            double height = Math.Max(finalSize.Height, child.DesiredSize.Height);
            child.Arrange(new Rect(x, 0, target, height));
        }
        return finalSize;
    }

    private static double NormalizeLimit(double value) =>
        double.IsNaN(value) || value <= 0 ? double.PositiveInfinity : value;
}
