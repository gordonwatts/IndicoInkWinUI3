using System.Text.Json;
using IndicoInk.Core;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

internal static class HistoryChecks
{
    private record Meeting(string Url, DateTimeOffset? lastOpened, DateTimeOffset? lastAnnotated);

    public static async Task Run(McpClient client, Library db, Conference template, CancellationToken ct)
    {
        async Task<Meeting[]> List(object args, bool invalid = false)
        {
            var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args));
            var result = await client.CallToolAsync("list_conferences", input, cancellationToken: ct);
            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            if ((result.IsError == true) != invalid)
                throw new InvalidDataException($"list_conferences({args}): {text}");
            return invalid ? [] : JsonSerializer.Deserialize<Meeting[]>(text)!;
        }

        if ((await List(new { })).Single() != new Meeting(template.Url, null, null))
            throw new InvalidDataException("An MCP add counted as an open or edit");
        var urls = Enumerable.Range(20, 7).Select(id => $"https://indico.example/event/{id}").ToArray();
        var ink = new Mark("ink", "#000000", 1, [new(.2f, .3f)]);
        foreach (var url in urls)
        {
            db.Save(template with { Url = url });
            db.Touch(url);
            db.Change(db.Open(new(url, "1", Book.Notebook)), [new(1, null, ink)]);
            if (url == urls[0])
            {
                // Simulate upgrading a library whose marks have no reliable timestamps.
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(db.Folder, "library.sqlite3"), Pooling = false
                }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TABLE event_activity";
                command.ExecuteNonQuery();
                var legacy = (await List(new { annotatedOnly = true })).Single();
                if (legacy != new Meeting(url, null, null))
                    throw new InvalidDataException("Legacy notes must remain discoverable with unknown times");
            }
            await Task.Delay(20, ct);
        }
        // Add a typed slide note on a different talk in the oldest tracked meeting.
        var slides = db.Open(new(urls[1], "2", "https://indico.example/talk.pdf"));
        db.Change(slides, [new(2, null, ink with { Text = "Follow up" })]);
        db.Touch(template.Url);
        db.Save(template with { Url = urls[3], Title = "Refreshed" });
        var recent = new { annotatedOnly = true, sortBy = "lastAnnotated", limit = 5 };
        var notes = await List(recent);
        if (!notes.Select(m => m.Url).SequenceEqual([urls[1], urls[6], urls[5], urls[4], urls[3]])
            || notes.Any(m => m.lastAnnotated?.Offset != TimeSpan.Zero))
            throw new InvalidDataException("Expected five distinct meetings in annotation order");
        var opened = await List(new { sortBy = "lastOpened", order = "desc", limit = 5 });
        if (!opened.Select(m => m.Url).SequenceEqual([template.Url, urls[6], urls[5], urls[4], urls[3]])
            || opened[0].lastOpened == null || opened[0].lastAnnotated != null
            || !(await List(recent)).SequenceEqual(notes))
            throw new InvalidDataException("Opening, refreshing or listing changed the wrong history");
        var oldest = await List(new { annotatedOnly = true, sortBy = "lastOpened", order = "asc" });
        if (oldest[0].Url != urls[1] || oldest[^1].Url != urls[0])
            throw new InvalidDataException("Oldest open first with unknown dates last");
        await List(new { sortBy = "other" }, invalid: true);
        await List(new { order = "sideways" }, invalid: true);
        await List(new { limit = 0 }, invalid: true);
        foreach (var url in urls)
            db.Delete(url);
        Console.WriteLine("PASS independent last-opened and annotation history, filtering, limits and upgrade.");
    }
}
