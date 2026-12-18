using System.Diagnostics;
using ClipVault.Verification;
using ClipVault.Win.Native;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace ClipVault.Win;

public sealed partial class Phase1ValidationWindow
{
    private const int TimelineThumbCount = 1000;
    private const double ThumbWidth = 64;
    private const double ThumbHeight = 36;
    private const int TimelineFrames = 90;
    private const int TimelineTimeoutMs = 5000;

    private readonly List<double> _win2dDrawMs = [];
    private double _win2dOffset;
    private double _shapeOffset;

    private sealed class TimelineBenchResult
    {
        public int Frames { get; init; }
        public double AvgFrameMs { get; init; }
        public double MaxFrameMs { get; init; }
        public double AvgDrawMs { get; init; }
        public double MaxDrawMs { get; init; }
        public int ChildCount { get; init; }
        public double FirstLayoutMs { get; init; }
    }

    private async Task ValidateTimelineRenderingAsync(SelfTestReport report, string outDir)
    {
        _ = outDir;
        // 隐藏 mpv 子 HWND，避免遮挡 XAML 时间轴面板
        if (_mpvHwnd != IntPtr.Zero)
        {
            _ = Win32.ShowWindow(_mpvHwnd, 0);
        }
        TimelinePanel.Visibility = Visibility.Visible;
        // 固定等待：等待时间轴面板显示
        await Task.Delay(150);
        try
        {
            var win2d = await RunWin2dBenchmarkAsync();
            var shapes = await RunShapeCanvasBenchmarkAsync();

            report.Metrics["v6_win2d_frames"] = win2d.Frames;
            report.Metrics["v6_win2d_avg_draw_ms"] = Math.Round(win2d.AvgDrawMs, 3);
            report.Metrics["v6_win2d_max_draw_ms"] = Math.Round(win2d.MaxDrawMs, 3);
            report.Metrics["v6_win2d_avg_frame_ms"] = Math.Round(win2d.AvgFrameMs, 2);
            report.Metrics["v6_win2d_max_frame_ms"] = Math.Round(win2d.MaxFrameMs, 2);
            report.Metrics["v6_shapes_frames"] = shapes.Frames;
            report.Metrics["v6_shapes_avg_frame_ms"] = Math.Round(shapes.AvgFrameMs, 2);
            report.Metrics["v6_shapes_max_frame_ms"] = Math.Round(shapes.MaxFrameMs, 2);
            report.Metrics["v6_shapes_child_count"] = shapes.ChildCount;
            report.Metrics["v6_shapes_first_layout_ms"] = Math.Round(shapes.FirstLayoutMs, 2);

            bool win2dOk = win2d.Frames >= 30 && win2d.AvgDrawMs <= 8 && win2d.MaxDrawMs <= 33;
            bool shapesOk = shapes.Frames >= 30 && shapes.MaxFrameMs <= 100;
            report.AddCheck("时间轴自绘 · Win2D CanvasControl（千缩略图按可见区绘制）", win2dOk,
                $"帧数={win2d.Frames}；绘制耗时 均值 {win2d.AvgDrawMs:0.000} ms / 峰值 {win2d.MaxDrawMs:0.000} ms；帧间隔 均值 {win2d.AvgFrameMs:0.00} ms / 峰值 {win2d.MaxFrameMs:0.00} ms（可见区约 {Math.Ceiling(1000 / ThumbWidth) + 2:0} 张，共 {TimelineThumbCount} 张）");
            report.AddCheck("时间轴自绘 · XAML Canvas + Shapes（千缩略图元素）", shapesOk,
                $"帧数={shapes.Frames}；帧间隔 均值 {shapes.AvgFrameMs:0.00} ms / 峰值 {shapes.MaxFrameMs:0.00} ms；子元素数={shapes.ChildCount}；首次布局 {shapes.FirstLayoutMs:0.00} ms");
            report.AddCheck("时间轴自绘选型：Win2D 优先", win2dOk,
                win2dOk
                    ? "选 Win2D CanvasControl：单画布按可见区切片绘制，帧内绘制耗时远低于 16.7ms 预算；XAML Canvas 方案也可运行但需常驻千余元素，扩展性差"
                    : "Win2D 未达标，回退 XAML Canvas + Shapes 方案");
        }
        catch (Exception ex)
        {
            report.Errors.Add("timeline: " + ex);
            report.AddCheck("时间轴自绘验证未中断", false, ex.Message);
        }
        finally
        {
            TimelinePanel.Children.Clear();
            TimelinePanel.Visibility = Visibility.Collapsed;
            if (_mpvHwnd != IntPtr.Zero)
            {
                _ = Win32.ShowWindow(_mpvHwnd, 5);
            }
        }
    }

