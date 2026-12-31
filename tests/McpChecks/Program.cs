using System.Drawing;
using IndicoInk.Core;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidDataException(message);
}

var root = Directory.CreateTempSubdirectory("IndicoInk MCP checks ").FullName;
const string dataVariable = "INDICOINK_NATIVE_DATA";
var previousFolder = Environment.GetEnvironmentVariable(dataVariable);
try
{
    Environment.SetEnvironmentVariable(dataVariable, root);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var ct = timeout.Token;
    const string url = "https://indico.example/event/9";
    var server = new LibraryTools(root, new Network(_ => null, new Fixture()));
    await server.AddConference(url + "/", ct);
    var folder = Library.ResolveFolder();
    Check(folder == root, "Desktop override ignored");
    using var desktop = new Library(folder);
    var conference = desktop.Get(url)!;
    Check(conference.Title == "Workshop", "New event unavailable on the second connection");
    Check(!desktop.TryAdd(conference with { Title = "Old" }), "Duplicate insertion");
    var book = new Book(url, "1", "https://indico.example/deck.pdf");
    var pdf = desktop.CachePath(book);
    Directory.CreateDirectory(Path.GetDirectoryName(pdf)!);
    File.Copy(Path.Combine(AppContext.BaseDirectory, "export-edges.pdf"), pdf);

    await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
    {
        Name = "IndicoInk",
        Command = "dotnet",
        Arguments = [typeof(LibraryTools).Assembly.Location],
        EnvironmentVariables = new Dictionary<string, string?>
        {
            [dataVariable] = root,
        },
    }), cancellationToken: ct);
    var tools = await client.ListToolsAsync(cancellationToken: ct);
    Check(tools.Single(t => t.Name == "search_talks").ProtocolTool.Annotations?.ReadOnlyHint == true,
        "Search must advertise read-only access");
    var names = tools.Select(t => t.Name).ToHashSet();
    Check(names.SetEquals(["list_conferences", "list_talks", "search_talks", "add_conference", "export_notes"]),
        "Tool discovery failed");
    async Task<string> Call(string name, Dictionary<string, object?> input)
    {
        var result = await client.CallToolAsync(name, input, cancellationToken: ct);
        var text = result.Content.OfType<TextContentBlock>().First().Text;
        Check(result.IsError != true, text);
        return text;
    }
    Check((await Call("list_conferences", [])).Contains("Workshop"), "Conference missing");
    Check((await Call("add_conference", new() { ["url"] = url })).Contains("Already"), "Duplicate");
    await HistoryChecks.Run(client, desktop, conference, ct);
    var mark = new Mark("test", "#ff0000", 20, [new(.4f, .5f), new(.6f, .5f)]);
    desktop.Change(desktop.Open(book), [new(1, null, mark),
        new(1, null, mark with { Id = "typed", Text = "Recovered text", Points = [new(.05f, .05f)] })]);
    var tags = new NotebookRuns();
    var source = new SlideReference(book.Deck, new string('a', 64), 2);
    desktop.Change(desktop.Open(book with { Deck = Book.Notebook }), [
        new(2, null, mark with { Anchor = tags.Capture(2, source) }),
        new(2, null, mark with { Id = "text", Text = "Follow-up", Points = [new(.25f, .7f)],
            Anchor = tags.Capture(2, source with { Slide = 12 }) })]);
    var talks = await Call("list_talks", new() { ["url"] = url, ["annotatedOnly"] = true });
    Check(talks.Contains("Opening") && !talks.Contains("Closing"), "Annotated filter failed");
    var export = (await client.ListToolsAsync(cancellationToken: ct)).Single(t => t.Name == "export_notes");
    Check(export.JsonSchema.GetProperty("required").EnumerateArray().Any(p => p.GetString() == "markdownPath"),
        "Export destination must be required");
    var requested = Path.Combine(root, "notes with spaces.md");
    var path = await Call("export_notes", new() { ["url"] = url, ["talkId"] = "1", ["markdownPath"] = requested });
    Check(path == requested, "Wrong export path");
    var markdown = File.ReadAllText(path);
    foreach (var invalid in new[] { "", "relative.md", requested, Path.Combine(root, "notes.exe") })
    {
        var rejected = await client.CallToolAsync("export_notes", new Dictionary<string, object?>
            { ["url"] = url, ["markdownPath"] = invalid }, cancellationToken: ct);
        Check(rejected.IsError == true, "Invalid or occupied export path accepted");
    }
    Check(File.ReadAllText(path) == markdown && Directory.GetDirectories(root, "indicoink-*").Length == 1,
        "Rejected export left files or replaced notes");
    Check(markdown.Contains("Slide 1") && markdown.Contains("Note page 2"), "Missing notes");
    Check(markdown.Contains("Reference slide: 2 ") && markdown.Contains("Reference slide: 12 ")
        && markdown.Contains(source.Version), "Lost notebook slide tags");
    foreach (var file in new[] { "page-0001.png", "page-0002.png" })
    {
        var images = Directory.GetDirectories(root, "indicoink-*").Single();
        Check(markdown.Contains($"({Path.GetFileName(images)}/{file})"), "Missing image link");
        using var image = new Bitmap(Path.Combine(images, file));
        var pixel = image.GetPixel(image.Width / 2, image.Height / 2);
        Check(pixel.R > 200 && pixel.G < 40, "Missing red ink");
    }
    // Keep the portrait replacement available while exporting the older widescreen slide.
    desktop.BindCachedBook(book, pdf, await Library.PdfHash(pdf, ct), adoptLegacy: true);
    var original = desktop.CachePath(book);
    var replacement = Path.Combine(root, "replacement.pdf");
    File.Copy(Path.Combine(AppContext.BaseDirectory, "multi-page.pdf"), replacement);
    desktop.BindCachedBook(book, replacement, await Library.PdfHash(replacement, ct));
    var prior = await Call("export_notes", new() { ["url"] = url, ["markdownPath"] = Path.Combine(root, "prior.md") });
    var imageLink = File.ReadLines(prior).Single(line => line.StartsWith("![Slide 1]("));
    using (var image = new Bitmap(Path.Combine(root, imageLink["![Slide 1](".Length..^1])))
    {
        var corner = image.GetPixel(image.Width * 938 / 960, image.Height * 504 / 540);
        var ink = image.GetPixel(image.Width / 2, image.Height / 2);
        Check(corner.B > 240 && corner.R < 15 && ink.R > 200 && ink.G < 40,
            "Expected the original blue corner and red annotation together");
    }
    File.Delete(original);
    await ExportChecks.Run(client, desktop, book, mark, root, ct);
    await SearchChecks.Run(client, desktop, root, url, ct);
    Console.WriteLine("PASS MCP discovery, import, duplicate handling, live reads, versioned slide and notebook export.");
}
finally
{
    Environment.SetEnvironmentVariable(dataVariable, previousFolder);
    Directory.Delete(root, true);
}

sealed class Fixture : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(new HttpResponseMessage
        {
            Content = new StringContent("""
                {"results":[{"title":"Workshop","id":"9","contributions":[
                    {"id":"1","title":"Opening"},{"id":"2","title":"Closing"}]}]}
                """),
        });
}
