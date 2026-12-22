using IndicoInk.Core;

internal static class AgendaQueryChecks
{
    public static void Run(Action<bool, string> check)
    {
        // Convert from a fixed offset to test the day boundary independently of the host.
        string Local(int minute) => new DateTimeOffset(2026, 7, 8, 7, 0, 0, TimeSpan.Zero).AddMinutes(minute)
            .ToOffset(TimeSpan.FromHours(-7)).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var first = new Talk("sub/73", "Photon tracking", "A. Rivera", "Detectors", "Auditorium",
            Local(0), "", "", [new("Slides", "https://example.org/result.pdf")], "calorimeter");
        var previous = new Talk("y", "Opening", "", "", "", Local(-1), "", "", []);
        var tied = new Talk("z", "Alpha", "", "", "", Local(0), "", "", [new("notes.txt", "")]);
        var later = tied with { Id = "b", Title = "After", Start = Local(5) };
        List<Talk> talks = [later, first, tied, previous, tied with { Id = "a", Archived = true }];
        HashSet<string> bookmarks = ["y", "z"];
        HashSet<string> annotated = ["y", "a", "b", "missing"];
        void Expect(string list, string expected, string filter = "All", string text = "", string day = "2026-07-08")
        {
            var results = AgendaQuery.Select(talks, list, day, filter, text, bookmarks, annotated);
            var actual = string.Join(",", results.Select(t => t.Id));
            check(actual == expected, $"{list} {day} {filter} '{text}' expected [{expected}] got [{actual}]");
        }

        Expect("Agenda", "z,a,sub/73,b", text: "ignored");
        Expect("Agenda", "y", day: "2026-07-07");
        Expect("Agenda", "", day: "2026-07-09");
        Expect("Agenda", "z", "Bookmarked");
        Expect("Agenda", "a,b", "Annotated");
        Expect("Agenda", "sub/73", "Slides available");
        Expect("Annotated", "y,a,b", "Bookmarked");
        Expect("Bookmarks", "y,z", "Annotated");
        bookmarks.Remove("z");
        bookmarks.Add(first.Id);
        Expect("Bookmarks", "y,sub/73");
        Expect("Agenda", "sub/73", "Bookmarked");
        Expect("Search", "y,z,a,sub/73,b", "Annotated", "   ");
        foreach (var term in new[] { "HoToN", "RiVeR", "ECTOR", "SUB/7", "UDITOR", "METER" })
            Expect("Search", "sub/73", text: $"  {term}  ");
        Expect("Search", "", text: "absent");
        talks.Remove(previous);
        talks[0] = later with { Title = "Photon", Start = Local(0) };
        annotated.Add(first.Id);
        Expect("Search", "b,sub/73", text: "photon");
        Expect("Bookmarks", "sub/73");
        Expect("Annotated", "a,b,sub/73");
    }
}
