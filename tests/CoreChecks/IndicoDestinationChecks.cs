using IndicoInk.Core;

internal static class IndicoDestinationChecks
{
    public static void Run(Action<bool, string> check)
    {
        const string root = "https://indico.example/event/42";
        const string contribution = root + "/contributions/5/";
        var deck = new Material("Slides", contribution + "attachments/3/4/lecture.pdf");
        var first = new Talk("5", "First", "", "", "", "2026-04-07 11:00", "", root + "/contributions/22/", []);
        var second = first with { Id = "2", Start = "2026-04-08 10:00", Url = contribution,
            Materials = [deck, new("Other deck", root + "/attachments/12/lecture.pdf")] };
        var original = new Conference(root, "Workshop", "", "UTC", [first, second]);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var db = new Library(directory.FullName);
            db.Save(original);
            foreach (var ev in new[] { original, db.Get(root)! })
            {
                IndicoDestination Target(string url) => IndicoDestination.Resolve(ev, new Uri(url));
                var talk = Target(contribution.TrimEnd('/') + "?view=agenda");
                check(talk.Talk is { Id: "2", Day: "2026-04-08" } && talk.Deck == null,
                    "day-two contribution resolves by remote URL even if a different talk has that local ID");
                check(Target(deck.Url + "#page=1") is { Talk.Id: "2", Deck: { } hit } && hit == deck,
                    "deck URL identifies the specific slide deck even when filenames repeat");
                check(Target(contribution + "attachments/other.pdf") is { Talk: null, Deck: null, Notice: not null }
                    && Target(root + "/contributions/404/").Notice != null,
                    "unavailable slide and talk links explain the agenda fallback");
                check(Target(root + "/timetable/") == new IndicoDestination() && Target(root) == new IndicoDestination(),
                    "ordinary conference and timetable links keep agenda navigation");
            }
            var ambiguous = original with { Talks = [first with { Materials = [deck], Url = contribution }, second] };
            check(IndicoDestination.Resolve(ambiguous, new(deck.Url)) is { Talk: null, Deck: null, Notice: not null }
                && IndicoDestination.Resolve(ambiguous, new(contribution)).Notice != null,
                "shared decks and duplicate talk URLs never guess a destination");
        }
        finally { directory.Delete(true); }
    }
}
