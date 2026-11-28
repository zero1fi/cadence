using System;
using System.Windows;
using System.Windows.Media;
using Cadence.Services;

namespace Cadence.Controls;

/// <summary>
/// Live CPS history chart (last 60 s). Draws a smoothed line with a soft gradient fill and a
/// dashed target line. Redraws only when new samples arrive and the control is visible.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(LiveStats), typeof(Sparkline), new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
        nameof(Target), typeof(double), typeof(Sparkline), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GuideBrushProperty = DependencyProperty.Register(
        nameof(GuideBrush), typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly double[] _buffer = new double[LiveStats.HistoryLength];
    private bool _dirty;

    public Sparkline()
    {
        IsVisibleChanged += (_, _) => { if (IsVisible && _dirty) InvalidateVisual(); };
    }

    public LiveStats? Source { get => (LiveStats?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public double Target { get => (double)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public Brush? FillBrush { get => (Brush?)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }
    public Brush GuideBrush { get => (Brush)GetValue(GuideBrushProperty); set => SetValue(GuideBrushProperty, value); }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (Sparkline)d;
        if (e.OldValue is LiveStats old) old.HistoryChanged -= self.OnHistory;
        if (e.NewValue is LiveStats now) now.HistoryChanged += self.OnHistory;
        self.InvalidateVisual();
    }

    private void OnHistory()
    {
        if (IsVisible) InvalidateVisual();
        else _dirty = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        _dirty = false;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        Source?.CopyHistory(_buffer);
        double max = Math.Max(Target * 1.25, 5);
        foreach (double v in _buffer) if (v > max) max = v * 1.1;

        const double top = 8, bottom = 4;
        double plotH = h - top - bottom;
        double Y(double v) => top + plotH - Math.Clamp(v / max, 0, 1) * plotH;

        // Horizontal guides
        var guide = new Pen(GuideBrush, 1);
        guide.Freeze();
        for (int i = 1; i <= 3; i++)
        {
            double gy = Math.Round(top + plotH * i / 4) + 0.5;
            dc.DrawLine(guide, new Point(0, gy), new Point(w, gy));
        }

        if (Target > 0)
        {
            var dashed = new Pen(LineBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
            dashed.Freeze();
            double ty = Math.Round(Y(Target)) + 0.5;
            dc.PushOpacity(0.45);
            dc.DrawLine(dashed, new Point(0, ty), new Point(w, ty));
            dc.Pop();
        }

        int n = _buffer.Length;
        double step = w / (n - 1);
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lc = line.Open())
        using (var ac = area.Open())
        {
            var first = new Point(0, Y(_buffer[0]));
            lc.BeginFigure(first, false, false);
            ac.BeginFigure(new Point(0, h), true, true);
            ac.LineTo(first, false, false);
            for (int i = 1; i < n; i++)
            {
                // Light smoothing via midpoint quadratic curves.
                var prev = new Point((i - 1) * step, Y(_buffer[i - 1]));
                var cur = new Point(i * step, Y(_buffer[i]));
                var mid = new Point((prev.X + cur.X) / 2, (prev.Y + cur.Y) / 2);
                lc.QuadraticBezierTo(prev, mid, true, true);
                ac.QuadraticBezierTo(prev, mid, false, true);
            }
            var last = new Point(w, Y(_buffer[n - 1]));
            lc.LineTo(last, true, true);
            ac.LineTo(last, false, false);
            ac.LineTo(new Point(w, h), false, false);
        }
        line.Freeze();
        area.Freeze();

        if (FillBrush != null) dc.DrawGeometry(FillBrush, null, area);
        var pen = new Pen(LineBrush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, line);

        // Current value dot
        double lastY = Y(_buffer[n - 1]);
        dc.DrawEllipse(LineBrush, null, new Point(w - 1, lastY), 3, 3);
    }
}
