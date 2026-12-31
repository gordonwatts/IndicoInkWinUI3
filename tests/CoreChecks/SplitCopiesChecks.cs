using IndicoInk.Core;

internal static class SplitCopiesChecks
{
    public static void Run(Action<bool, string> check)
    {
        const string url = "https://example.org/event/1/";
        var one = new Material("A", url + "a.pdf");
        var two = new Material("B", url + "b.pdf");
        var original = new Talk("old", "Combined", "", "", "", "", "", "", [one, two]);
        var before = new Conference(url, "Split", "", "", [original]);
        var after = before with { Talks = [
            original with { Id = "a", Title = "First", PreviousId = "old", Materials = [one] },
            original with { Id = "b", Title = "Second", PreviousId = "old", Materials = [two] }
        ] };
        var version = new string('b', 64);
        Book Notebook(string id) => new(url, id, Book.Notebook);
        Book Deck(string id, Material m) => new(url, id, m.Url, version);
        Mark Note(string id, Material? m = null) => new(id, "#000000", 1, [new(.2f, .3f)], id,
            Anchor: m == null ? null : new(Guid.NewGuid(), new(m.Url, version, 1)));
        foreach (bool ambiguous in new[] { false, true })
        {
            var folder = Directory.CreateTempSubdirectory("IndicoInk-split");
            try
            {
                using var db = new Library(folder.FullName);
                db.Save(before);
                db.Bookmark(url, "old", true);
                db.Change(db.Open(Deck("old", one)), [new(1, null, Note("slide A"))]);
                db.Change(db.Open(Deck("old", two)), [new(1, null, Note("slide B"))]);
                var notebook = db.Open(Notebook("old"));
                db.Change(notebook, [new(1, null, Note("A", one)), new(1, null, Note("B", two))]);
                var note = Note("unclear");
                if (ambiguous) db.Change(notebook, [new(1, null, note)]);
                var copies = new List<SplitCopies>();
                var now = DateTimeOffset.UtcNow;
                if (ambiguous) db.ApplyOpeningRefresh(before, after, now, copies: copies);
                else db.SaveFetched(after, true, now, copies: copies);
                check(db.Marks(db.Open(Deck("a", one)), 1).Single().Text == "slide A"
                    && db.Marks(db.Open(Deck("b", two)), 1).Single().Text == "slide B"
                    && db.Annotated(url).Count == 4, "deck marks move only to the matching split talk");
                var a = db.Open(Notebook("a"));
                var b = db.Open(Notebook("b"));
                check(db.Marks(a, 1).Single(m => m.Anchor != null).Text == "A"
                    && db.Marks(b, 1).Single(m => m.Anchor != null).Text == "B",
                    "writing on one notebook page follows its own slide tags");
                if (!ambiguous)
                {
                    check(copies.Count == 0, "unique moves and duplicated bookmarks stay quiet");
                    continue;
                }
                check(copies.Single().Original.Title == "Combined"
                    && copies.Single().Books.SetEquals([Notebook("a"), Notebook("b")]),
                    "only ambiguous books are offered for review with the original talk");
                db.Change(a, [new(1, note, note with { Text = "edited" })]);
                copies.Clear();
                db.SaveFetched(after, true, now, copies: copies);
                check(copies.Count == 0 && db.Marks(a, 1).Single(m => m.Id == note.Id).Text == "edited"
                    && db.Marks(b, 1).Single(m => m.Id == note.Id).Text == "unclear",
                    "a repeated refresh preserves independent edits without a second notice");
            }
            finally { folder.Delete(true); }
        }
    }
}
