using ClipVault.Editing;

namespace ClipVault.Tests;

/// <summary>时间轴视口纯逻辑：1× 整片适配、最大倍率（最小可视跨度约 2 秒）、锚点缩放、平移夹取与时间/比例换算。</summary>
[TestCategory("Unit")]
[TestClass]
public sealed class TimelineViewportTests
{
    [TestMethod]
    public void DefaultsToFitWholeVideo()
    {
        var vp = new TimelineViewport { Duration = 60 };
        Assert.IsFalse(vp.IsZoomed);
        Close(
            (1.0, vp.Zoom),
            (30.0, vp.MaxZoom),
            (60.0, vp.Span),
            (0.0, vp.ViewStart),
            (60.0, vp.ViewEnd),
            (0.5, vp.TimeToFraction(30)),
            (0.25, vp.TimeToFraction(15)),
            (15.0, vp.FractionToTime(0.25)),
            (60.0, vp.FractionToTime(5)),
            (0.0, vp.FractionToTime(-5)));
        Close((1.5, vp.TimeToFraction(90))); // 视口外时间返回范围外比例（绘制时用于裁剪）
    }

    [TestMethod]
    public void ZoomKeepsAnchorAtSameRelativePosition()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.SetZoom(4, 30);
        Assert.IsTrue(vp.IsZoomed);
        Close((4, vp.Zoom), (15, vp.Span), (22.5, vp.ViewStart), (37.5, vp.ViewEnd), (0.5, vp.TimeToFraction(30)));
        // 以视口内 0.25 处时间为锚再放大一倍：锚点仍在 0.25 处
        double anchor = 22.5 + 0.25 * 15;
        vp.ZoomBy(2, anchor);
        Close((8, vp.Zoom), (7.5, vp.Span), (0.25, vp.TimeToFraction(anchor)));
        vp.SetZoom(1, 10);
        Close((1, vp.Zoom), (0, vp.ViewStart), (60, vp.ViewEnd));
    }

    [TestMethod]
    public void ZoomClampsToBoundsAndCapsAtMinVisibleSpan()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.ZoomBy(1000, 59); // 锚点在旧视口 59/60 处 → 30× 后起点 = 59 - (59/60)*2
        Close((vp.MaxZoom, vp.Zoom), (2.0, vp.Span), (59.0 - 59.0 / 60.0 * 2.0, vp.ViewStart), (vp.ViewStart + 2.0, vp.ViewEnd));
        vp.SetZoom(vp.MaxZoom, 60.0);
        Close((58.0, vp.ViewStart), (60.0, vp.ViewEnd)); // 以片尾为锚点放到最大：视口贴齐片尾
        vp.ZoomBy(0.0001, 10);
        Close((1.0, vp.Zoom), (0.0, vp.ViewStart), (60.0, vp.ViewEnd));
        vp.SetZoom(double.NaN, double.NaN);
        Close((1.0, vp.Zoom), (0.0, vp.ViewStart));
        vp.ZoomBy(double.NaN, 5);
        vp.ZoomBy(-2, 5);
        Close((1.0, vp.Zoom));
    }

    [TestMethod]
    public void PanClampsWithinDurationAndSupportsFraction()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.SetZoom(4, 30); // span 15, start 22.5
        vp.PanBy(-1000);
        Close((0.0, vp.ViewStart));
        vp.PanBy(1000);
        Close((45.0, vp.ViewStart), (60.0, vp.ViewEnd));
        vp.PanToFraction(0.1);
        Close((6.0, vp.ViewStart));
        vp.PanToFraction(0.9);
        Close((45.0, vp.ViewStart)); // 54 → 夹取到最大起点 45
        vp.PanToFraction(double.NaN);
        Close((0.0, vp.ViewStart));
        vp.PanTo(double.NaN);
        Assert.IsFalse(double.IsNaN(vp.ViewStart));
        vp.Reset();
        Close((1.0, vp.Zoom), (0.0, vp.ViewStart));
        vp.PanToFraction(0.5);
        Close((0.0, vp.ViewStart)); // 1× 时无空间可平移
    }

    [TestMethod]
    public void ShortOrZeroDurationStaysAtFitWithSingleZoom()
    {
        var shortVp = new TimelineViewport { Duration = 1.5 };
        Close((1.0, shortVp.MaxZoom));
        shortVp.SetZoom(50, 0.75);
        Close((1.0, shortVp.Zoom), (0.0, shortVp.ViewStart), (1.5, shortVp.ViewEnd));
        var zero = new TimelineViewport();
        zero.SetZoom(10, 5);
        zero.PanToFraction(0.5);
        Assert.IsFalse(double.IsNaN(zero.ViewStart) || double.IsNaN(zero.ViewEnd));
        Close((1.0, zero.Zoom), (0.0, zero.Span), (0.0, zero.TimeToFraction(3)), (0.0, zero.FractionToTime(0.5)));
    }

    [TestMethod]
    public void DurationChangeReclampsViewport()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.SetZoom(4, 30);
        vp.PanBy(1000);
        Close((45.0, vp.ViewStart));
        vp.Duration = 20; // MaxZoom 10, 仍 4× → span 5，最大起点 15
        Close((4, vp.Zoom), (5.0, vp.Span), (15.0, vp.ViewStart), (20.0, vp.ViewEnd));
        vp.Duration = 0;
        Close((1.0, vp.Zoom), (0.0, vp.ViewStart), (0.0, vp.ViewEnd));
    }

    private static void Close(params (double Expected, double Actual)[] pairs)
        => Array.ForEach(pairs, p => Assert.AreEqual(p.Expected, p.Actual, 1e-9));
}
