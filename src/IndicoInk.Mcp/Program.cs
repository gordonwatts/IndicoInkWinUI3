using System.ComponentModel;
using System.Drawing;
using System.Text.Json;
using IndicoInk;
using IndicoInk.Core;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Windows.Data.Pdf;

var folder = Library.ResolveFolder();
var tools = new LibraryTools(folder, new Network(Credentials.Read));
var options = new McpServerOptions
{
    ServerInfo = new() { Name = "IndicoInk", Version = "1.0" },
    ToolCollection =
    [
        McpServerTool.Create(tools.ListConferences, new() { Name = "list_conferences", ReadOnly = true, OpenWorld = false }),
        McpServerTool.Create(tools.ListTalks, new() { Name = "list_talks" }),
        McpServerTool.Create(tools.SearchTalks, new() { Name = "search_talks", ReadOnly = true, OpenWorld = false }),
        McpServerTool.Create(tools.AddConference, new() { Name = "add_conference" }),
        McpServerTool.Create(tools.ExportNotes, new() { Name = "export_notes" }),
    ],
};
await using var server = McpServer.Create(new StdioServerTransport(options), options);
await server.RunAsync();

public sealed partial class LibraryTools(string folder, Network network)
{
    [Description("List saved conferences in library order by default (includes adds and refreshes). " +
        "lastOpened is the last local agenda open. lastAnnotated is the latest saved ink or text edit, " +
        "including synced edits. Both are ISO 8601 UTC timestamps or null when unknown.")]
    public string ListConferences(
        [Description("Only meetings with saved ink or text notes.")] bool annotatedOnly = false,
        [Description("Sort by lastOpened or lastAnnotated. Unknown times come last. Omit for library order.")]
        string? sortBy = null,
        [Description("desc (newest first, default) or asc (oldest first).")] string order = "desc",
        [Description("Maximum number of meetings after filtering and sorting. Omit for all.")] int? limit = null)
    {
        if (sortBy is not (null or "lastOpened" or "lastAnnotated"))
            throw new McpException("Use lastOpened or lastAnnotated for sortBy.");
        if (order is not ("desc" or "asc") || limit is <= 0)
            throw new McpException("Use desc or asc for order and a positive limit.");
        using var db = new Library(folder);
        var meetings = db.ConferenceHistory().Where(e => !annotatedOnly || e.HasAnnotations);
        if (sortBy != null)
        {
            DateTimeOffset? Time(ConferenceActivity e) => sortBy == "lastOpened" ? e.LastOpened : e.LastAnnotated;
            var knownFirst = meetings.OrderBy(e => Time(e) == null);
            meetings = (order == "desc" ? knownFirst.ThenByDescending(Time) : knownFirst.ThenBy(Time))
                .ThenBy(e => e.Url, StringComparer.Ordinal);
        }
        else if (order == "asc")
            meetings = meetings.Reverse();
        if (limit.HasValue)
            meetings = meetings.Take(limit.Value);
        return JsonSerializer.Serialize(meetings.Select(e => new
        {
            e.Url, e.Title, e.Dates, lastOpened = e.LastOpened, lastAnnotated = e.LastAnnotated
        }));
    }

    [Description("List talk IDs, titles and annotated page counts for a saved conference URL.")]
    public string ListTalks(string url, bool annotatedOnly = false)
    {
        using var db = new Library(folder);
        return db.ReadSnapshot(() =>
        {
            var conference = Find(db, url);
            var counts = db.Counts(conference.Url);
            return JsonSerializer.Serialize(conference.Talks
                .Where(t => !annotatedOnly || counts.ContainsKey(t.Id))
                .Select(t => new { t.Id, t.Title, t.Speaker, t.Start, RemovedFromAgenda = t.Archived, Pages = counts.GetValueOrDefault(t.Id) }));
        });
    }

    [Description("Add an HTTPS Indico /event/ URL without replacing an existing conference. Uses saved Indico credentials.")]
    public async Task<string> AddConference(string url, CancellationToken ct)
    {
        var uri = Links.Event(url) ?? throw new McpException("Enter an HTTPS Indico event URL.");
        using var db = new Library(folder);
        if (db.Get(uri.AbsoluteUri) != null)
            return "Already saved: " + uri.AbsoluteUri;
        try
        {
            var conference = await network.Event(uri, ct);
            ct.ThrowIfCancellationRequested();
            return (db.TryAdd(conference) ? "Added: " : "Already saved: ") + conference.Url;
        }
        catch (KeyRequiredException)
        {
            throw new McpException("Set the Indico API key in the app and retry.");
        }
    }

    private static Conference Find(Library db, string url) =>
        db.Get(url) ?? throw new McpException("Use a saved URL from list_conferences.");

