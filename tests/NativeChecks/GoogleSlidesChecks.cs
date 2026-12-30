using IndicoInk;
using IndicoInk.Core;

internal static class GoogleSlidesChecks
{
    internal static async Task Run(string temp, byte[] pdf)
    {
        using var db = new Library(Path.Combine(temp, "google"));
        const string original = "https://docs.google.com/presentation/d/abc/edit?usp=sharing#slide=id.g42";
        var material = new Material("Original", original);
        var book = new Book("https://indico.example/event/42", "talk", original);
        db.Save(new(book.Event, "Workshop", "", "UTC", [
            new(book.Talk, "Talk", "", "", "", "", "", "", [material])
        ]));
        var messages = new List<string>();
        var handler = new GoogleExport(pdf);
        var slides = new Slides(db, new Network(_ => null, handler)) { Report = messages.Add };
        var path = await slides.Fetch(book, material, default);
        var saved = db.Get(book.Event)!.Talks.Single().Materials.Single();
        if (Links.BrowserAddress(saved.Url)?.AbsoluteUri != original || !saved.IsGoogle ||
            (await Slides.Open(path)).PageCount != 3)
            throw new Exception("The original Google Slides link or PDF snapshot was lost.");
        if (await slides.Fetch(book, saved, default) != path || handler.Count != 1 ||
            !messages.SequenceEqual(["Downloading a PDF copy from Google Slides…"]))
            throw new Exception("Opening a cached snapshot started another download.");

        var candidate = await slides.FetchTo(book, saved, Path.Combine(db.Folder, "updated.pdf"), default);
        if (handler.Count != 2 || messages.Count != 2 || messages[1] != messages[0] ||
            await Library.PdfHash(candidate, default) == await Library.PdfHash(path, default) ||
            !File.ReadAllBytes(path).SequenceEqual(pdf))
            throw new Exception("Checking for updates must detect new bytes without replacing the original.");
        Console.WriteLine("PASS Google Slides original link, PDF download, cached reopen and revision check.");
    }

    private sealed class GoogleExport(byte[] pdf) : HttpMessageHandler
    {
        internal int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri?.AbsoluteUri != "https://docs.google.com/presentation/d/abc/export/pdf")
                throw new Exception("Expected the Google Slides PDF export endpoint.");
            byte[] bytes = ++Count == 1 ? pdf : [.. pdf, 10];
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes)
            });
        }
    }
}
