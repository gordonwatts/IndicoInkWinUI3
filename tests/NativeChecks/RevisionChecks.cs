using IndicoInk;
using IndicoInk.Core;
using UglyToad.PdfPig.Writer;

internal static class RevisionChecks
{
    internal static async Task Run(string temp)
    {
        var path = Path.Combine(temp, "revisions");
        using var db = new Library(path);
        var material = new Material("Slides", "https://indico.example/talk.pdf");
        var deck = new Book("https://indico.example/event/7", "1", material.Url);
        db.Save(new(deck.Event, "Revision", "", "UTC",
            [new(deck.Talk, "Talk", "", "", "", "", "", "", [material])]));
        string Fixture(params int[] offsets)
        {
            using var pdf = new PdfDocumentBuilder();
            foreach (var x in offsets)
                pdf.AddPage(600, 400).DrawRectangle(new(x, 24), 100, 100);
            var file = Path.Combine(path, Guid.NewGuid() + ".pdf");
            File.WriteAllBytes(file, pdf.Build());
            return file;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(db.CachePath(deck))!);
        var first = Fixture(10, 20, 30, 30, 40, 50);
        var original = await Library.PdfHash(first, default);
        db.BindCachedBook(deck, first, original);
        var source = db.Open(deck);
        Mark Ink() => new(Mark.NewId(), "#111111", 2, [new(.1f, .2f)]);
        foreach (int page in new[] { 1, 2, 3, 5, 6 })
            db.Change(source, [new(page, null, Ink())]);
        db.Change(source, [new(1, null, Ink() with { Text = "Recover me" })]);
        var next = Fixture(90, 10, 21, 30, 40, 40, 50);
        var digest = await Library.PdfHash(next, default);
        var matches = await SlideMatching.Compare(db.CachePath(deck), next, default);
        if (matches.Count != 2 || matches[1] != 2 || matches[6] != 7)
            throw new Exception("Expected unique identical pages only.");
        var target = db.Open(deck with { Version = digest });
        var existing = Ink();
        db.Change(target, [new(7, null, existing)]);
        var oldPath = db.CachePath(deck);
        var result = db.ReplaceSlides(deck, original, next, digest, matches);
        if (result.Copied != 1 || !result.Review.SequenceEqual([2, 3, 5, 6]) ||
            db.Marks(target, 2).Count != 2 || !db.Marks(target, 2).Any(m => m.Text == "Recover me")
            || db.Marks(target, 7).Single().Id != existing.Id || db.Marks(source, 1).Count != 2 ||
            !File.Exists(oldPath))
            throw new Exception("Revision transfer lost notes or guessed a match.");
        db.History(target, false);
        if (db.HasMarks(target, 2) || !db.HasMarks(source, 1)) throw new Exception("Undo modified the original.");

        var declined = Fixture(10);
        var third = await Library.PdfHash(declined, default);
        db.ReplaceSlides(deck, digest, declined, third, null);
        if (db.Pages(db.Open(deck)).Count != 0) throw new Exception("Transferred without consent.");
        var unused = db.CachePath(deck);
        try
        {
            await new Slides(db, new Network(_ => null, new Failure())).FetchTo(deck, material,
                Path.Combine(path, "failed.pdf"), default);
            throw new Exception("Expected network failure.");
        }
        catch (HttpRequestException) { }
        if (!File.Exists(unused) || db.CachedVersion(deck) != third || !File.Exists(oldPath))
            throw new Exception("Failed download displaced a saved revision.");
        foreach (int n in new[] { 0, 1, 2, 3 })
        {
            var prior = db.CachePath(deck);
            var selected = db.CachedVersion(deck)!;
            var notebook = db.Open(deck with { Deck = Book.Notebook });
            var reference = new SlideReference(deck.Deck, selected, 1);
            if (n == 1) db.Change(notebook, [new(n, null, Ink() with { Anchor = new(Guid.NewGuid(), reference) })]);
            if (n == 2 || n == 3)
            {
                db.Change(notebook, [new(n, null, Ink())]);
                if (n == 2) db.SetSlideLink(notebook, n, reference);
                else db.Reference(notebook, n, 1);
            }
            var revised = Fixture(100 + n);
            db.ReplaceSlides(deck, selected, revised, await Library.PdfHash(revised, default), null);
            if (File.Exists(prior) != (n > 0)) throw new Exception("Incorrect notebook retention " + n);
        }
        Console.WriteLine("PASS revision matching, transfer, undo, recovery, failed download and notebook retention.");
    }

    private sealed class Failure : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => throw new HttpRequestException("Offline");
    }
}
