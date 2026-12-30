using IndicoInk;
using IndicoInk.Core;

internal static class BuildVisibilityChecks
{
    internal static void Run(string temp)
    {
        var marks = new HashSet<int> { 2 };
        var filter = new BuildFilter(false, new HashSet<int> { 2, 3, 4 }, marks);
        var pages = Enumerable.Range(1, 6);
        if (!pages.Where(n => !filter.Hidden(n, 1)).SequenceEqual([1, 2, 5, 6]))
            throw new Exception("Annotated or completed slide hidden.");
        if (!pages.Where(n => !filter.Hidden(n, 4)).SequenceEqual([1, 2, 4, 5, 6])
            || !filter.Hidden(4, 5))
            throw new Exception("Exact build reveal leaked into later navigation.");
        if (pages.Any(n => (filter with { ShowAll = true }).Hidden(n, 1)))
            throw new Exception("Show builds left a hidden slide.");

        var folder = Path.Combine(temp, "build-preferences");
        const string url = "https://indico.example/event/9";
        var first = new Book(url, "t", url + "/a.pdf");
        var second = first with { Deck = url + "/b.pdf" };
        using (var db = new Library(folder))
        {
            var talk = new Talk("t", "Workshop", "", "", "", "", "", url,
                [new("A", first.Deck), new("B", second.Deck)]);
            db.Save(new(url, "Workshop", "", "UTC", [talk]));
            db.SaveView(db.Open(first), new(4, ShowBuilds: true));
            db.SaveView(db.Open(second), new(5));
        }
        using (var db = new Library(folder))
        {
            if (db.View(db.Open(first)) is not { ShowBuilds: true, Page: 4 }
                || db.View(db.Open(second)) is not { ShowBuilds: false, Page: 5 })
                throw new Exception("Build visibility did not reopen independently per PDF.");
        }
        Console.WriteLine("PASS exact build reveal, annotated pages and per-PDF visibility after reopen.");
    }
}
