using System.Net;
using System.Text;
using IndicoInk.Core;
using Microsoft.Data.Sqlite;

internal static class PortChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-port-check").FullName;
        try
        {
            var path = Path.Combine(root, "indicoink-persistence.sqlite3");
            using (var old = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                old.Open();
                using var cmd = old.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE conferences(id,source_url,title,dates,last_opened_at);
                    CREATE TABLE talks(id,conference_id,contribution_id,contribution_url,title,speaker,session_title,starts_at,ends_at,room,bookmarked);
                    CREATE TABLE decks(id,conference_id,talk_id,source_url,display_name,mime_type,selected,kind);
                    CREATE TABLE slides(id,deck_id,slide_number);
                    CREATE TABLE annotations(id,deck_id,slide_id,kind,payload_json,created_at);
                    CREATE TABLE view_state(deck_id,current_slide_number);
                    INSERT INTO conferences VALUES('conference_a','https://indico.example/event/91','Workshop','2026-11-24',0);
                    INSERT INTO talks VALUES('talk_a','conference_a','7','https://indico.example/talk','Physics','A','Morning',0,1000,'Lab',1);
                    INSERT INTO talks VALUES('talk_b','conference_a','8','https://indico.example/other','Other','B','Morning',0,1000,'Lab',1);
                    INSERT INTO decks VALUES('deck_a','conference_a','talk_a','https://indico.example/slides.pdf','Slides','application/pdf',1,'pdf');
                    INSERT INTO decks VALUES('notebook_a','conference_a','talk_a','indicoink://notebook/talk_a','Notes','',0,'notebook');
                    INSERT INTO slides VALUES('slide_1','deck_a',1),('note_2','notebook_a',2);
                    INSERT INTO annotations VALUES('p','deck_a','slide_1','stroke','[{"x":0.1,"y":0.3,"pressure":0.7}]',0);
                    INSERT INTO annotations VALUES('n','notebook_a','note_2','text','{"x":0.1,"y":0.4,"width":0.4,"text":"Keep me"}',1);
                    """;
                cmd.ExecuteNonQuery();
            }
            var cache = Directory.CreateDirectory(Path.Combine(root, "deck-cache", "conference_a"));
            File.WriteAllText(Path.Combine(cache.FullName, "deck_a.pdf"), "%PDF-fixture");
            var original = File.ReadAllBytes(path);
            using (var destination = new Library(Path.Combine(root, "native")))
            {
                var stats = destination.ImportElectron(path, default);
                check(
                    stats == (1, 2, 1),
                    "read-only Electron migration includes cached PDF, stroke and notebook"
                );
                var ev = destination.Get("https://indico.example/event/91")!;
                var note = destination.Open(new(ev.Url, "7", Book.Notebook));
                check(
                    destination.Marks(note, 2).Single().Text == "Keep me"
                        && destination.View(note).Pages == 2
                        && destination.Bookmarks(ev.Url).SetEquals(["7", "8"]),
                    "notebook page, bookmarks and geometry migrate"
                );
                var edit = destination.Marks(note, 2).Single();
                destination.Change(note, [new(2, edit, null)]);
                destination.Bookmark(ev.Url, "7", false);
                destination.Bookmark(ev.Url, "8", false);
                check(
                    destination.ImportElectron(path, default).Marks == 0
                        && destination.Marks(note, 2).Count == 0
                        && destination.Bookmarks(ev.Url).Count == 0,
                    "repeat import preserves deleted notes and removed bookmarks, including deckless talks"
                );
            }
            // Simulate upgrading a library that predates the per-talk bookmark marker.
            using (var legacy = new SqliteConnection($"Data Source={Path.Combine(root, "native", "library.sqlite3")};Pooling=False"))
            {
                legacy.Open();
                using var remove = legacy.CreateCommand();
                remove.CommandText = "DELETE FROM imports WHERE marker='bookmark/7'";
                check(remove.ExecuteNonQuery() == 1, "bookmark state recorded once per imported talk");
            }
            using (var destination = new Library(Path.Combine(root, "native")))
            {
                var ev = destination.Get("https://indico.example/event/91")!;
                var note = destination.Open(new(ev.Url, "7", Book.Notebook));
                check(
                    destination.ImportElectron(path, default).Marks == 0
                        && !destination.HasMarks(note, 2)
                        && destination.Bookmarks(ev.Url).Count == 0,
                    "repeat import after restart preserves note and bookmark removals"
                );
                check(
                    File.ReadAllBytes(path).SequenceEqual(original),
                    "migration leaves the source database byte-identical"
                );
                destination.Delete(ev.Url);
                check(
                    destination.ImportElectron(path, default).Marks == 2
                        && destination.Bookmarks(ev.Url).SetEquals(["7", "8"]),
                    "deleted conference can be imported again"
                );
            }
            var handler = new ExtractionHandler();
            var source = new Uri("https://workshop.example/schedule");
            var prefs = new Preferences { Endpoint = "https://extract.example:8443/v1" };
            foreach (var previous in new Conference?[] { null, new(source.AbsoluteUri, "Event", "", "", [], true) })
            {
                string? prompt = null;
                try
                {
                    await WebAgenda.ConfirmImport(source, prefs, "test-only", new Network(_ => null, handler),
                        previous, message => { prompt = message; return Task.FromResult(false); }, default, handler);
                    throw new Exception("Cancelled import completed.");
                }
                catch (OperationCanceledException) { }
                check(handler.Requests == 0 && prompt != null
                    && prompt.Contains("https://extract.example:8443") && prompt.Contains("workshop.example")
                    && prompt.Contains("full source URL") && prompt.Contains("page text") && prompt.Contains("links")
                    && prompt.Contains("talk IDs, titles and start times") == (previous != null)
                    && !prompt.Contains("test-only"), $"cancelled {(previous == null ? "import" : "refresh")} discloses fields and sends nothing");
            }
            var result = await WebAgenda.ConfirmImport(
                new("https://workshop.example/schedule"),
                new(),
                "test-only",
                new Network(_ => null, handler),
                null,
                _ => Task.FromResult(true),
                default,
                handler
            );
            check(
                result.Web
                    && result.Talks.Single().Materials.Count == 1
                    && result.Talks.Single().Materials[0].IsSlide
                    && handler.UsedToken,
                "web extraction uses the configured endpoint and accepts only source links"
            );
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class ExtractionHandler : HttpMessageHandler
    {
        internal bool UsedToken;
        internal int Requests;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage req,
            CancellationToken ct
        )
        {
            Requests++;
            var payload =
                "<html><body>Test schedule <a href='/meeting.pdf'>slides</a></body></html>";
            if (req.Method == HttpMethod.Post)
            {
                UsedToken =
                    req.Headers.Authorization?.Parameter == "test-only"
                    && req.RequestUri!.AbsolutePath.EndsWith("/responses");
                var text =
                    """{"title":"Workshop","dates":"Tomorrow","talks":[{"title":"Physics","materials":[{"title":"PDF","url":"https://workshop.example/meeting.pdf"},{"title":"Invented","url":"https://elsewhere.example/unknown.pdf"}]}]}""";
                payload = System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        output = new[]
                        {
                            new { content = new[] { new { type = "output_text", text } } },
                        },
                    }
                );
            }
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8),
                }
            );
        }
    }
}
