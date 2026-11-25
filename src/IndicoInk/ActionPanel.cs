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
        int first = 0;
        void ArrangeLine(int end)
        {
            if (!arrange) return;
            double left = 0;
            for (int i = first; i < end; i++)
            {
                var element = Children[i];
                if (element.Visibility == Visibility.Collapsed) continue;
                var w = element.DesiredSize.Width;
                element.Arrange(new Rect(left, y, w, lineHeight));
                left += w + 4;
            }
        }
        for (int i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (child.Visibility == Visibility.Collapsed) continue;
            if (!arrange)
                child.Measure(new Size(width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > width)
            {
                ArrangeLine(i);
                first = i;
                y += lineHeight + 4;
                lineHeight = x = 0;
            }
            widest = Math.Max(widest, x + size.Width);
            lineHeight = Math.Max(lineHeight, size.Height);
            x += size.Width + 4;
        }
        ArrangeLine(Children.Count);
        return new Size(widest, y + lineHeight);
    }
}
