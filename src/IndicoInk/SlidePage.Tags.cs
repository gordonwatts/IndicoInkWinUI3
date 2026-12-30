using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

internal sealed partial class SlidePage
{
    internal const double MarginWidth = 76;
    internal FrameworkElement Surface { get; }
    private Canvas? margin;
    private ScrollViewer? tagScroll;
    private NotebookAnchor? strokeAnchor;

    private NotebookAnchor? CaptureAnchor() => workspace.Book.IsNotebook
        ? workspace.Runs.Capture(Number, workspace.DisplayedSlide) : null;

    // Leave the paper's normalized coordinates and input surface intact.
    private Grid WithMargin()
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = new GridLength(MarginWidth) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        margin = new Canvas { Width = MarginWidth };
        tagScroll = new ScrollViewer
        {
            Content = margin, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false,
        };
        row.Children.Add(tagScroll);
        Grid.SetColumn(Frame, 1);
        row.Children.Add(Frame);
        return row;
    }

    private void RefreshTags(List<Edit>? edits = null)
    {
        if (margin == null || tagScroll == null) return;
        // Most pen-up events only extend an existing group. Avoid walking the
        // whole page and touching the visual tree for each of these strokes.
        if (edits is [{ Before: null, After: { } added }] && (added.Anchor?.Slide == null ||
            margin.Children.Cast<FrameworkElement>().Any(c => c.Tag is NotebookTag tag &&
                tag.Anchor == added.Anchor && tag.Top <= added.Points[0].Y))) return;
        var tags = NotebookTag.Groups(marks);
        if (margin.Children.Count != tags.Count ||
            !margin.Children.Cast<FrameworkElement>().Select(c => c.Tag).SequenceEqual(tags))
        {
            margin.Children.Clear();
            foreach (var tag in tags) margin.Children.Add(TagControls(tag));
        }
        // Keep every button reachable even on a very narrow split pane.
        const double step = 36;
        tagScroll.Height = Frame.Height;
        var height = margin.Height = Math.Max(Frame.Height, tags.Count * step);
        double next = 0;
        for (int i = 0; i < tags.Count; i++)
        {
            var top = Math.Clamp(tags[i].Top * height, next, Math.Max(next, height - (tags.Count - i) * step));
            Canvas.SetTop(margin.Children[i], top);
            next = top + step;
        }
    }

    private FrameworkElement TagControls(NotebookTag tag)
    {
        var anchor = tag.Anchor;
        var name = $"Slide {anchor.Slide} on notebook page {Number}";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Tag = tag };
        var follow = MainWindow.Named(new Button
        {
            Content = anchor.Slide.ToString(), MinWidth = 0, Width = 44, Padding = new Thickness(1),
            Height = 34, MinHeight = 0,
        }, name);
        ToolTipService.SetToolTip(follow, anchor.Source is { } source
            ? $"{name} · PDF {source.Version[..10]}" : name);
        follow.Click += (_, _) => workspace.FollowTag(anchor);
        row.Children.Add(follow);
        var menu = new MenuFlyout();
        var change = new MenuFlyoutItem();
        var remove = new MenuFlyoutItem { Text = "Remove slide tag" };
        menu.Items.Add(change);
        menu.Items.Add(remove);
        menu.Opening += (_, _) =>
        {
            var shown = workspace.DisplayedSlide;
            change.Text = shown == null ? "Use displayed slide" : $"Use displayed slide {shown.Slide}";
            change.IsEnabled = shown != null && shown != anchor.Source;
        };
        void Replace(SlideReference? target)
        {
            workspace.TextPage?.FinishText(true);
            workspace.Runs.Break();
            Commit(tag.Replace(Number, marks, target));
        }
        change.Click += (_, _) => { if (workspace.DisplayedSlide is { } target) Replace(target); };
        remove.Click += (_, _) => Replace(null);
        row.Children.Add(MainWindow.Named(new Button
        {
            Content = "…", MinWidth = 0, Width = 32, Padding = new Thickness(1), Flyout = menu,
            Height = 34, MinHeight = 0,
        }, "Edit tag for " + name));
        return row;
    }
}
