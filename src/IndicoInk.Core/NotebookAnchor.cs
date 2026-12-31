namespace IndicoInk.Core;

// A null Mark.Anchor means pre-tag writing. An explicit empty anchor suppresses
// legacy page fallback, including after the user removes a tag.
public sealed record NotebookAnchor(Guid Run, SlideReference? Source, int? LegacySlide = null)
{
    public static readonly NotebookAnchor None = new(Guid.Empty, null);
    public int? Slide => Source?.Slide ?? LegacySlide;
}

// Keep a stable run identity even when a text edit, undo or sync changes row order.
public sealed class NotebookRuns
{
    private NotebookAnchor? active;
    private int page;

    public void Break() => active = null;

    public NotebookAnchor Capture(int number, SlideReference? displayed)
    {
        if (active == null || page != number || active.Source != displayed)
        {
            page = number;
            active = displayed == null ? NotebookAnchor.None : new(Guid.NewGuid(), displayed);
        }
        return active;
    }
}

public sealed record NotebookTag(NotebookAnchor Anchor, float Top)
{
    public static List<NotebookTag> Groups(IEnumerable<Mark> marks) =>
        marks.Where(m => m.Anchor?.Slide != null && m.Points.Count > 0)
            .GroupBy(m => m.Anchor!)
            .Select(g => new NotebookTag(g.Key, g.Min(m => m.Points[0].Y)))
            .OrderBy(tag => tag.Top).ToList();

    public List<Edit> Replace(int page, IEnumerable<Mark> marks, SlideReference? source)
    {
        var replacement = source == null ? NotebookAnchor.None : new NotebookAnchor(Guid.NewGuid(), source);
        return marks.Where(m => m.Anchor == Anchor)
            .Select(m => new Edit(page, m, m with { Anchor = replacement })).ToList();
    }

    public string Markdown()
    {
        var line = $"- Reference slide: {Anchor.Slide}";
        if (Anchor.Source is { } source)
        {
            var url = source.Deck.Replace(">", "%3E").ReplaceLineEndings("");
            line += $" · [Slide source](<{url}>) · PDF version `{source.Version}`";
        }
        return line + $" · {Top:P0} down the page";
    }
}

public sealed partial class Library
{
    // Resolve old page links on read only. Do not rewrite the database, emit
    // sync records or advance annotation timestamps when browsing or exporting.
    public List<Mark> NotebookMarks(long id, int page)
    {
        var marks = Marks(id, page);
        if (marks.Any(m => m.Anchor == null))
        {
            var source = SlideLink(id, page);
            var fallback = new NotebookAnchor(Guid.Empty, source, source == null ? Reference(id, page) : null);
            for (int i = 0; i < marks.Count; i++)
                if (marks[i].Anchor == null)
                    marks[i] = marks[i] with { Anchor = fallback };
        }
        return marks;
    }
}
