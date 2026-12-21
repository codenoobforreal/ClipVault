using ClipVault.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ClipVault.Win.Controls;

/// <summary>
/// 5 颗星评分控件：0–10 整数（每半星 = 1 分）；点击星左半区给半星、右半区给整星，
/// 再点与当前分值相同的区域清空。点击换算规则在 EntryMetadataRules.RatingFromStarPointer。
/// </summary>
public sealed partial class RatingStars : UserControl
{
    private const double StarCellWidth = 32, StarSpacing = 2, StarPitch = StarCellWidth + StarSpacing;
    private readonly TextBlock[] _fills;
    private int? _value;
    private int? _hoverValue;

    public RatingStars()
    {
        InitializeComponent();
        _fills = [Fill0, Fill1, Fill2, Fill3, Fill4];
        Render();
    }

    /// <summary>当前评分（0–10 整数，null 未评分）。设置不触发 ValueChanged。</summary>
    public int? Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            Render();
        }
    }

    public event EventHandler? ValueChanged;

    /// <summary>指针按下时按控件内横向坐标更新评分（供真实输入与自测共用）。</summary>
    internal void ApplyPointerAt(double x)
    {
        int? next = EntryMetadataRules.RatingFromStarPointer(x, StarPitch, _value);
        if (next == _value) return;
        _value = next;
        _hoverValue = null;
        Render();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        double x = e.GetCurrentPoint(Host).Position.X;
        ApplyPointerAt(x);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        double x = e.GetCurrentPoint(Host).Position.X;
        int? hover = x >= 0 && x < StarPitch * 5 - StarSpacing
            ? EntryMetadataRules.RatingAtStarPointer(x, StarPitch)
            : _value;
        if (_hoverValue == hover) return;
        _hoverValue = hover;
        Render();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e) { }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_hoverValue == _value) return;
        _hoverValue = _value;
        Render();
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => Render();

    private void Render()
    {
        int? shown = _hoverValue ?? _value;
        for (int i = 0; i < _fills.Length; i++)
        {
            double fill = EntryMetadataRules.StarFill(shown, i);
            if (fill <= 0)
            {
                _fills[i].Clip = new RectangleGeometry { Rect = new Rect(0, 0, 0, 0) };
                continue;
            }
            if (fill >= 1)
            {
                _fills[i].Clip = null;
                continue;
            }
            _fills[i].Clip = new RectangleGeometry { Rect = new Rect(0, 0, StarCellWidth * fill, 34) };
        }
        AutomationProperties.SetName(this, _value is int v ? $"评分 {v} / 10" : "未评分（点击星星评分）");
    }
}
