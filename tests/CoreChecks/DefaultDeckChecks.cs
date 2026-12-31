using IndicoInk.Core;

internal static class DefaultDeckChecks
{
    internal static void Run(Conference conference, Talk talk, Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("IndicoInk-default-deck");
        var primary = talk.Materials.Single();
        var backup = new Material("Backup", "https://indico.example/backup.pdf");
        var ppt = new Material("Slides", "https://indico.example/deck.pptx");
        var old = new Material("Old", "https://indico.example/old.pdf", Archived: true);
        var multi = talk with { Materials = [old, ppt, primary, backup] };
        var empty = talk with { Id = "empty", Materials = [] };
        var url = conference.Url;
        try
        {
            using (var db = new Library(dir.FullName))
            {
                db.Save(conference with { Talks = [multi, empty] });
                check(db.Selection(url, talk.Id) == primary.Url && db.DefaultDeck(url, empty) == null,
                    "initial choice prefers the first current PDF and skips talks without slides");
                db.Open(new(url, talk.Id, backup.Url));
                multi = multi with { Materials = [backup, primary, ppt, old] };
                empty = empty with { Materials = [old, ppt] };
                db.Save(conference with { Talks = [multi, empty] });
                check(db.DefaultDeck(url, multi) == primary && db.Selection(url, empty.Id) == ppt.Url,
                    "browsing and reordering keep the initial default while newly attached decks get a default");
            }
            using (var db = new Library(dir.FullName))
            {
                check(db.DefaultDeck(url, multi) == primary, "initial default survives restart");
                db.Select(new(url, multi.Id, backup.Url));
                db.Open(new(url, multi.Id, primary.Url));
            }
            using (var db = new Library(dir.FullName))
            {
                check(db.DefaultDeck(url, multi) == backup, "explicit default survives browsing and restart");
                db.Select(new(url, multi.Id, ""));
                check(db.DefaultDeck(url, multi) == backup && db.Selection(url, multi.Id) == backup.Url,
                    "older libraries with an empty selection remember the automatic choice");
            }
        }
        finally { dir.Delete(true); }
    }
}
