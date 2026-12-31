using IndicoInk.Core;
using UglyToad.PdfPig;

namespace IndicoInk;

internal sealed record ReaderMatch(int Page, string Label, Sample? At)
{
    public override string ToString() => Label;
}

// A per-dialog snapshot. Open independent handles on the worker thread, never
// the UI's PdfPig link document or its SQLite connection.
internal sealed class ReaderSearch
{
    private readonly List<(int Page, string Kind, string Text, Sample? At)> entries = [];
    internal bool Incomplete { get; private set; }

    internal static ReaderSearch Read(string folder, long id, bool notebook, string? path, int pages, CancellationToken ct)
    {
        var index = new ReaderSearch();
        using var db = new Library(folder, initialize: false);
        PdfDocument? pdf = null;
        if (!notebook && path != null)
        {
            try { pdf = PdfDocument.Open(path); }
            catch (Exception e) when (e is not OutOfMemoryException) { index.Incomplete = true; }
        }
        using (pdf)
        {
            var annotated = db.Pages(id).ToHashSet();
            for (int number = 1; number <= pages; number++)
            {
                ct.ThrowIfCancellationRequested();
                if (pdf != null)
                {
                    try
                    {
                        var text = string.Join(" ", pdf.GetPage(number).GetWords().Select(w => w.Text));
                        index.entries.Add((number, "Slide", text, null));
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        // Failure to extract one slide must not hide the user's notes.
                        index.Incomplete = true;
                    }
                }
                if (!annotated.Contains(number)) continue;
                foreach (var mark in db.Marks(id, number))
                    if (!string.IsNullOrWhiteSpace(mark.Text))
                        index.entries.Add((number, notebook ? "Notebook page" : "Note on slide",
                            string.Join(" ", mark.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
                            mark.Points.FirstOrDefault()));
            }
        }
        return index;
    }

    internal IEnumerable<ReaderMatch> Find(string query)
    {
        query = query.Trim();
        if (query.Length == 0) yield break;
        foreach (var (page, kind, text, at) in entries)
        {
            int pos = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (pos < 0) continue;
            int start = Math.Max(0, pos - 22), end = Math.Min(text.Length, start + 75);
            var excerpt = (start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "");
            yield return new(page, $"{kind} {page} · {excerpt}", at);
        }
    }
}
