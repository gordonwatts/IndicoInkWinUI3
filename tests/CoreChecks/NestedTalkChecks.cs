using IndicoInk.Core;

internal static class NestedTalkChecks
{
    public static void Run(Uri url, Action<bool, string> check)
    {
        var updated = Indico.Parse(url, """
            {"results":[{"title":"Workshop","contributions":[
              {"friendly_id":73,"title":"Main","material":[{"url":"/main.pdf"}]},
              {"friendly_id":1,"title":"Parent","subContributions":[
                {"db_id":73,"title":"Discussion","material":[{"url":"/discussion.pdf"}]},
                {"db_id":74,"title":"Other"}
              ]}
            ]}]}
            """);
        var main = updated.Talks.Single(t => t.Id == "73");
        var discussion = updated.Talks.Single(t => t.Id == "sub/73");
        var other = updated.Talks.Single(t => t.Id == "sub/74");
        check(updated.Talks.Count == 4 && main.Materials.Single().Url.EndsWith("/main.pdf")
            && discussion.Url.EndsWith("/contributions/73/"), "nested IDs preserve materials and remote URLs");
        var old = updated with { Talks = [
            main with { Materials = [.. main.Materials, .. discussion.Materials] },
            other with { Id = "74", PreviousId = null }
        ] };
        var root = Directory.CreateTempSubdirectory("IndicoInk-identity").FullName;
        var folder = Path.Combine(root, "left");
        var pair = new SyncConnection(root, Guid.NewGuid());
        var note = new Mark("note", "#000000", 1, [new(.3f, .4f)], "Legacy note");
        var deck = new Book(old.Url, "73", discussion.Materials.Single().Url, new string('a', 64));
        var owner = deck with { Talk = discussion.Id };
        long Notebook(Library lib, string talk) => lib.Open(new(old.Url, talk, Book.Notebook));
        try
        {
            using var right = new Library(Path.Combine(root, "right"));
            right.ConnectSync(pair);
            using (var left = new Library(folder))
            {
                left.Save(old);
                left.Bookmark(old.Url, "73", true);
                left.Bookmark(old.Url, "74", true);
                left.Change(Notebook(left, "73"), [new(1, null, note)]);
                left.Change(Notebook(left, "74"), [new(1, null, note)]);
                left.Change(left.Open(deck), [new(3, null, note)]);
                left.ConnectSync(pair);
                Deliver(left, right);
                var saved = left.Save(updated);
                check(saved.Talks.Count == 4 && saved.Talks.Single(t => t.Id == "73").Materials.Count == 1,
                    "refresh separates previously merged contributions and their materials");
                Deliver(left, right);
                foreach (var lib in new[] { left, right })
                {
                    check(lib.Bookmarks(old.Url).SetEquals(["73", "sub/73", "sub/74"])
                        && lib.Marks(Notebook(lib, "sub/74"), 1).Single().Text == note.Text
                        && !lib.HasMarks(Notebook(lib, "74"), 1), "noncolliding nested notes and bookmark migrate once");
                    check(lib.Marks(Notebook(lib, "73"), 1).Count == 1
                        && lib.Marks(Notebook(lib, "sub/73"), 1).Count == 1
                        && lib.Marks(lib.Open(owner), 3).Single().Text == note.Text
                        && !lib.HasMarks(lib.Open(deck), 3), "ambiguous notes copy and deck-specific marks move");
                }
                right.Bookmark(old.Url, "sub/73", false);
                right.Change(Notebook(right, "sub/73"), [new(1, note, null)]);
                Deliver(right, left);
            }
            using var reopened = new Library(folder);
            reopened.Save(updated);
            Deliver(reopened, right);
            foreach (var lib in new[] { reopened, right })
                check(lib.Bookmarks(old.Url).SetEquals(["73", "sub/74"])
                    && lib.Marks(Notebook(lib, "73"), 1).Single().Text == note.Text
                    && !lib.HasMarks(Notebook(lib, "sub/73"), 1)
                    && lib.Marks(lib.Open(owner), 3).Count == 1,
                    "nested cleanup survives restart, refresh and duplicate delivery");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void Deliver(Library from, Library to)
    {
        while (from.PendingSync > 0)
        {
            var files = from.SyncOutbox(16);
            if (files.Count == 0) throw new Exception("Sync stalled");
            var batch = files.Select(f => (f.Id, f.Body!)).Reverse().ToArray();
            to.ImportSync(batch);
            to.ImportSync(batch);
            foreach (var f in files)
                from.PublishedSync(f.Id);
        }
        while (to.ImportSync([]) > 0) { }
    }
}
