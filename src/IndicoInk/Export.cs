using System.Drawing;
using IndicoInk.Core;
using Windows.Data.Pdf;

namespace IndicoInk;

internal sealed record ExportContents(bool Backgrounds = true, bool Notebooks = true,
    bool Previous = true, bool Removed = true)
{
    internal const string Key = "conferenceExportContents";
}

internal sealed record ExportBook(long Id, Book Book, List<int> Pages, bool Previous,
    string? File, uint PageCount);

internal sealed record NotesExport(List<ExportBook> Books, ExportContents Contents)
{
    internal int Talks => Books.Select(b => b.Book.Talk).Distinct().Count();
    internal int SlidesCount => Books.Where(b => !b.Book.IsNotebook).Sum(b => b.Pages.Count);
    internal int NotebookPages => Books.Where(b => b.Book.IsNotebook).Sum(b => b.Pages.Count);
    internal int Missing => !Contents.Backgrounds ? 0 : Books.Where(b => !b.Book.IsNotebook)
        .Sum(b => b.Pages.Count(p => p < 1 || p > b.PageCount));

    internal static NotesExport Select(List<ExportBook> books, IEnumerable<Talk> scope, ExportContents contents)
    {
        var ids = scope.Where(t => contents.Removed || !t.Archived).Select(t => t.Id).ToHashSet();
        return new(books.Where(b => ids.Contains(b.Book.Talk)
            && (contents.Notebooks || !b.Book.IsNotebook)
            && (contents.Previous || !b.Previous)).ToList(), contents);
    }

    internal static async Task<List<ExportBook>> Read(Library db, Conference ev, Talk? only, CancellationToken ct)
    {
        var talks = ev.Talks.ToDictionary(t => t.Id);
        var result = new List<ExportBook>();
        foreach (var (id, book) in db.Annotated(ev.Url))
        {
            ct.ThrowIfCancellationRequested();
            if ((only != null && book.Talk != only.Id) || !talks.TryGetValue(book.Talk, out var talk))
                continue;
            var version = book.IsNotebook ? null : db.CachedVersion(book);
            // A missing local cache alone does not make a synced annotation obsolete.
            bool previous = !book.IsNotebook && ((version != null && book.Version != version)
                || talk.Materials.Any(m => m.Url == book.Deck && m.Archived));
            var file = book.IsNotebook ? null : db.AnnotatedPdfPath(book);
            var count = file == null || only != null ? 0 : (await Slides.TryOpenReference(file))?.PageCount ?? 0;
            result.Add(new(id, book, db.Pages(id), previous, file, count));
        }
        return result;
    }

    internal async Task WriteMarkdown(Library db, Conference ev, string path, Action<string> report, CancellationToken ct)
    {
        static string Escape(string value) =>
            value
                .Replace("\\", "\\\\")
                .Replace("[", "\\[")
                .Replace("]", "\\]")
                .Replace("\r", " ")
                .Replace("\n", " ");
        static string Link(string value) => "<" + value.Replace(">", "%3E") + ">";
        await DesktopSave.Markdown(
            path,
            async output =>
            {
                await output.WriteLineAsync(
                    $"# {Escape(ev.Title)}\n\n- [Conference URL]({Link(ev.Url)})\n- Conference dates: {ev.Dates}\n- Exported at: {DateTimeOffset.Now:g}\n"
                );
                foreach (var t in ev.Talks.Where(t => Books.Any(b => b.Book.Talk == t.Id)))
                {
                    await output.WriteLineAsync(
                        $"## {Escape(t.Title)}{(t.Archived ? " (removed)" : "")}\n\n- [Contribution]({Link(t.Url)})\n- Speaker: {Escape(t.Speaker)}\n- Session: {Escape(t.Session)}\n- Time: {t.Start} – {t.End} {ev.Zone}\n"
                    );
                    foreach (
                        var (id, book, pages, previous, file, _) in Books
                            .Where(b => b.Book.Talk == t.Id)
                            .OrderBy(b => b.Book.IsNotebook)
                            .ThenBy(b => b.Book.Deck)
                            .ThenBy(b => b.Book.Version)
                    )
                    {
                        PdfDocument? pdf = null;
                        using var linkReader = new PdfLinks();
                        if (!book.IsNotebook)
                        {
                            var mat = t.Materials.FirstOrDefault(m => m.Url == book.Deck)
                                ?? new Material("Slides", book.Deck);
                            if (Contents.Backgrounds)
                            {
                                pdf = await Slides.TryOpenReference(file!);
                                if (pdf != null && !linkReader.Open(file!))
                                    await output.WriteLineAsync("- Could not read PDF links for this deck. Links have been omitted.\n");
                            }
                            await output.WriteLineAsync(
                                $"- [Slide source · {Escape(mat.Title)}]({Link(book.Deck)}){(previous ? " · Previous marked-up version" : "")}\n"
                            );
                            if (!Contents.Backgrounds)
                                await output.WriteLineAsync("- Slide backgrounds excluded. Only ink and text are shown.\n");
                            else if (pdf == null)
                                await output.WriteLineAsync("- Original PDF unavailable. Only ink and text are shown.\n");
                        }
                        foreach (var p in pages)
                        {
                            ct.ThrowIfCancellationRequested();
                            string label = (book.IsNotebook ? "Note page " : "Slide ") + p;
                            report("Exporting " + t.Title + " · " + label);
                            var marks = book.IsNotebook ? db.NotebookMarks(id, p) : db.Marks(id, p);
                            var overflow = new List<string>();
                            byte[] bytes;
                            try
                            {
                                bytes = await RenderMarks(pdf, p, marks, overflow);
                            }
                            catch (Exception ex) when (pdf != null && ex is not (OperationCanceledException or OutOfMemoryException))
                            {
                                overflow.Clear();
                                bytes = await RenderMarks(null, p, marks, overflow);
                                await output.WriteLineAsync("- Background could not be rendered. Only ink and text are shown.\n");
                            }
                            await output.WriteLineAsync($"### {label}\n");
                            bool unavailable = pdf != null && !Slides.HasPage(pdf, p);
                            if (unavailable)
                                await output.WriteLineAsync("- Slide outside the cached PDF. Only ink and text are shown.\n");
                            if (book.IsNotebook)
                                foreach (var tag in NotebookTag.Groups(marks))
                                    await output.WriteLineAsync(tag.Markdown() + "\n");
                            await output.WriteLineAsync(
                                $"![{label}](data:image/png;base64,{Convert.ToBase64String(bytes)})\n{Artwork.FullNotes(overflow)}"
                            );
                            if (unavailable) continue;
                            foreach (var l in linkReader.Page(p))
                                await output.WriteLineAsync(
                                    $"- [{Escape(l.Label)}]({Link(l.Url)})"
                                );
                            if (linkReader.PageFailed)
                                await output.WriteLineAsync("- Could not read PDF links on this slide. Links have been omitted.");
                            await output.WriteLineAsync();
                        }
                    }
                }
            },
            ct
        );
    }

    internal static async Task<byte[]> RenderMarks(PdfDocument? pdf, int page, List<Mark> marks, List<string> overflow)
    {
        const int width = 1600;
        if (pdf != null && !Slides.HasPage(pdf, page))
            pdf = null;
        using var stream = pdf == null ? null : await Slides.Render(pdf, page, width);
        using var source = stream?.AsStreamForRead();
        using var slide = source == null ? null : new Bitmap(source);
        return Artwork.ExportPng(slide, marks, width, overflow);
    }
}