    private void OnWin2dDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        long start = Stopwatch.GetTimestamp();
        var ds = args.DrawingSession;
        float width = (float)sender.ActualWidth;
        float height = (float)sender.ActualHeight;
        ds.Clear(Color.FromArgb(255, 18, 21, 28));

        long startIndex = (long)Math.Floor(_win2dOffset / ThumbWidth);
        int visible = (int)Math.Ceiling(width / ThumbWidth) + 2;
        long endIndex = Math.Min(TimelineThumbCount, startIndex + visible);
        for (long i = Math.Max(0, startIndex); i < endIndex; i++)
        {
            float x = (float)(i * ThumbWidth - _win2dOffset);
            Color fill = Color.FromArgb(255,
                (byte)(60 + i * 37 % 160),
                (byte)(70 + i * 53 % 150),
                (byte)(90 + i * 29 % 140));
            ds.FillRectangle(x, 8, (float)ThumbWidth - 2, (float)ThumbHeight, fill);
            ds.DrawRectangle(x, 8, (float)ThumbWidth - 2, (float)ThumbHeight, Color.FromArgb(255, 60, 70, 90));
            if (i % 10 == 0)
            {
                ds.FillRectangle(x, 8 + (float)ThumbHeight + 2, 1.5f, 14, Color.FromArgb(255, 226, 232, 240));
            }
        }
        ds.FillRectangle(width / 2, 0, 2, height, Color.FromArgb(255, 248, 250, 252));
        _win2dDrawMs.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    private async Task<TimelineBenchResult> RunWin2dBenchmarkAsync()
    {
        TimelinePanel.Children.Clear();
        _win2dDrawMs.Clear();
        _win2dOffset = 0;
        var canvas = new CanvasControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        canvas.Draw += OnWin2dDraw;
        TimelinePanel.Children.Add(canvas);
        // 固定等待：等 Win2D 设备初始化与首帧
        await Task.Delay(250);

        var intervals = new List<double>();
        long lastTs = 0;
        int frames = 0;
        var done = new TaskCompletionSource();
        void OnRendering(object? sender, object e)
        {
            _ = sender;
            _ = e;
            long now = Stopwatch.GetTimestamp();
            if (lastTs != 0)
            {
                intervals.Add(Stopwatch.GetElapsedTime(lastTs, now).TotalMilliseconds);
            }
            lastTs = now;
            frames++;
            _win2dOffset += 500;
            canvas.Invalidate();
            if (frames >= TimelineFrames)
            {
                CompositionTarget.Rendering -= OnRendering;
                done.TrySetResult();
            }
        }

        CompositionTarget.Rendering += OnRendering;
        try
        {
            await done.Task.WaitAsync(TimeSpan.FromMilliseconds(TimelineTimeoutMs));
        }
        catch (TimeoutException)
        {
            // 帧数不足按超时结果记录
        }
        CompositionTarget.Rendering -= OnRendering;
        canvas.Draw -= OnWin2dDraw;

        var draw = _win2dDrawMs.ToArray();
        double avgDraw = draw.Length > 0 ? draw.Average() : 0;
        double maxDraw = draw.Length > 0 ? draw.Max() : 0;
        TimelinePanel.Children.Remove(canvas);
        try
        {
            canvas.RemoveFromVisualTree();
        }
        catch
        {
            // 释放失败不影响测量结果
        }
        return new TimelineBenchResult
        {
            Frames = frames,
            AvgFrameMs = intervals.Count > 0 ? intervals.Average() : 0,
            MaxFrameMs = intervals.Count > 0 ? intervals.Max() : 0,
            AvgDrawMs = avgDraw,
            MaxDrawMs = maxDraw,
        };
    }

