using System.Text.Json;
using IndicoInk.Core;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

internal static class SearchChecks
{
    private record Match(string ConferenceUrl, string ConferenceTitle, string Id, string Title,
        string Speaker, string Session, DateOnly? Date, string Start, string Zone, bool Bookmarked, int Pages);

    public static async Task Run(McpClient client, Library desktop, string root, string url, CancellationToken ct)
    {
        const string other = "https://indico.example/event/10";
        const string opening = "2026-07-08 00:00:00";
        var original = desktop.Get(url)!;
        var first = original.Talks.Single(t => t.Id == "1") with { Start = opening };
        desktop.Save(original with { Talks = [first, original.Talks.Single(t => t.Id == "2")] });
        var session = first with { Speaker = "A. Rivera", Session = "Panel", Room = "Atrium", Keywords = "quarks" };
        var conference = desktop.Save(new(other, "Summer school", "", "Europe/Zurich", [
            session with { Id = "2" }, session,
            session with { Id = "sub/73", Title = "Physics", Start = "2026-07-09 23:59:59" },
            session with { Id = "3", Title = "Break", Start = "" }
        ]));
        desktop.Bookmark(other, "1", true);
        desktop.Bookmark(other, "2", true);
        var book = desktop.Open(new(other, "1", Book.Notebook));
        desktop.Change(book, [new(3, null, new("mark", "#000000", 1, [new(.4f, .5f)], "private"))]);

        async Task<string> Call(string name, object args, bool error = false)
        {
            var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args));
            var result = await client.CallToolAsync(name, input, cancellationToken: ct);
            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            if ((result.IsError == true) != error)
                throw new InvalidDataException($"{name}({args}): {text}");
            return text;
        }

        async Task<Match[]> Search(object args) =>
            JsonSerializer.Deserialize<Match[]>(await Call("search_talks", args))!;

        async Task Expect(object args, params string[] ids)
        {
            var results = await Search(args);
            if (!results.Select(r => r.Id).SequenceEqual(ids))
                throw new InvalidDataException($"Unexpected results for {args}: {string.Join(",", results.Select(r => r.Id))}");
        }

        var all = await Search(new { });
        (string, string)[] keys = [(other, "1"), (other, "2"), (url, "1"), (other, "sub/73"), (other, "3"), (url, "2")];
        if (!all.Select(m => (m.ConferenceUrl, m.Id)).SequenceEqual(keys)
            || all[2].Bookmarked || all[2].Pages != 2 || all[^1].Date != null)
            throw new InvalidDataException("Unstable ties, overlapping IDs or unscheduled talk data");
        var paged = new List<Match>();
        for (int offset = 0; offset <= all.Length; offset += 2)
        {
            desktop.Touch(offset == 2 ? url : other);
            paged.AddRange(await Search(new { offset, limit = 2 }));
        }
        if (!paged.SequenceEqual(all))
            throw new InvalidDataException("Paging changed with conference recency");

        await Expect(new { query = "  OpENing " }, "1", "2", "1");
        await Expect(new { query = "private" });
        foreach (var query in new[] { "PHYs", "riVera", "ANEL", "SUB/7", "TRiUM", "uaRk" })
        {
            var expected = AgendaQuery.Search(conference.Talks, query).Select(t => t.Id).Order();
            var scoped = await Search(new { query, conferenceUrl = other });
            if (scoped.Length == 0 || !scoped.Select(t => t.Id).Order().SequenceEqual(expected)
                || scoped.Any(m => m.ConferenceUrl != other))
                throw new InvalidDataException($"Desktop and MCP differ for {query}");
        }
        await Expect(new { conferenceUrl = url }, "1", "2");
        await Expect(new { bookmarkedOnly = true }, "1", "2");
        await Expect(new { annotatedOnly = true }, "1", "1", "2");
        await Expect(new { startDate = "2026-07-09" }, "sub/73");
        await Expect(new { endDate = "2026-07-08" }, "1", "2", "1");
        await Expect(new { startDate = "2026-07-09", endDate = "2026-07-09" }, "sub/73");
        await Expect(new { annotatedOnly = true, endDate = "2026-07-08", offset = 1, limit = 1 }, "1");
        var match = (await Search(new { query = "open", annotatedOnly = true, bookmarkedOnly = true,
            startDate = "2026-07-08", endDate = "2026-07-08" })).Single();
        if (match != new Match(other, "Summer school", "1", "Opening", "A. Rivera", "Panel",
                new DateOnly(2026, 7, 8), opening, conference.Zone, true, 1))
            throw new InvalidDataException("Combined filters or result metadata");
        var path = await Call("export_notes", new { url = match.ConferenceUrl, talkId = match.Id,
            markdownPath = Path.Combine(root, "search.md") });
        var markdown = File.ReadAllText(path);
        if (!markdown.Contains("Summer school") || !markdown.Contains("Opening") || !markdown.Contains("Note page 3"))
            throw new InvalidDataException("Search result exported the wrong notes");

        desktop.Save(conference with { Talks = conference.Talks.Where(t => t.Id != "1").ToList() });
        foreach (var tool in new[] { "search_talks", "list_talks" })
        {
            var json = tool == "search_talks"
                ? await Call(tool, new { conferenceUrl = other })
                : await Call(tool, new { url = other });
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.EnumerateArray().Single(t => t.GetProperty("Id").GetString() == "1")
                .GetProperty("RemovedFromAgenda").GetBoolean())
                throw new InvalidDataException($"Missing removal status in {tool}");
        }
        var archived = await Call("export_notes", new { url = other, talkId = "1",
            markdownPath = Path.Combine(root, "removed.md") });
        if (!File.ReadAllText(archived).Contains("Opening (removed from source agenda)"))
            throw new InvalidDataException("Missing removal status in Markdown");

        foreach (var invalid in new object[] { new { limit = 0 }, new { limit = 201 }, new { offset = -1 },
            new { startDate = "2026-02-29" }, new { endDate = "7/8/2026" },
            new { startDate = "2026-07-09", endDate = "2026-07-08" }, new { conferenceUrl = other + "/" } })
            await Call("search_talks", invalid, error: true);
        Console.WriteLine("PASS MCP search filters, shared metadata matching, stable paging, validation and scoped export.");
    }
}
