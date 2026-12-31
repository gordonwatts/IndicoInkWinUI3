using IndicoInk;
using IndicoInk.Core;

internal static class DownloadScopeChecks
{
    public static async Task Run(Library db, string uri, Talk talk, Material deck)
    {
        var sized = Indico.Parse(new Uri(uri), """
            {"results":[{"title":"Workshop","contributions":[{"id":"2","title":"Day one",
            "material":[{"url":"https://indico.example/b.pdf","size":500000}]}]}]}
            """).Talks.Single().Materials.Single();
        if (sized.SizeBytes != 500000) throw new Exception("Attachment byte count was lost.");
        var ev = new Conference(uri, "Workshop", "", "UTC", [
            talk with { Start = "2026-05-01 09:00" },
            talk with { Id = "2", Start = "2026-04-30 23:00", Materials = [sized, deck with { Archived = true }] },
            talk with { Id = "3", Start = "2026-05-02 12:00" },
        ]);
        var display = ev.Talks.Select(t => t.Id == "2" ? t with { Start = "2026-05-01 01:00" } : t).ToList();
        var visible = AgendaQuery.Select(display, "Agenda", "2026-05-01", "Bookmarked", "", new HashSet<string> { "2", "3" }, []);
        var choices = DownloadBatch.Choices(ev, display, "2026-05-01", visible, db.AvailableOffline);
        if (!choices.Select(c => c.Total).SequenceEqual([3, 2, 1])
            || !choices.Select(c => c.Available).SequenceEqual([1, 1, 0])
            || !choices[0].Summary.Contains("other sizes unknown")
            || !choices[1].Summary.Contains("500 KB"))
            throw new Exception("Scope counts or remaining size do not match the displayed agenda.");
        string[][] expected = [["2", "3"], ["2"], ["2"]];
        for (int i = 0; i < choices.Length; i++)
        {
            List<string> requests = [];
            await choices[i].Attempt(job =>
            {
                requests.Add(job.Talk.Id);
                return Task.CompletedTask;
            }, _ => { }, default);
            if (!requests.SequenceEqual(expected[i]))
                throw new Exception("Wrong download requests for scope " + i);
        }
        Console.WriteLine("PASS conference, display-day and filtered downloads skip cached and archived decks.");
    }
}
