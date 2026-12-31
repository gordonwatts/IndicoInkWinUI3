namespace IndicoInk.Core;

public sealed record SplitCopies(Talk Original, HashSet<Book> Books);

public sealed partial class Library
{
    // A replacement is new exactly once. Subsequent saves (including archived
    // talks) must respect edits and removals made after the split.
    private static Dictionary<string, List<Talk>> FindTalkSplits(Conference? old, Dictionary<string, Talk> fresh)
    {
        if (old == null)
            return [];
        var saved = old.Talks.Select(t => t.Id).ToHashSet();
        var splits = fresh.Values
            .Where(t => t.PreviousId is { } id && saved.Contains(id) && !saved.Contains(t.Id))
            .GroupBy(t => t.PreviousId!)
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (source, owners) in splits)
            if (fresh.TryGetValue(source, out var original))
                owners.Add(original);
        return splits;
    }

    // Called inside Save's transaction. Use the normal journal for each target
    // so deleting a copy on one device also deletes only that copy on its peers.
    private HashSet<Book> SplitTalk(string url, string source, List<Talk> owners)
    {
        var duplicated = new HashSet<Book>();
        if (Bookmarks(url).Contains(source))
        {
            foreach (var target in owners.Where(t => t.Id != source))
                Bookmark(url, target.Id, true);
            if (owners.All(t => t.Id != source))
                Bookmark(url, source, false);
        }

        foreach (var (id, book) in Annotated(url).Where(b => b.Book.Talk == source))
        {
            var pages = Pages(id);
            foreach (var page in pages)
            {
                var link = book.IsNotebook ? SlideLink(id, page) : null;
                // Only pre-tag writing inherits the legacy page link.
                bool moved = false;
                foreach (var marks in Marks(id, page).GroupBy(m => !book.IsNotebook ? book.Deck
                    : m.Anchor == null ? link?.Deck : m.Anchor.Source?.Deck))
                {
                    var deck = marks.Key;
                    var targets = owners.Where(t => t.Materials.Any(m => m.Url == deck)).ToList();
                    if (targets.Count == 0)
                        targets = owners;
                    if (targets.Count > 1)
                        foreach (var target in targets)
                            duplicated.Add(book with { Talk = target.Id });
                    foreach (var target in targets.Where(t => t.Id != source))
                    {
                        var copy = book with { Talk = target.Id };
                        var destination = Open(copy);
                        if (book.IsNotebook)
                        {
                            var identity = EnsureNotebookPage(id, page);
                            Exec("INSERT OR IGNORE INTO notebook_pages VALUES($p0,$p1,$p2,$p3)",
                                destination, page, identity.Id.ToString("D"), identity.Position);
                            if (link != null && marks.Any(m => m.Anchor == null))
                                StoreSlideReference(destination, page, link);
                            else if (marks.Any(m => m.Anchor == null) && Reference(id, page) is int slide)
                                Reference(destination, page, slide);
                        }
                        else if (book.Version != Book.UnknownVersion && File.Exists(CachePath(book)))
                        {
                            if (!File.Exists(CachePath(copy)))
                                File.Copy(CachePath(book), CachePath(copy));
                            if (book.Version == CachedVersion(book))
                                Exec("INSERT OR IGNORE INTO cache_versions VALUES($p0,$p1,$p2,$p3)",
                                    url, target.Id, book.Deck, book.Version);
                        }

                        SaveView(destination, View(id));
                        foreach (var mark in marks)
                            Apply(destination, new(page, null, mark), true);
                    }
                    if (targets.Any(t => t.Id == source))
                        continue;
                    moved = true;
                    foreach (var mark in marks)
                        Apply(id, new(page, mark, null), true);
                }
                if (!moved) continue;
                if (book.IsNotebook && !HasMarks(id, page))
                    ClearBlankReference(id, page);
                if (importingSync)
                    ClearMergedHistory(id);
                else
                    Exec("DELETE FROM edits WHERE book=$p0", id);
            }
        }
        return duplicated;
    }
}