    private record Page(Talk Talk, string? Pdf, int Number, List<Mark> Marks);

    private static (Conference, List<Page>) Capture(Library db, string url, string? talkId)
    {
        var conference = Find(db, url);
        var books = db.Annotated(url).ToLookup(b => b.Book.Talk);
        List<Page> pages = [];
        foreach (var talk in conference.Talks.Where(t => talkId == null || t.Id == talkId))
        foreach (var (id, book) in books[talk.Id])
        {
            var pdf = book.IsNotebook ? null : db.AnnotatedPdfPath(book);
            foreach (var page in db.Pages(id))
                pages.Add(new(talk, pdf, page, book.IsNotebook ? db.NotebookMarks(id, page) : db.Marks(id, page)));
        }
        if (pages.Count == 0)
            throw new McpException("No saved annotations for this selection. Check list_talks.");
        return (conference, pages);
    }

    [Description("Export saved annotations for a conference URL and optional talk ID. Returns the absolute Markdown path. Open the linked local PNGs to inspect annotated slides and notebook pages directly. No transcription.")]
    public async Task<string> ExportNotes(string url,
        [Description("Absolute path to a new .md file in an existing local folder. A sibling folder holds the PNGs.")]
        string markdownPath, CancellationToken ct, string? talkId = null)
    {
        if (string.IsNullOrWhiteSpace(markdownPath) || !Path.IsPathFullyQualified(markdownPath)
            || markdownPath[1] != ':' || markdownPath.AsSpan(2).Contains(':')
            || !string.Equals(Path.GetExtension(markdownPath), ".md", StringComparison.OrdinalIgnoreCase))
            throw new McpException("Specify an absolute local path to a new .md file.");
        var path = Path.GetFullPath(markdownPath);
        var parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent) || File.Exists(path) || Directory.Exists(path))
            throw new McpException("Choose an unused Markdown filename in an existing folder.");
        using var db = new Library(folder);
        var (conference, pages) = db.ReadSnapshot(() => Capture(db, url, talkId));
        var images = $"indicoink-{Guid.NewGuid():N}";
        var dir = Path.Combine(parent, images);
        Directory.CreateDirectory(dir);
        var temporary = Path.Combine(dir, "notes.tmp");
        try
        {
            using var output = new StringWriter();
            await output.WriteLineAsync($"# {Heading(conference.Title)}\n\n{Heading(url)}\n");
            Talk? previous = null;
            string? source = null;
            PdfDocument? pdf = null;
            int index = 0;
            foreach (var page in pages)
            {
                ct.ThrowIfCancellationRequested();
                if (previous != page.Talk)
                {
                    previous = page.Talk;
                    await output.WriteLineAsync($"## {Heading(previous.Title)}{(previous.Archived ? " (removed from source agenda)" : "")}\n\n{Heading(previous.Speaker)}\n");
                }
                if (source != page.Pdf)
                {
                    source = page.Pdf;
                    if (source != null && !File.Exists(source))
                        throw new McpException("Open the annotated slide deck in IndicoInk to cache it, then retry.");
                    pdf = source == null ? null : await Slides.Open(source);
                }
                if (pdf != null && !Slides.HasPage(pdf, page.Number))
                    throw new McpException($"Slide {page.Number} is outside the cached {pdf.PageCount}-page PDF. Export talk notes in IndicoInk to recover the annotations.");
                using var stream = pdf == null ? null : await Slides.Render(pdf, page.Number, 1600);
                using var input = stream?.AsStreamForRead();
                using var slide = input == null ? null : new Bitmap(input);
                var image = $"page-{++index:D4}.png";
                var overflow = new List<string>();
                await File.WriteAllBytesAsync(Path.Combine(dir, image), Artwork.ExportPng(slide, page.Marks, 1600, overflow), ct);
                var label = (pdf == null ? "Note page " : "Slide ") + page.Number;
                await output.WriteLineAsync($"### {label}\n");
                if (page.Pdf == null)
                    foreach (var tag in NotebookTag.Groups(page.Marks))
                        await output.WriteLineAsync(tag.Markdown() + "\n");
                await output.WriteLineAsync($"![{label}]({images}/{image})\n{Artwork.FullNotes(overflow)}");
            }
            await File.WriteAllTextAsync(temporary, output.ToString(), ct);
            File.Move(temporary, path);
            return path;
        }
        catch
        {
            Directory.Delete(dir, recursive: true);
            throw;
        }
    }

    private static string Heading(string text) =>
        System.Net.WebUtility.HtmlEncode(text.ReplaceLineEndings(" ")).Replace("[", "&#91;");
}
