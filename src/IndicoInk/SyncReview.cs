using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private ActionPanel reviewNotice = null!;

    // The navigation content stays outside the reader. Even a late sync
    // completion cannot resize the paper or interrupt a stroke.
    private void AddReviewNotice()
    {
        var message = Label("Sync kept multiple versions of a typed note.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            message, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        reviewNotice = Tools(message, Btn("Review changes", () => Run(ReviewChanges, "Reading saved notes…")));
        reviewNotice.Visibility = Visibility.Collapsed;
        Grid.SetRow(reviewNotice, root.RowDefinitions.Count);
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.Children.Add(reviewNotice);
    }

    private void UpdateReviewNotice() =>
        reviewNotice.Visibility = Db.HasNoteReviews() ? Visibility.Visible : Visibility.Collapsed;

    private async Task ReviewChanges(CancellationToken ct)
    {
        var reviews = Db.NoteReviews();
        if (reviews.Count > 0)
        {
            var content = Column(Label("Compare the saved copies below. Marking them reviewed keeps all copies."));
            foreach (var review in reviews)
            {
                var book = review.Book;
                var ev = Db.Get(book.Event);
                var owner = ev?.Talks.FirstOrDefault(t => t.Id == book.Talk);
                var deck = owner?.Materials.FirstOrDefault(m => m.Url == book.Deck);
                var location = book.IsNotebook ? $"Notebook page {review.Page}"
                    : $"{deck?.Title ?? book.Deck} · Slide {review.Page} · Version {book.Version}";
                content.Children.Add(Label($"{ev?.Title ?? book.Event} · {owner?.Title ?? book.Talk}", 16));
                content.Children.Add(Caption(location));
                int number = 0;
                foreach (var copy in review.Copies)
                {
                    var text = Label(copy);
                    text.IsTextSelectionEnabled = true;
                    content.Children.Add(Surface(Column(Caption($"Copy {++number}"), text), 10));
                }
            }
            var panel = Scroll(content);
            panel.MaxHeight = Math.Max(120, root.ActualHeight * .55);
            if (await Dialog("Review changes", panel, "Mark reviewed", "Later"))
            {
                ct.ThrowIfCancellationRequested();
                Db.AcknowledgeReviews(reviews);
            }
        }
        UpdateReviewNotice();
    }
}
