using IndicoInk.Core;

internal static class AgendaChangesChecks
{
    public static void Run(Action<bool, string> check)
    {
        var folder = Directory.CreateTempSubdirectory("agenda-changes-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            const string url = "https://indico.example/event/143";
            var one = new Talk("1", "Opening", "", "", "", "", "", "", [new("Slides", "https://example.org/1.pdf")]);
            var two = one with { Id = "2", Title = "Closing", Materials = [] };
            var initial = new Conference(url, "Event", "", "UTC", [one]);
            using (var db = new Library(folder.FullName))
            {
                db.SaveFetched(initial, false, now);
                var id = db.Open(new(url, one.Id, one.Materials[0].Url));
                db.Change(id, [new(1, null, new("mark", "#000000", 1, [new(.4f, .5f)], "saved"))]);
                check(db.LastAgendaChanges(url) == null, "initial import has no change summary");
                var removed = new List<string>();
                var changed = initial with { Talks = [one with { Room = "Hall" }, two] };
                var saved = db.SaveFetched(changed, true, now, removed);
                check(removed.Count == 0 && db.LastAgendaChanges(url) is { Added: ["Closing"], Edited: ["Opening"] },
                    "manual additions and edits update the summary silently");
                var reduced = initial with { Talks = [two] };
                var after = db.ApplyOpeningRefresh(saved, reduced, now.AddMinutes(1), removed)!;
                check(removed is ["Opening"] && after.Talks.Single(t => t.Id == "1") is { Archived: true, Materials.Count: 1 }
                    && db.Marks(id, 1).Single().Text == "saved", "automatic removal keeps slides and marks");
                removed.Clear();
                db.ApplyOpeningRefresh(after, reduced, now.AddMinutes(2), removed);
                db.SaveFetched(reduced, true, now.AddMinutes(3), removed);
                check(removed.Count == 0, "no repeated removal on manual or automatic refresh");
            }
            using (var db = new Library(folder.FullName))
            {
                check(db.LastAgendaChanges(url) is { Removed: ["Opening"], Added.Count: 0 } history
                    && history.Updated == now.AddMinutes(1), "last meaningful refresh survives no-ops and restart");
                var removed = new List<string>();
                db.ApplyOpeningRefresh(db.Get(url)!, initial with { Talks = [one, two] }, now.AddMinutes(4), removed);
                check(removed.Count == 0 && db.LastAgendaChanges(url) is { Restored: ["Opening"], Removed.Count: 0 },
                    "restoration silently replaces the summary");
                db.SaveFetched(initial, true, now.AddMinutes(5), removed);
                check(removed is ["Closing"], "manual removal reports only the newly missing talk");
                db.Delete(url);
                check(db.LastAgendaChanges(url) == null, "deleting an event removes its local change summary");
            }
        }
        finally { folder.Delete(true); }
    }
}
