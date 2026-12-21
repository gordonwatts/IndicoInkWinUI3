using IndicoInk;
using IndicoInk.Core;
using Microsoft.Data.Sqlite;
using UglyToad.PdfPig.Writer;

internal static class MissingOriginal
{
    public static async Task Check(string folder, int count)
    {
        const string url = "https://indico.example/event/1";
        const string deck = "https://indico.example/slides.pdf";
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "old.sqlite3");
        using (var old = new SqliteConnection($"Data Source={source};Pooling=False"))
        {
            old.Open();
            using var command = old.CreateCommand();
            command.CommandText = """
                CREATE TABLE conferences(id,source_url,title,dates,last_opened_at);
                CREATE TABLE talks(id,conference_id,contribution_id,contribution_url,title,speaker,session_title,starts_at,ends_at,room,bookmarked);
                CREATE TABLE decks(id,conference_id,talk_id,source_url,display_name,mime_type,selected,kind);
                CREATE TABLE slides(id,deck_id,slide_number);
                CREATE TABLE annotations(id,deck_id,slide_id,kind,payload_json,created_at);
                CREATE TABLE view_state(deck_id,current_slide_number);
                INSERT INTO conferences VALUES('c','https://indico.example/event/1','Event','',0);
                INSERT INTO talks VALUES('t','c','7','','Talk','','',0,0,'',0);
                INSERT INTO decks VALUES('d','c','t','https://indico.example/slides.pdf','Slides','application/pdf',1,'pdf');
                INSERT INTO slides VALUES('a','d',1),('b','d',3);
                INSERT INTO annotations VALUES('ink','d','a','stroke','[{"x":0.2,"y":0.5}]',0);
                INSERT INTO annotations VALUES('text','d','b','text','{"x":0.1,"y":0.2,"text":"Original"}',1);
                """;
            command.ExecuteNonQuery();
        }
        var book = new Book(url, "7", deck);
        var profile = Path.Combine(folder, "native");
        using (var db = new Library(profile))
        {
            db.ImportElectron(source, default);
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
        Console.WriteLine($"PASS unknown Electron annotations survive a {count}-page replacement and restart.");
    }

    private sealed class Response(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
    }
}
