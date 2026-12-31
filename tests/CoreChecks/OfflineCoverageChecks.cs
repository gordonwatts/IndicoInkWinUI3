using IndicoInk.Core;

internal static class OfflineCoverageChecks
{
    public static async Task Run(Conference ev, Book first, Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("IndicoInk-coverage");
        try
        {
            using var db = new Library(folder.FullName);
            var second = first with { Deck = ev.Url + "/second.pptx" };
            var third = first with { Deck = ev.Url + "/third.pdf" };
            var talk = ev.Talks[0] with
            {
                Materials = [new("First", first.Deck), new("Second", second.Deck), new("Third", third.Deck),
                    new("Link", ev.Url), new("Old", ev.Url + "/old.pdf", Archived: true)]
            };
            db.Save(ev with { Talks = [talk, talk with { Id = "old", Archived = true }] });
            (int, int) Coverage()
            {
                var card = db.Summaries(default).Single();
                return (card.Available, card.Presentations);
            }

            var fixture = Path.Combine(AppContext.BaseDirectory, "multi-page.pdf");
            var directory = Path.GetDirectoryName(db.CachePath(first))!;
            Directory.CreateDirectory(directory);
            File.Copy(fixture, Path.Combine(directory, "unrelated.pdf"));
            File.Copy(fixture, db.CachePath(second));
            var pending = Path.Combine(directory, "pending.pdf");
            File.Copy(fixture, pending);
            var original = await Library.PdfHash(pending, default);
            db.BindCachedBook(first, pending, original);
            var annotated = first with { Version = original };
            var mark = new Mark("s", "#111111", 2, [new(.2f, .4f)]);
            db.Change(db.Open(annotated), [new(1, null, mark)]);
            check(Coverage() == (2, 3), "coverage excludes archived talks, archived decks and unrelated files");

            File.Copy(fixture, pending);
            File.AppendAllText(pending, "\n% revised\n");
            db.BindCachedBook(first, pending, await Library.PdfHash(pending, default));
            check(Coverage() == (2, 3) && File.Exists(db.CachePath(annotated)),
                "replacing a presentation keeps its marked-up copy without double counting");
            File.Copy(fixture, db.CachePath(third));
            check(Coverage() == (3, 3), "new download completes coverage");
            File.Delete(db.CachePath(first));
            check(Coverage() == (2, 3), "older annotations cannot stand in for a missing current revision");
            File.WriteAllText(db.CachePath(third), "not a PDF");
            check(Coverage() == (1, 3), "invalid cached content is unavailable");
            db.Save(ev with { Talks = [] });
            check(Coverage() == (0, 0), "no current presentations after agenda removal");
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