    private async Task<TimelineBenchResult> RunShapeCanvasBenchmarkAsync()
    {
        TimelinePanel.Children.Clear();
        var canvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Height = 120,
        };
        var transform = new TranslateTransform();
        canvas.RenderTransform = transform;

        var brushes = new SolidColorBrush[16];
        for (int i = 0; i < brushes.Length; i++)
        {
            brushes[i] = new SolidColorBrush(Color.FromArgb(255,
                (byte)(60 + i * 37 % 160),
                (byte)(70 + i * 53 % 150),
                (byte)(90 + i * 29 % 140)));
        }
        var tickBrush = new SolidColorBrush(Color.FromArgb(255, 226, 232, 240));
        for (int i = 0; i < TimelineThumbCount; i++)
        {
            var thumb = new Rectangle
            {
                Width = ThumbWidth - 2,
                Height = ThumbHeight,
                Fill = brushes[i % brushes.Length],
            };
            Canvas.SetLeft(thumb, i * ThumbWidth);
            Canvas.SetTop(thumb, 8);
            canvas.Children.Add(thumb);
            if (i % 10 == 0)
            {
                var tick = new Rectangle { Width = 1.5, Height = 14, Fill = tickBrush };
                Canvas.SetLeft(tick, i * ThumbWidth);
                Canvas.SetTop(tick, 8 + ThumbHeight + 2);
                canvas.Children.Add(tick);
            }
        }
        var playhead = new Rectangle
        {
            Width = 2,
            Height = 64,
            Fill = new SolidColorBrush(Color.FromArgb(255, 248, 250, 252)),
        };
        Canvas.SetLeft(playhead, 500);
        Canvas.SetTop(playhead, 0);
        canvas.Children.Add(playhead);

        TimelinePanel.Children.Add(canvas);
        // 固定等待：等待面板首次布局完成
        await Task.Delay(250);
        var layoutSw = Stopwatch.StartNew();
        canvas.UpdateLayout();
        layoutSw.Stop();

        _shapeOffset = 0;
        var intervals = new List<double>();
        long lastTs = 0;
        int frames = 0;
        var done = new TaskCompletionSource();
        void OnRendering(object? sender, object e)
        {
            _ = sender;
            _ = e;
            long now = Stopwatch.GetTimestamp();
            if (lastTs != 0)
            {
                intervals.Add(Stopwatch.GetElapsedTime(lastTs, now).TotalMilliseconds);
            }
            lastTs = now;
            frames++;
            _shapeOffset += 500;
            transform.X = -_shapeOffset;
            if (frames >= TimelineFrames)
            {
                CompositionTarget.Rendering -= OnRendering;
                done.TrySetResult();
            }
        }

        CompositionTarget.Rendering += OnRendering;
        try
        {
            await done.Task.WaitAsync(TimeSpan.FromMilliseconds(TimelineTimeoutMs));
        }
        catch (TimeoutException)
        {
            // 帧数不足按超时结果记录
        }
        CompositionTarget.Rendering -= OnRendering;

        return new TimelineBenchResult
        {
            Frames = frames,
            AvgFrameMs = intervals.Count > 0 ? intervals.Average() : 0,
            MaxFrameMs = intervals.Count > 0 ? intervals.Max() : 0,
            ChildCount = canvas.Children.Count,
            FirstLayoutMs = layoutSw.Elapsed.TotalMilliseconds,
        };
    }
}
