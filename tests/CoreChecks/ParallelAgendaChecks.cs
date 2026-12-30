using System.Net;
using System.Text.Json;
using IndicoInk.Core;

internal static class ParallelAgendaChecks
{
    private const string Page = "https://workshop.example/schedule";
    private const string A = "https://workshop.example/a";
    private const string B = "https://workshop.example/b";
    private const string Pdf = "https://workshop.example/common.pdf";

    private sealed class Extractor(bool reversed, string priorId, string room) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = $"<a href='{A}'>A</a><a href='{B}'>B</a><a href='{Pdf}'>PDF</a>";
            if (request.Method == HttpMethod.Post)
            {
                object Talk(string url, string place) => new
                {
                    id = priorId, title = "Discussion", start = "2026-11-01 09:00",
                    url, room = place, materials = new[] { new { title = "Slides", url = Pdf } }
                };
                var talks = new[] { Talk(A, room), Talk(B, "B") };
                if (reversed) Array.Reverse(talks);
                var text = JsonSerializer.Serialize(new { title = "Meeting", talks });
                body = JsonSerializer.Serialize(new
                {
                    output = new[] { new { content = new[] { new { type = "output_text", text } } } }
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static Task<Conference> Import(Conference? old, bool reverse, string room = "A")
    {
        var handler = new Extractor(reverse, old?.Talks.First().Id ?? "new", room);
        return WebAgenda.Import(new(Page), new(), "test", new Network(_ => null, handler), old, default, handler);
    }

    public static async Task Run(Action<bool, string> check)
    {
        SplitCopiesChecks.Run(check);
        var initial = await Import(null, false);
        var reversed = await Import(null, true);
        check(initial.Talks.Count == 2 && initial.Talks.Select(t => t.Id).Distinct().Count() == 2
            && initial.Talks.Select(t => t.Id).SequenceEqual(reversed.Talks.Select(t => t.Id).Reverse()),
            "parallel webpage talks survive reversed extraction order and duplicate suggestions");
        foreach (bool ambiguous in new[] { false, true })
        {
            var saved = initial.Talks.First() with
            {
                Id = Links.Hash("Discussion|2026-11-01 09:00|"),
                Room = ambiguous ? "" : "A", Url = ambiguous ? Page : A
            };
            var old = initial with { Talks = [saved] };
            var root = Directory.CreateTempSubdirectory("IndicoInk-parallel").FullName;
            var folder = Path.Combine(root, "left");
            var pair = new SyncConnection(root, Guid.NewGuid());
            var note = new Mark("n", "#111111", 1, [new(.25f, .5f)], "Legacy");
            Book Slide(string talk) => new(Page, talk, Pdf, new string('c', 64));
            long Notebook(Library db, string talk) => db.Open(new(Page, talk, Book.Notebook));
            try
            {
                using var right = new Library(Path.Combine(root, "right"));
                right.ConnectSync(pair);
                string other;
                using (var left = new Library(folder))
                {
                    left.Save(old);
                    left.Bookmark(Page, saved.Id, true);
                    left.Change(Notebook(left, saved.Id), [new(1, null, note)]);
                    left.Change(left.Open(Slide(saved.Id)), [new(3, null, note)]);
                    left.ConnectSync(pair);
                    Deliver(left, right);
                    var refreshed = left.Save(await Import(old, true, "Moved"));
                    other = refreshed.Talks.Single(t => t.Url == B).Id;
                    check(refreshed.Talks.Single(t => t.Url == A).Id == saved.Id && other != saved.Id,
                        "a unique contribution URL survives a room change");
                    Deliver(left, right);
                    foreach (var db in new[] { left, right })
                        check(db.Bookmarks(Page).Contains(other) == ambiguous
                            && db.Marks(Notebook(db, other), 1).Count == (ambiguous ? 1 : 0)
                            && db.Marks(db.Open(Slide(other)), 3).Count == (ambiguous ? 1 : 0),
                            "only ambiguous entries duplicate notebooks, bookmarks and versioned slides");
                    if (ambiguous)
                    {
                        right.Bookmark(Page, other, false);
                        right.Change(Notebook(right, other), [new(1, note, note with { Text = "Edited" })]);
                        right.Change(right.Open(Slide(other)), [new(3, note, null)]);
                        Deliver(right, left);
                    }
                }
                using var again = new Library(folder);
                again.Save(await Import(again.Get(Page), false, "Moved"));
                Deliver(again, right);
                foreach (var db in new[] { again, right })
                    check(db.Get(Page)!.Talks.Single(t => t.Url == B).Id == other
                        && db.Bookmarks(Page).SetEquals([saved.Id])
                        && db.Marks(Notebook(db, saved.Id), 1).Single().Text == "Legacy"
                        && db.Marks(Notebook(db, other), 1).SingleOrDefault()?.Text == (ambiguous ? "Edited" : null)
                        && db.Marks(db.Open(Slide(saved.Id)), 3).Count == 1
                        && !db.HasMarks(db.Open(Slide(other)), 3),
                        "parallel talk cleanup survives refresh, restart and duplicate sync");
            }
            finally
            {
                Directory.Delete(root, true);
            }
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
