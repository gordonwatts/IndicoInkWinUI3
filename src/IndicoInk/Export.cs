using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using IndicoInk.Core;
using Windows.Data.Pdf;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private async Task Export(Talk? only, CancellationToken ct)
    {
        viewer?.SaveText();
        var ev = conference!;
        var books = Db.Annotated(ev.Url).Where(b => only == null || b.Talk == only.Id).ToList();
        if (books.Count == 0)
        {
            Report("There are no annotated slides or note pages to export.");
            return;
        }
        var name = ExportName.Markdown(ev.Title, ev.Dates, only?.Title);
        var path = await SavePath(name, ".md", "Export notes for " + ev.Title);
        if (path == null)
            return;
        await WriteMarkdown(ev, only, path, ct);
        Report("Exported " + path);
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
                        (only == null || t.Id == only.Id) && books.Any(b => b.Talk == t.Id)
                    )
                )
                {
                    await output.WriteLineAsync(
                        $"## {Escape(t.Title)}\n\n- [Contribution]({Link(t.Url)})\n- Speaker: {Escape(t.Speaker)}\n- Session: {Escape(t.Session)}\n- Time: {t.Start} – {t.End} {ev.Zone}\n"
                    );
                    foreach (
                        var b in books
                            .Where(b => b.Talk == t.Id)
                            .OrderBy(b => b.Deck == Book.Notebook)
                            .ThenBy(b => b.Deck)
                    )
                    {
                        PdfDocument? pdf = null;
                        using var linkReader = new PdfLinks();
                        if (b.Deck != Book.Notebook)
                        {
                            var mat = t.Materials.FirstOrDefault(m => m.Url == b.Deck)
                                ?? new Material("Slides", b.Deck);
                            var file = await WithKey(() =>
                                Decks.Fetch(new(ev.Url, t.Id, b.Deck), mat, ct)
                            );
                            pdf = await Slides.Open(file);
                            linkReader.Open(file);
                            await output.WriteLineAsync(
                                $"- [Original slides · {Escape(mat.Title)}]({Link(b.Deck)})\n"
                            );
                        }
                        foreach (var p in Db.Pages(b.Id))
                        {
                            ct.ThrowIfCancellationRequested();
                            string label = (pdf == null ? "Note page " : "Slide ") + p;
                            Report("Exporting " + t.Title + " · " + label);
                            var marks = Db.Marks(b.Id, p);
                            byte[] bytes = await RenderMarks(pdf, p, marks);
                            await output.WriteLineAsync($"### {label}\n");
                            if (pdf == null && Db.Reference(b.Id, p) is int slide)
                                await output.WriteLineAsync($"- Reference slide: {slide}\n");
                            await output.WriteLineAsync(
                                $"![{label}](data:image/png;base64,{Convert.ToBase64String(bytes)})\n"
                            );
                            foreach (var l in linkReader.Page(p))
                                await output.WriteLineAsync(
                                    $"- [{Escape(l.Label)}]({Link(l.Url)})"
                                );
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

    internal static async Task<byte[]> RenderMarks(PdfDocument? pdf, int page, List<Mark> marks)
    {
        const int width = 1600;
        using var stream = pdf == null ? null : await Slides.Render(pdf, page, width);
        using var source = stream?.AsStreamForRead();
        using var slide = source == null ? null : new Bitmap(source);
        using var image = new Bitmap(width, slide?.Height ?? 2200, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            if (slide != null)
                g.DrawImageUnscaled(slide, 0, 0);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            foreach (var mark in marks)
                Artwork.Paint(g, mark, image.Width, image.Height);
        }
        using var result = new MemoryStream();
        image.Save(result, ImageFormat.Png);
        return result.ToArray();
    }
}

internal sealed class PdfLinks : IDisposable
{
    private UglyToad.PdfPig.PdfDocument? doc;

    public void Open(string path) => doc = UglyToad.PdfPig.PdfDocument.Open(path);

    public IEnumerable<(string Label, string Url)> Page(int number) =>
        doc?.GetPage(number)
            .GetHyperlinks()
            .Where(l => Links.BrowserAddress(l.Uri) != null)
            .Select(l => (string.IsNullOrWhiteSpace(l.Text) ? l.Uri : l.Text, l.Uri))
        ?? [];

    public void Dispose() => doc?.Dispose();
}
