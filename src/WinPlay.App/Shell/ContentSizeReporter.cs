// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;

namespace WinPlay.App.Shell;

/// <summary>
/// Measures its child twice: once with unlimited height to learn the natural content height
/// (what the panel would like to be), then within the real window size for layout. The
/// panel resizes itself when <see cref="NaturalHeight"/> changes.
/// </summary>
internal sealed class ContentSizeReporter : Decorator
{
    /// <summary>Height (DIPs) the content wants at the current width.</summary>
    public double NaturalHeight { get; private set; }

    /// <summary>Raised during layout; handlers must only queue work.</summary>
    public event Action? NaturalHeightChanged;

    protected override Size MeasureOverride(Size constraint)
    {
        var child = Child;
        if (child is null) return default;

        child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        double natural = child.DesiredSize.Height;
        if (Math.Abs(natural - NaturalHeight) > 0.5)
        {
            NaturalHeight = natural;
            NaturalHeightChanged?.Invoke();
        }
        // Re-measure within the window only when the content is taller than it (it must scroll or clip).
        // Otherwise the child's last measure stays unbounded, so when it later grows (a new device, the
        // volume slider, the log list fitting itself) its desired size changes, this decorator is
        // re-measured and the panel grows. A bounded last measure would cap that change and hide it.
        // The window is sized to the natural height, but DPI rounding can leave the constraint a
        // fraction of a pixel short of it; that is not "taller than the window".
        if (!double.IsInfinity(constraint.Height) && natural > constraint.Height + 2)
        {
            child.Measure(constraint);
            return child.DesiredSize;
        }
        return new Size(child.DesiredSize.Width,
            double.IsInfinity(constraint.Height) ? natural : Math.Min(natural, constraint.Height));
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(arrangeSize));
        return arrangeSize;
    }
}
