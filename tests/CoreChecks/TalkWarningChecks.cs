using IndicoInk.Core;

internal static class TalkWarningChecks
{
    internal static void Run(string root, Conference source, SyncConnection connection, Action<bool, string> check)
    {
        var talk = source.Talks.First() with { Id = "same", Title = "First talk" };
        var other = talk with { Id = "other", Title = "Other talk" };
        var first = source with { Title = "First conference", Talks = [talk, other] };
        var second = source with
        {
            Url = "https://example.org/event/9999/", Title = "Second conference",
            Talks = [talk with { Title = "Second talk" }, other],
        };
        using var db = new Library(Path.Combine(root, "talk-warnings"));
        db.Save(first);
        db.Save(second);
        db.ConnectSync(connection with { Paused = true });
        var a = db.Open(new(first.Url, talk.Id, Book.Notebook));
        var b = db.Open(new(second.Url, talk.Id, "https://example.org/slides.pdf", Book.UnknownVersion));
        var limit = new Mark(Mark.NewId(), "#111111", 2, [new(.2f, .2f)], new string('x', 65536));
        var longNote = limit with { Id = Mark.NewId(), Text = "A" + limit.Text };
        db.Change(a, [new(1, null, limit), new(2, null, longNote)]);
        var warning = db.LocalOnlyTalks().Single();
        check(warning.Event == first.Url && warning.Talk == talk.Id && warning.ConferenceTitle == first.Title
            && warning.TalkTitle == talk.Title && warning.Details.Contains("notebook page 2")
            && warning.Details.Contains("65,536") && warning.Details.Contains("split")
            && db.LocalOnlyChanges(first.Url, talk.Id).Count == 1
            && db.LocalOnlyChanges(first.Url, other.Id).Count == 0
            && db.LocalOnlyChanges(second.Url, talk.Id).Count == 0,
            "paused warnings distinguish 65,536 and 65,537 characters and match both event and talk");
        var another = longNote with { Id = Mark.NewId(), Text = "B" + limit.Text };
        db.Change(a, [new(3, null, another)]);
        db.Change(b, [new(5, null, longNote)]);
        db.Setting("folderSync", connection);
        db.SyncOutbox(8);
        var entries = db.LocalOnlyTalks().ToList();
        check(entries.Count == 2 && entries.All(e => db.Get(e.Event)!.Talks.Single(t => t.Id == e.Talk).Title == e.TalkTitle)
            && entries.Single(e => e.Event == second.Url).Details.Contains("slide 5")
            && db.Marks(b, 5).Single().Text == longNote.Text,
            "Settings groups by saved talk destination and preserves slide details and local text");
        db.Change(a, [new(2, longNote, longNote with { Text = "fixed" })]);
        check(db.LocalOnlyChanges(first.Url, talk.Id).Single().Location.Contains("notebook page 3"),
            "fixing one note leaves its sibling visible");
        db.Change(a, [new(3, another, null)]);
        check(db.LocalOnlyTalks().Single().Event == second.Url, "corrections clear each talk independently");
        db.Change(b, [new(5, longNote, longNote with { Text = limit.Text })]);
        check(!db.LocalOnlyTalks().Any(), "the last repair removes all talk warnings before publication");
    }
}
