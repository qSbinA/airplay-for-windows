// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WinPlay.App.Shell;

/// <summary>
/// Smooth, gentle wheel scrolling for pixel-scrolled ScrollViewers (Settings, Home).
/// <list type="bullet">
/// <item>Each wheel notch moves the target by <see cref="PixelsPerNotch"/>.</item>
/// <item>The offset glides there with an exponential ease.</item>
/// <item>Touchpads send small deltas, which scale proportionally.</item>
/// </list>
/// The per-frame hook runs only while a glide is in progress. Item-scrolled lists
/// (<c>CanContentScroll=True</c>, such as the log list) keep their normal behaviour.
/// </summary>
public static class SmoothScroll
{
    private const double PixelsPerNotch = 40;
    private const double TimeConstantMs = 55; // ~150 ms to settle

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroll), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(Glide), typeof(SmoothScroll));

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;
        viewer.PreviewMouseWheel -= OnWheel;
        if ((bool)e.NewValue) viewer.PreviewMouseWheel += OnWheel;
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (viewer.CanContentScroll || viewer.ScrollableHeight <= 0) return;

        // A nested scrollable control under the mouse (e.g. a list inside the page) scrolls itself.
        if (e.OriginalSource is DependencyObject source && FindInnerScroller(source, viewer) is { ScrollableHeight: > 0 }) return;

        var glide = (Glide?)viewer.GetValue(StateProperty);
        if (glide is null) { glide = new Glide(viewer); viewer.SetValue(StateProperty, glide); }
        glide.Push(-e.Delta / 120.0 * PixelsPerNotch);
        e.Handled = true;
    }

    private static ScrollViewer? FindInnerScroller(DependencyObject from, ScrollViewer outer)
    {
        for (var d = from; d is not null && !ReferenceEquals(d, outer); d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            if (d is ScrollViewer inner) return inner;
        return null;
    }

    private sealed class Glide(ScrollViewer viewer)
    {
        private double _target = double.NaN;
        private TimeSpan _last;
        private bool _running;

        public void Push(double delta)
        {
            double from = _running ? _target : viewer.VerticalOffset;
            _target = Math.Clamp(from + delta, 0, viewer.ScrollableHeight);
            if (_running) return;
            _running = true;
            _last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _last) return; // Rendering can fire twice per frame
            double dt = _last == TimeSpan.Zero ? 16 : (now - _last).TotalMilliseconds;
            _last = now;

            double current = viewer.VerticalOffset;
            double remaining = _target - current;
            if (Math.Abs(remaining) < 0.5 || !viewer.IsVisible)
            {
                viewer.ScrollToVerticalOffset(_target);
                Stop();
                return;
            }
            double step = remaining * (1 - Math.Exp(-dt / TimeConstantMs));
            viewer.ScrollToVerticalOffset(current + step);
        }

        private void Stop()
        {
            _running = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }
}
