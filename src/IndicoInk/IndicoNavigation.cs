using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private sealed record SlideOrigin(Book Book, Material Deck, int Page, string Section);
    private readonly Stack<SlideOrigin> slideOrigins = new();

    internal void FollowSlideLink(string url, Book book, Material deck, int page) =>
        Run(ct => LoadAddress(url, false, ct, new(book, deck, page, ReaderOrigin)), "Opening conference…");

    private void ReturnToSlide() => Run(async ct =>
    {
        if (!slideOrigins.TryPeek(out var source)) return;
        var original = Db.Get(source.Book.Event);
        var parent = original?.Talks.FirstOrDefault(t => t.Id == source.Book.Talk);
        if (original == null || parent == null)
        {
            Report("The original talk is no longer available.");
            return;
        }

        var previous = conference;
        var previousSection = section;
        var oldViewer = viewer;
        var version = navigationVersion;
        slideOrigins.Pop();
        conference = original;
        section = source.Section;
        try
        {
            await OpenWorkspace(parent, source.Deck, ct, source.Book.Version);
            if (viewer is { } active && active != oldViewer && active.Book == source.Book)
            {
                day = DisplayTime(parent, original.Zone).Day;
                active.RestoreLinkPage(source.Page);
                return;
            }
        }
        finally
        {
            if (version == navigationVersion && oldViewer == viewer)
            {
                conference = previous;
                section = previousSection;
                slideOrigins.Push(source);
            }
        }
    }, "Returning to slide…");

    private static async void HighlightDestination(Button card)
    {
        card.BorderBrush = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        card.BorderThickness = new Thickness(2);
        await Task.Delay(1600);
        card.ClearValue(Control.BorderBrushProperty);
        card.ClearValue(Control.BorderThicknessProperty);
    }
}
