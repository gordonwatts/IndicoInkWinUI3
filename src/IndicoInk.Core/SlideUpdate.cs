namespace IndicoInk.Core;

public sealed record SlideUpdate(int Copied, List<int> Review, bool CleanupPending);

public sealed partial class Library
{
    private bool NotebookUses(Book revision)
    {
        foreach (var (id, book) in Annotated(revision.Event))
        {
            if (!book.IsNotebook || book.Talk != revision.Talk) continue;
            foreach (var page in Pages(id))
                foreach (var mark in NotebookMarks(id, page))
                {
                    // Numeric legacy links have no reliable deck identity.
                    if (mark.Anchor?.LegacySlide != null) return true;
                    if (mark.Anchor?.Source is { } source && source.Deck == revision.Deck
                        && (source.Version == revision.Version || source.Version == Book.UnknownVersion))
                        return true;
                }
        }
        return false;
    }

    // A null map means the user declined copying. Keep the selection and the
    // undoable copy in one transaction. Never remove old bytes before it commits.
    public SlideUpdate ReplaceSlides(Book deck, string original, string candidate, string digest,
        IReadOnlyDictionary<int, int>? matches)
    {
        if (original == digest || CachedVersion(deck) != original || deck.Version != null)
            throw new InvalidOperationException("The selected slides changed. Check for updates again.");
        var previous = deck with { Version = original };
        var source = Open(previous);
        var pages = Pages(source);
        var keep = pages.Count != 0 || NotebookUses(previous);
        var review = new List<int>();
        int copied = 0;
        Atomic(() =>
        {
            BindCachedBook(deck, candidate, digest);
            if (matches == null) return;
            var target = Open(deck);
            var edits = new List<Edit>();
            foreach (var page in pages)
            {
                if (!matches.TryGetValue(page, out var destination) || HasMarks(target, destination))
                {
                    review.Add(page);
                    continue;
                }
                edits.AddRange(Marks(source, page).Select(mark =>
                    new Edit(destination, null, mark with { Id = Mark.NewId() })));
                copied++;
            }
            Change(target, edits);
        });
        if (!keep)
        {
            try { File.Delete(CachePath(previous)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(copied, review, true);
            }
        }
        return new(copied, review, false);
    }
}
