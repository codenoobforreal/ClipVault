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
        Assert.AreEqual(1.0, vp.Zoom, 1e-9);
        Assert.AreEqual(30.0, vp.MaxZoom, 1e-9);
        Assert.IsFalse(vp.IsZoomed);
        Assert.AreEqual(60.0, vp.Span, 1e-9);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(60.0, vp.ViewEnd, 1e-9);
        Assert.AreEqual(0.5, vp.TimeToFraction(30), 1e-9);
        Assert.AreEqual(0.25, vp.TimeToFraction(15), 1e-9);
        Assert.AreEqual(15.0, vp.FractionToTime(0.25), 1e-9);
        Assert.AreEqual(60.0, vp.FractionToTime(5), 1e-9);
        Assert.AreEqual(0.0, vp.FractionToTime(-5), 1e-9);
        // 视口外时间返回范围外比例（绘制时用于裁剪）
        Assert.AreEqual(1.5, vp.TimeToFraction(90), 1e-9);
    }

    [TestMethod]
    public void ZoomKeepsAnchorAtSameRelativePosition()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.SetZoom(4, 30);
        Assert.AreEqual(4, vp.Zoom, 1e-9);
        Assert.IsTrue(vp.IsZoomed);
        Assert.AreEqual(15, vp.Span, 1e-9);
        Assert.AreEqual(22.5, vp.ViewStart, 1e-9);
        Assert.AreEqual(37.5, vp.ViewEnd, 1e-9);
        Assert.AreEqual(0.5, vp.TimeToFraction(30), 1e-9);

        // 以视口内 0.25 处时间为锚再放大一倍：锚点仍在 0.25 处
        double anchor = 22.5 + 0.25 * 15; // 26.25
        vp.ZoomBy(2, anchor);
        Assert.AreEqual(8, vp.Zoom, 1e-9);
        Assert.AreEqual(7.5, vp.Span, 1e-9);
        Assert.AreEqual(0.25, vp.TimeToFraction(anchor), 1e-9);

        vp.SetZoom(1, 10);
        Assert.AreEqual(1, vp.Zoom, 1e-9);
        Assert.AreEqual(0, vp.ViewStart, 1e-9);
        Assert.AreEqual(60, vp.ViewEnd, 1e-9);
    }

    [TestMethod]
    public void ZoomClampsToBoundsAndCapsAtMinVisibleSpan()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.ZoomBy(1000, 59); // 锚点在旧视口 59/60 处 → 30× 后起点 = 59 - (59/60)*2
        Assert.AreEqual(vp.MaxZoom, vp.Zoom, 1e-9);
        Assert.AreEqual(2.0, vp.Span, 1e-9);
        Assert.AreEqual(59.0 - 59.0 / 60.0 * 2.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(vp.ViewStart + 2.0, vp.ViewEnd, 1e-9);

        // 以片尾为锚点放到最大：视口贴齐片尾
        vp.SetZoom(vp.MaxZoom, 60.0);
        Assert.AreEqual(58.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(60.0, vp.ViewEnd, 1e-9);

        vp.ZoomBy(0.0001, 10);
        Assert.AreEqual(1.0, vp.Zoom, 1e-9);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(60.0, vp.ViewEnd, 1e-9);

        vp.SetZoom(double.NaN, double.NaN);
        Assert.AreEqual(1.0, vp.Zoom, 1e-9);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);

        vp.ZoomBy(double.NaN, 5);
        vp.ZoomBy(-2, 5);
        Assert.AreEqual(1.0, vp.Zoom, 1e-9);
    }

    [TestMethod]
    public void PanClampsWithinDurationAndSupportsFraction()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.SetZoom(4, 30); // span 15, start 22.5
        vp.PanBy(-1000);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
        vp.PanBy(1000);
        Assert.AreEqual(45.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(60.0, vp.ViewEnd, 1e-9);

        vp.PanToFraction(0.1);
        Assert.AreEqual(6.0, vp.ViewStart, 1e-9);
        vp.PanToFraction(0.9); // 54 → 夹取到最大起点 45
        Assert.AreEqual(45.0, vp.ViewStart, 1e-9);
        vp.PanToFraction(double.NaN);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
        vp.PanTo(double.NaN);
        Assert.IsFalse(double.IsNaN(vp.ViewStart));

        vp.Reset();
        Assert.AreEqual(1.0, vp.Zoom, 1e-9);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
        vp.PanToFraction(0.5); // 1× 时无空间可平移
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
    }

    [TestMethod]
    public void ShortOrZeroDurationStaysAtFitWithSingleZoom()
    {
        var shortVp = new TimelineViewport { Duration = 1.5 };
        Assert.AreEqual(1.0, shortVp.MaxZoom, 1e-9);
        shortVp.SetZoom(50, 0.75);
        Assert.AreEqual(1.0, shortVp.Zoom, 1e-9);
        Assert.AreEqual(0.0, shortVp.ViewStart, 1e-9);
        Assert.AreEqual(1.5, shortVp.ViewEnd, 1e-9);

        var zero = new TimelineViewport();
        zero.SetZoom(10, 5);
        zero.PanToFraction(0.5);
        Assert.AreEqual(1.0, zero.Zoom, 1e-9);
        Assert.IsFalse(double.IsNaN(zero.ViewStart));
        Assert.IsFalse(double.IsNaN(zero.ViewEnd));
        Assert.AreEqual(0.0, zero.Span, 1e-9);
        Assert.AreEqual(0.0, zero.TimeToFraction(3), 1e-9);
        Assert.AreEqual(0.0, zero.FractionToTime(0.5), 1e-9);
    }

    [TestMethod]
    public void DurationChangeReclampsViewport()
    {
        var vp = new TimelineViewport { Duration = 60 };
        vp.SetZoom(4, 30);
        vp.PanBy(1000);
        Assert.AreEqual(45.0, vp.ViewStart, 1e-9);

        vp.Duration = 20; // MaxZoom 10, 仍 4× → span 5，最大起点 15
        Assert.AreEqual(4, vp.Zoom, 1e-9);
        Assert.AreEqual(5.0, vp.Span, 1e-9);
        Assert.AreEqual(15.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(20.0, vp.ViewEnd, 1e-9);

        vp.Duration = 0;
        Assert.AreEqual(1.0, vp.Zoom, 1e-9);
        Assert.AreEqual(0.0, vp.ViewStart, 1e-9);
        Assert.AreEqual(0.0, vp.ViewEnd, 1e-9);
    }
}
