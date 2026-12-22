using System.Drawing;
using System.Net;
using System.Text;
using IndicoInk.Core;
using Windows.Data.Pdf;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private readonly Microsoft.UI.Xaml.Controls.Button openExportFolder = new()
    {
        Content = "Open folder",
        Visibility = Microsoft.UI.Xaml.Visibility.Collapsed,
    };

    private async Task Export(Talk? only, CancellationToken ct)
    {
        viewer?.SaveText();
        var ev = conference!;
        var books = Db.Annotated(ev.Url).Where(b => only == null || b.Book.Talk == only.Id).ToList();
        if (books.Count == 0)
        {
            Report("There are no annotated slides or note pages to export.");
            return;
        }
        var name = ExportName.Markdown(ev.Title, ev.Dates, only?.Title);
        var scope = only == null ? "event" : "talk";
        var path = await SavePath(name, ".md",
            $"Export {scope} notes as Markdown with annotated slides and notebook pages");
        if (path == null)
            return;
        await WriteMarkdown(ev, only, path, ct);
        Report("Exported " + path);
        openExportFolder.Tag = Path.GetDirectoryName(path);
        openExportFolder.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
    }

    internal async Task WriteMarkdown(Conference ev, Talk? only, string path, CancellationToken ct)
    {
        var books = Db.Annotated(ev.Url);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        static string Escape(string value) =>
            value
                .Replace("\\", "\\\\")
                .Replace("[", "\\[")
                .Replace("]", "\\]")
                .Replace("\r", " ")
                .Replace("\n", " ");
        static string Link(string value) => "<" + value.Replace(">", "%3E") + ">";
        try
        {
            await using (var output = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                await output.WriteLineAsync(
                    $"# {Escape(ev.Title)}\n\n- [Conference URL]({Link(ev.Url)})\n- Conference dates: {ev.Dates}\n- Exported at: {DateTimeOffset.Now:g}\n"
                );
                foreach (
                    var t in ev.Talks.Where(t =>
                        (only == null || t.Id == only.Id) && books.Any(b => b.Book.Talk == t.Id)
                    )
                )
                {
                    await output.WriteLineAsync(
                        $"## {Escape(t.Title)}\n\n- [Contribution]({Link(t.Url)})\n- Speaker: {Escape(t.Speaker)}\n- Session: {Escape(t.Session)}\n- Time: {t.Start} – {t.End} {ev.Zone}\n"
                    );
                    foreach (
                        var (id, book) in books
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
                            var file = Db.CachePath(book);
                            if (book.Version == Book.UnknownVersion && Db.CachedVersion(book) == null)
                                file = Db.CachePath(book with { Version = null });
                            if (File.Exists(file))
                            {
                                pdf = await Slides.Open(file);
                                if (!linkReader.Open(file))
                                    await output.WriteLineAsync("- Could not read PDF links for this deck. Links have been omitted.\n");
                            }
                            await output.WriteLineAsync(
                                $"- [Slide source · {Escape(mat.Title)}]({Link(book.Deck)})\n"
                            );
                            if (pdf == null)
                                await output.WriteLineAsync("- Original PDF unavailable. Only ink and text are shown.\n");
                        }
                        foreach (var p in Db.Pages(id))
                        {
                            ct.ThrowIfCancellationRequested();
                            string label = (book.IsNotebook ? "Note page " : "Slide ") + p;
                            Report("Exporting " + t.Title + " · " + label);
                            var marks = Db.Marks(id, p);
                            var overflow = new List<string>();
                            byte[] bytes = await RenderMarks(pdf, p, marks, overflow);
                            await output.WriteLineAsync($"### {label}\n");
                            bool unavailable = pdf != null && !Slides.HasPage(pdf, p);
                            if (unavailable)
                                await output.WriteLineAsync("- Slide outside the cached PDF. Only ink and text are shown.\n");
                            if (book.IsNotebook && Db.SlideLink(id, p) is { } reference)
                                await output.WriteLineAsync(
                                    $"- Reference slide: {reference.Slide} · [Slide source]({Link(reference.Deck)}) · PDF version `{reference.Version}`\n"
                                );
                            else if (book.IsNotebook && Db.Reference(id, p) is int slide)
                                await output.WriteLineAsync($"- Reference slide: {slide}\n");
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
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            File.Delete(temp);
        }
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
