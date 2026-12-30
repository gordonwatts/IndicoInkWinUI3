using System.Text.Json;
using IndicoInk;
using IndicoInk.Core;

internal static class AgendaSourceChecks
{
    internal static async Task Run(string folder)
    {
        var url = new Uri("https://workshop.example/event/22/schedule?day=2");
        var parent = Links.Event(url.AbsoluteUri)!;
        var talk = new Talk("t1", "Physics", "private-speaker", "", "", "2026-06-03 09:00", "", "", []);
        var book = new Book(url.AbsoluteUri, talk.Id, Book.Notebook);
        using (var db = new Library(folder))
        {
            db.Save(new(parent.AbsoluteUri, "Indico", "", "", [talk]));
            db.Save(new(url.AbsoluteUri, "Workshop", "", "", [talk], Web: true));
            db.Bookmark(book.Event, talk.Id, true);
            db.Change(db.Open(book), [new(1, null, new Mark("note", "#000000", 2, [new(.2f, .3f)], "private-text"))]);
        }

        using var store = new Library(folder);
        var handler = new Capture();
        var saved = AgendaSource.Saved(store, url, parent)!;
        var ordinary = AgendaSource.Saved(store, new Uri(url, "other"), parent)!;
        if (saved.Url != book.Event || AgendaSource.Indicator(saved) != "AI-extracted agenda"
            || AgendaSource.RefreshLabel(saved) != "Refresh agenda using AI…"
            || ordinary.Url != parent.AbsoluteUri || AgendaSource.Indicator(ordinary) != ""
            || AgendaSource.RefreshLabel(ordinary) != "Refresh agenda")
            throw new Exception("Reopening the saved agenda misidentified its source or refresh action.");

        Task<Conference> Refresh(AgendaConsent choice) =>
            WebAgenda.ConfirmImport(url, new(), "test-only", new Network(_ => null, handler), saved,
                _ => Task.FromResult(choice), _ => throw new Exception("Unexpected opt-in."), default, handler);
        try
        {
            await Refresh(AgendaConsent.Cancel);
            throw new Exception("Refresh continued after cancellation.");
        }
        catch (OperationCanceledException) { }
        if (handler.Requests != 0 || store.Get(book.Event)?.Title != "Workshop"
            || !store.Bookmarks(book.Event).Contains(talk.Id)
            || store.Marks(store.Open(book), 1).Single().Text != "private-text")
            throw new Exception("Cancelled refresh contacted the network or changed saved data.");

        await Refresh(AgendaConsent.Send);
        using var request = JsonDocument.Parse(handler.Body);
        using var input = JsonDocument.Parse(request.RootElement.GetProperty("input").GetString()!);
        var prior = input.RootElement.GetProperty("prior").EnumerateArray().Single();
        if (handler.Requests != 2 || handler.Body.Contains("private-")
            || input.RootElement.GetProperty("source").GetString() != book.Event
            || prior.EnumerateObject().Count() != 3 || prior.GetProperty("Id").GetString() != talk.Id
            || prior.GetProperty("Title").GetString() != talk.Title || prior.GetProperty("Start").GetString() != talk.Start)
            throw new Exception("Unexpected saved information in agenda refresh.");
        Console.WriteLine("PASS saved agenda source labels, local reopening, cancellation and AI matching fields");
    }

    private sealed class Capture : HttpMessageHandler
    {
        internal int Requests;
        internal string Body = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (request.Method == HttpMethod.Get)
                return new() { Content = new StringContent("<html><body>Schedule</body></html>") };
            Body = await request.Content!.ReadAsStringAsync(ct);
            var text = """{"talks":[{"id":"t1","title":"Physics"}]}""";
            var output = new[] { new { content = new[] { new { type = "output_text", text } } } };
            return new() { Content = new StringContent(JsonSerializer.Serialize(new { output })) };
        }
    }
}
