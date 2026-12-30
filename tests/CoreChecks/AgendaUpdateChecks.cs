using IndicoInk.Core;

internal static class AgendaUpdateChecks
{
    private const string Export = """
        {"results":[{"id":7,"title":"Updated","timezone":"America/New_York",
          "startDate":{"date":"2026-06-05"},"endDate":{"date":"2026-06-09","time":"17:00:00"}}]}
        """;

    private sealed class Replies : HttpMessageHandler
    {
        public int Calls;
        public bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.RequestUri?.AbsolutePath != "/export/event/7.json") throw new Exception("Unexpected request");
            if (Offline) throw new HttpRequestException("Offline");
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Export) });
        }
    }

    public static async Task Run(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("agenda-update-");
        try
        {
            var uri = new Uri("https://indico.example/event/7");
            var url = uri.AbsoluteUri;
            var handler = new Replies();
            var network = new Network(_ => null, handler);
            var end = new DateTimeOffset(2026, 6, 9, 21, 0, 0, TimeSpan.Zero);
            var source = Indico.Parse(uri, Export);
            check(source.FetchedEnd == end, "conference end uses the event time zone, including summer time");
            using (var db = new Library(folder.FullName))
            {
                db.Save(source with { Title = "Cached" });
                check(db.LastAgendaUpdate(url).Age(end) == "Last update unknown.", "legacy opens do not invent a fetch time");
                async Task Open(DateTimeOffset now)
                {
                    var cached = db.Get(url)!;
                    db.Touch(url);
                    if (await db.LastAgendaUpdate(url).OnOpen(cached, network, default) is { } next)
                        db.ApplyOpeningRefresh(cached, next, now);
                }
                await Open(end.AddDays(-8));
                check(db.Get(url)!.Title == "Updated" && handler.Calls == 1, "pre-event open updates the cache");
                await Open(end.AddMinutes(-1));
                handler.Offline = true;
                try { await Open(end.AddDays(2)); throw new Exception("Expected offline failure"); }
                catch (HttpRequestException) { }
                var update = db.LastAgendaUpdate(url);
                check(!update.Final && db.Get(url)!.Title == "Updated" && update.Age(end.AddDays(3)) == "Last updated 3 days ago.",
                    "offline post-event open keeps the schedule and the age of the in-event refresh");
                handler.Offline = false;
                await Open(end.AddDays(4));
                check(handler.Calls == 4 && db.LastAgendaUpdate(url).Final, "unchanged post-event success stops refreshes");
            }
            using (var db = new Library(folder.FullName))
            {
                var saved = db.Get(url)!;
                db.Touch(url);
                check(await db.LastAgendaUpdate(url).OnOpen(saved, network, default) == null && handler.Calls == 4,
                    "reopening after restart does not request a completed agenda");
                db.SaveFetched(await network.Event(uri, default), true, end.AddDays(5));
                check(handler.Calls == 5 && db.LastAgendaUpdate(url).Age(end.AddDays(6)) == "Last updated 1 day ago.",
                    "manual refresh remains available and updates the tooltip");
                check(await default(AgendaUpdate).OnOpen(saved with { Web = true }, network, default) == null && handler.Calls == 5,
                    "AI agendas never refresh on opening even at a recognized event URL");
                db.Delete(url);
                db.ApplyOpeningRefresh(saved, source, end.AddDays(7));
                check(db.Get(url) == null && db.LastAgendaUpdate(url).Fetched == null, "late results cannot resurrect deleted agendas");
            }
        }
        finally { folder.Delete(true); }
    }
}
