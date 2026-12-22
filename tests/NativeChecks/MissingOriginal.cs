using IndicoInk;
using IndicoInk.Core;
using UglyToad.PdfPig.Writer;

internal static class MissingOriginal
{
    public static async Task Check(string folder, int count)
    {
        const string url = "https://indico.example/event/1";
        const string deck = "https://indico.example/slides.pdf";
        var book = new Book(url, "7", deck);
        var profile = Path.Combine(folder, "native");
        using (var db = new Library(profile))
        {
            db.Save(new(url, "Event", "", "UTC",
                [new("7", "Talk", "", "", "", "", "", "", [new("Slides", deck)])]));
            db.Select(book);
            var unverified = db.Open(book with { Version = Book.UnknownVersion });
            db.SaveView(unverified, new(Pages: 3));
            db.Change(unverified, [
                new(1, null, new("ink", "#111111", 2, [new(.2f, .5f)])),
                new(3, null, new("text", "#111111", 2, [new(.1f, .2f)], "Original"))
            ]);
        }
        using (var db = new Library(profile))
        {
            if (db.AnnotatedVersions(book).Single().Version != Book.UnknownVersion)
                throw new Exception("Missing original lost its version before download.");
            using var replacement = new PdfDocumentBuilder();
            for (int i = 0; i < count; i++)
                replacement.AddPage(600, 400).DrawRectangle(new(40, 40), 100, 100);
            var slides = new Slides(db, new Network(_ => null, new Response(replacement.Build())));
            var pdf = await Slides.Open(await slides.Fetch(book, new Material("Slides", deck), default));
            if (pdf.PageCount != count || db.Pages(db.Open(book)).Count != 0)
                throw new Exception("Unverified notes appeared on the replacement.");
            if (count == 2)
            {
                var id = db.Open(book);
                db.Change(id, [new(3, null, new("stale", "#111111", 1, [new(.2f, .3f)], "Stale"))]);
                if (db.Pages(id).Any(n => Slides.HasPage(pdf, n)) || !Slides.HasPage(pdf, 2)
                    || Slides.HasPage(pdf, 0) || db.Marks(id, 3).Single().Text != "Stale")
                    throw new Exception("The invalid page should be recoverable but outside navigation.");
            }
        }
        using var reopened = new Library(profile);
        var original = reopened.Open(book with { Version = Book.UnknownVersion });
        if (reopened.Marks(original, 1).Single().Id != "ink" ||
            reopened.Marks(original, 3).Single().Text != "Original" ||
            reopened.Marks(reopened.Open(book), 1).Count != 0)
            throw new Exception("Original annotations were lost or reassigned after restart.");
        Console.WriteLine($"PASS annotations without original PDF survive a {count}-page replacement and restart.");
    }

    private sealed class Response(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
    }
}
