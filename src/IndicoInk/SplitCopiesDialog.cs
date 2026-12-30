using IndicoInk.Core;
using Microsoft.UI.Xaml.Controls;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private List<Book> splitReview = [];

    private static string SplitName(Talk item) =>
        string.Join(" · ", new[] { item.Title, item.Speaker, item.Room, item.Start }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    private async Task<bool> ReviewSplitCopies(Conference current, List<SplitCopies> copies)
    {
        if (copies.Count == 0 || conference?.Url != current.Url) return false;
        var content = Column(Label(
            "The agenda split a talk into separate entries. Some notes could not be matched to just one entry, "
            + "so IndicoInk kept a copy in each possible talk. Editing or deleting one copy leaves the others unchanged."));
        foreach (var split in copies)
        {
            content.Children.Add(Label($"Original talk — {SplitName(split.Original)}", 18));
            var targets = current.Talks.Where(t => split.Books.Any(b => b.Talk == t.Id));
            content.Children.Add(Label("Copies in\n" + string.Join("\n", targets.Select(t => "• " + SplitName(t)))));
        }
        if (!await Dialog("Notes copied after an agenda change",
                new ScrollViewer { Content = content, MaxHeight = 400 }, "Review copies", "OK")
            || conference?.Url != current.Url || !await CanLeaveReader()) return false;

        splitReview = copies.SelectMany(c => c.Books).Distinct().ToList();
        conference = current;
        ShowPage("Agenda");
        return true;
    }

    // Keep the picker available on return from the reader so each copy can be inspected.
    private void AddCopyReview(StackPanel top, Conference current)
    {
        if (splitReview.Count == 0 || splitReview[0].Event != current.Url) return;
        var choices = new ComboBox { MaxWidth = 360 };
        Named(choices, "Copies of notes");
        foreach (var book in splitReview)
        {
            var owner = current.Talks.FirstOrDefault(t => t.Id == book.Talk);
            if (owner == null) continue;
            var deck = owner.Materials.FirstOrDefault(m => m.Url == book.Deck);
            if (!book.IsNotebook && deck == null) continue;
            var name = book.IsNotebook ? "Notebook" : deck!.Title;
            choices.Items.Add(new ComboBoxItem
            {
                Content = $"{choices.Items.Count + 1}. {SplitName(owner)} · {name}",
                Tag = book,
            });
        }
        if (choices.Items.Count == 0) return;
        choices.SelectedIndex = 0;
        top.Children.Add(Tools(Label("Copied notes"), choices, Btn("Open copy", () => Run(async ct =>
        {
            if (choices.SelectedItem is not ComboBoxItem { Tag: Book book }) return;
            var owner = current.Talks.First(t => t.Id == book.Talk);
            var deck = owner.Materials.FirstOrDefault(m => m.Url == book.Deck);
            bool missing = !book.IsNotebook && !File.Exists(Db.AnnotatedPdfPath(book));
            await OpenWorkspace(owner, deck, ct, book.Version, missing);
        })), Btn("Done", () =>
        {
            splitReview.Clear();
            Show("Agenda");
        })));
    }
}
