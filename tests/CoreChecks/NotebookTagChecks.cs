using IndicoInk.Core;

internal static class NotebookTagChecks
{
    internal static void Run(Conference conference, Book deck, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-tags-");
        var notebook = deck with { Deck = Book.Notebook };
        var runs = new NotebookRuns();
        SlideReference Slide(int n) => new(deck.Deck, new string('a', 64), n);
        Mark Write(int n, float y, string? text = null) => new(Mark.NewId(), "#000000", 2,
            [new(.3f, y)], text, Anchor: runs.Capture(1, Slide(n)));
        Mark[] written = [Write(12, .1f), Write(12, .14f, "same run"), Write(15, .3f),
            Write(18, .5f, "next"), Write(12, .7f), Write(18, .2f, "insert")];
        try
        {
            using (var db = new Library(root.FullName))
            {
                db.Save(conference);
                var id = db.Open(notebook);
                foreach (var mark in written)
                    db.Change(id, [new(1, null, mark)]);
                db.Change(id, [new(2, null, Write(2, .4f) with { Anchor = null })]);
                db.SetSlideLink(id, 2, Slide(2));
                db.Change(id, [new(3, null, Write(3, .3f) with { Anchor = null })]);
                db.Reference(id, 3, 3);
            }
            using var saved = new Library(root.FullName);
            var book = saved.Open(notebook);
            List<Mark> Read(int page = 1) => saved.NotebookMarks(book, page);
            check(Read().Select(m => m.Anchor).SequenceEqual(written.Select(m => m.Anchor)),
                "ink and text preserve exact per-mark references on reload");
            var groups = NotebookTag.Groups(Read());
            check(groups.Select(tag => tag.Anchor.Slide).SequenceEqual(new int?[] { 12, 18, 15, 18, 12 })
                && groups.All(tag => tag.Markdown().Contains(Slide(12).Version)),
                "margin tags follow writing positions and retain separate return visits");
            runs.Break();
            check(runs.Capture(1, Slide(18)) != written[^1].Anchor, "browsing away and back breaks a run");
            var other = Slide(12) with { Version = new string('b', 64) };
            saved.Change(book, groups[0].Replace(1, Read(), other));
            check(Read().Count(m => m.Anchor?.Source == other) == 2, "change a single run including its text");
            saved.History(book, false);
            check(Read().Select(m => m.Anchor).SequenceEqual(written.Select(m => m.Anchor)), "undo tag reassignment");
            saved.Change(book, groups[0].Replace(1, Read(), null));
            check(Read().Count == 6 && NotebookTag.Groups(Read()).Count == 4, "remove tag without deleting writing");
            saved.History(book, false);
            var legacy = NotebookTag.Groups(Read(2)).Single();
            saved.SaveView(book, new ViewState(2));
            runs.Capture(2, Slide(5));
            check(saved.SlideLink(book, 2) == Slide(2) && legacy.Markdown().Contains("Reference slide: 2 ")
                && saved.Marks(book, 2).Single().Anchor == null && Read(3).Single().Anchor?.Slide == 3,
                "browsing to slide 5 preserves hidden slide 2 and old numeric references");
            saved.Change(book, legacy.Replace(2, Read(2), null));
            check(NotebookTag.Groups(Read(2)).Count == 0, "deleted legacy tags do not reappear");
            saved.History(book, false);
            check(NotebookTag.Groups(Read(2)).Single() == legacy, "undo restores legacy link");

            var connection = new SyncConnection(Path.Combine(root.FullName, "sync"), Guid.NewGuid());
            using var peer = new Library(Path.Combine(root.FullName, "peer"));
            saved.ConnectSync(connection);
            peer.ConnectSync(connection);
            var records = saved.SyncOutbox(32).Select(f => (f.Id, f.Body!)).ToArray();
            peer.ImportSync(records);
            while (peer.ImportSync([]) > 0) { }
            check(NotebookTag.Groups(peer.NotebookMarks(peer.Open(notebook), 1)).SequenceEqual(groups),
                "sync preserves grouping, slide identity and version independently of row order");
        }
        finally { root.Delete(recursive: true); }
    }
}
