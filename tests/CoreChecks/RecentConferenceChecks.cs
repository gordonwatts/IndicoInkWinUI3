using IndicoInk.Core;

internal static class RecentConferenceChecks
{
    public static void Run(Conference a, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-recent").FullName;
        var folder = Path.Combine(root, "local");
        var b = a with { Url = "https://indico.example/event/272", Title = "B" };
        var c = a with { Url = "https://indico.example/event/273", Title = "C" };
        var pair = new SyncConnection(root, Guid.NewGuid());
        try
        {
            using (var db = new Library(folder))
            {
                db.Save(a);
                db.Save(b);
                check(db.Summaries(default).All(item => item.Opened == null),
                    "added conferences have no invented open history");
                db.Touch(a.Url);
                db.Touch(b.Url);
                var before = db.Summaries(default);
                db.Save(a with { Title = "Refreshed" });
                db.ConnectSync(pair);
                using var other = new Library(Path.Combine(root, "remote"));
                other.ConnectSync(pair);
                other.Save(c);
                other.Touch(c.Url);
                db.ImportSync(other.SyncOutbox(16).Select(file => (file.Id, file.Body!)).ToArray());
                var cards = db.Summaries(default);
                check(cards.Select(x => x.Url).SequenceEqual([b.Url, a.Url, c.Url])
                    && cards.Take(2).Select(x => x.Opened).SequenceEqual(before.Select(x => x.Opened))
                    && cards[1].Title == "Refreshed" && cards[2].Opened == null,
                    "refresh and incoming sync leave local recent conferences unchanged");
                db.Touch(c.Url);
                check(db.Summaries(default)[0] is { Title: "C", Opened: not null },
                    "first local open moves the synced conference to the top");
            }
            using var reopened = new Library(folder);
            check(reopened.Summaries(default).Select(x => x.Url).SequenceEqual([c.Url, b.Url, a.Url])
                && reopened.ConferenceHistory().Select(x => x.Url).SequenceEqual([c.Url, b.Url, a.Url]),
                "recent order survives restart in the Library and MCP");
            reopened.Touch(a.Url);
            check(reopened.Summaries(default)[0].Url == a.Url, "reopening moves a conference back to the top");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
