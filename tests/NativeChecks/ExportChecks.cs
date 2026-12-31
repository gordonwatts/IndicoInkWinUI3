using IndicoInk;
using IndicoInk.Core;
using System.Text.RegularExpressions;

internal static class ExportChecks
{
    internal static async Task Run(string root)
    {
        const string url = "https://example.org/event/23";
        var deck = new Material("Slides", url + "/slides.pdf");
        var a = new Talk("a", "Selected", "", "", "", "2026-01-01 10:00", "", url + "/a", [deck]);
        var b = a with { Id = "b", Title = "Removed", Archived = true };
        var c = a with { Id = "c", Title = "Tomorrow", Start = "2026-01-02 09:00" };
        var ev = new Conference(url, "Fixture", "", "UTC", [a, b, c]);
        var folder = Path.Combine(root, "export-choices");
        var path = Path.Combine(folder, "out.md");
        var exclusions = new ExportContents(false, false, false, false);
        using (var db = new Library(folder))
        {
            db.Save(ev);
            db.Bookmark(url, a.Id, true);
            void Add(Book book, int page = 1) =>
                db.Change(db.Open(book), [new(page, null, new("mark", "#111111", 2, [new(.3f, .3f)], "Ink"))]);

            var book = new Book(url, a.Id, deck.Url);
            var pdf = Path.Combine(AppContext.BaseDirectory, "multi-page.pdf");
            Directory.CreateDirectory(Path.GetDirectoryName(db.CachePath(book))!);
            db.BindCachedBook(book, pdf, await Library.PdfHash(pdf, default), adoptLegacy: true);
            Add(book);
            Add(book with { Version = new string('a', 64) }, 2);
            Add(new(url, b.Id, Book.Notebook));
            Add(new(url, c.Id, deck.Url));
            var books = await NotesExport.Read(db, ev, null, default);
            var day = ev.Talks.Where(t => t.Day == a.Day);
            var visible = AgendaQuery.Select(ev.Talks, "Agenda", a.Day, "Bookmarked", "", db.Bookmarks(url), db.Counts(url).Keys);
            async Task<string> Check(IEnumerable<Talk> scope, ExportContents options, int talks, int slides, int pages, int missing)
            {
                var plan = NotesExport.Select(books, scope, options);
                if ((plan.Talks, plan.SlidesCount, plan.NotebookPages, plan.Missing) != (talks, slides, pages, missing))
                    throw new Exception("Unexpected export preview for " + options);
                await plan.WriteMarkdown(db, ev, path, _ => { }, default);
                var output = File.ReadAllText(path);
                if (Regex.Count(output, "(?m)^## ") != talks || Regex.Count(output, "(?m)^### Slide ") != slides
                    || Regex.Count(output, "(?m)^### Note page ") != pages || Regex.Count(output, "data:image/png") != slides + pages
                    || !output.Contains("[Conference URL]") || !output.Contains("[Slide source"))
                    throw new Exception("Preview and Markdown differ.");
                return output;
            }
            var all = await Check(ev.Talks, new(), 3, 3, 1, 2);
            if (!all.Contains("Removed (removed)") || !all.Contains("Original PDF unavailable"))
                throw new Exception("Missing export disclosures.");
            await Check(day, new(), 2, 2, 1, 1);
            await Check(visible, new(), 1, 2, 0, 1);
            await Check(ev.Talks, new(Previous: false), 3, 2, 1, 1);
            await Check(ev.Talks, new(Removed: false), 2, 3, 0, 2);
            await Check(ev.Talks, new(Notebooks: false), 2, 3, 0, 2);
            var marks = await Check(ev.Talks, exclusions, 2, 2, 0, 0);
            if (!marks.Contains("backgrounds excluded") || marks.Contains("unavailable") || marks.Contains("Slide 2"))
                throw new Exception("Incorrect background or revision exclusion.");
            var image = Regex.Match(marks, "base64,([A-Za-z0-9+/=]+)").Groups[1].Value;
            var expected = await NotesExport.RenderMarks(null, 1, db.Marks(db.Open(book), 1), []);
            if (image != Convert.ToBase64String(expected)) throw new Exception("Excluded backgrounds changed annotations.");
            db.Setting(ExportContents.Key, exclusions);
        }
        using var reopened = new Library(folder);
        if (reopened.Setting<ExportContents>(ExportContents.Key) != exclusions)
            throw new Exception("Export preferences did not survive restart.");
        Console.WriteLine("PASS conference export scopes, preview, missing originals, exclusions and preferences.");
    }
}
