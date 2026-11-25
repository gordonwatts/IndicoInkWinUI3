using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace IndicoInk;

// Keep related commands in reading and tab order as the window narrows.
internal sealed class ActionPanel : Panel
{
    protected override Size MeasureOverride(Size available) => Layout(available.Width, false);

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, true);
        return finalSize;
    }

    private Size Layout(double width, bool arrange)
    {
        double x = 0, y = 0, lineHeight = 0, widest = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
                continue;
            if (!arrange)
                child.Measure(new Size(width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                y += lineHeight + 4;
                lineHeight = x = 0;
            }
            if (arrange)
                child.Arrange(new Rect(x, y, size.Width, size.Height));
            widest = Math.Max(widest, x + size.Width);
            lineHeight = Math.Max(lineHeight, size.Height);
            x += size.Width + 4;
        }
        return new Size(widest, y + lineHeight);
    }
}
