// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinPlay.App.Theme;

/// <summary>
/// Small indeterminate progress ring (WPF has none). The rotation runs only while the
/// element is actually visible, so a hidden panel never keeps the render loop busy.
/// </summary>
public sealed class Spinner : FrameworkElement
{
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Spinner),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly RotateTransform _rotate = new();

    public Spinner()
    {
        SetResourceReference(StrokeProperty, "AccentBrush");
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _rotate;
        IsHitTestVisible = false;
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                var spin = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(0.9)))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                };
                _rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
            }
            else
            {
                _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            }
        };
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsNaN(Width) ? 16 : Width,
        double.IsNaN(Height) ? 16 : Height);

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        double thickness = Math.Max(1.5, size / 10);
        double r = (size - thickness) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);

        // 270° arc starting at the top.
        var start = new Point(center.X, center.Y - r);
        var end = new Point(center.X - r, center.Y);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        var pen = new Pen(Stroke, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, geometry);
    }
}
