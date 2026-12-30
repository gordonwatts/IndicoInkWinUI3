using System.Drawing;
using IndicoInk.Core;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

internal static class ExportChecks
{
    internal static async Task Run(McpClient client, Library db, Book book, Mark mark, string root, CancellationToken ct)
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }

        var tool = (await client.ListToolsAsync(cancellationToken: ct)).Single(t => t.Name == "export_notes");
        var flag = tool.JsonSchema.GetProperty("properties").GetProperty("separatePngs");
        Check(flag.GetProperty("type").GetString() == "boolean" && flag.GetProperty("default").GetBoolean()
            && !tool.JsonSchema.GetProperty("required").EnumerateArray().Any(p => p.GetString() == "separatePngs")
            && flag.GetProperty("description").GetString()!.Contains("data URIs")
            && tool.Description!.Contains("warnings") && tool.Description.Contains("transcription"),
            "Missing export format and recovery guidance");

        var cached = book with { Deck = "https://indico.example/cached.pdf" };
        File.Copy(Path.Combine(AppContext.BaseDirectory, "multi-page.pdf"), db.CachePath(cached));
        db.Change(db.Open(cached), [new(2, null, mark)]);
        var shortBook = book with { Talk = "2", Deck = "https://indico.example/short.pdf" };
        File.Copy(Path.Combine(AppContext.BaseDirectory, "multi-page.pdf"), db.CachePath(shortBook));
        db.Change(db.Open(shortBook), [new(4, null, mark)]);
        foreach (var scoped in new[] { true, false })
        foreach (var separate in new bool?[] { null, true, false })
        {
            var path = Path.Combine(root, $"mixed-{scoped}-{separate}.md");
            Dictionary<string, object?> args = new() { ["url"] = book.Event, ["markdownPath"] = path };
            if (scoped) args["talkId"] = book.Talk;
            if (separate.HasValue) args["separatePngs"] = separate.Value;
            int before = Directory.GetDirectories(root).Length;
            var result = await client.CallToolAsync("export_notes", args, cancellationToken: ct);
            var blocks = result.Content.OfType<TextContentBlock>().Select(b => b.Text).ToArray();
            Check(result.IsError != true && blocks[0] == path, string.Join(" ", blocks));
            Check(blocks.Length == (scoped ? 2 : 3)
                && blocks.Any(b => b.Contains("Opening (talk 1), Slide 1") && b.Contains("ink and typed notes"))
                && (scoped || blocks.Any(b => b.Contains("Closing (talk 2), Slide 4"))), "Incorrect MCP recovery warnings " + string.Join(" ", blocks));
            Check(Directory.GetDirectories(root).Length == before + (separate == false ? 0 : 1), "Wrong folder count");
            var md = File.ReadAllText(path);
            Check(md.Contains("Reference slide: 12 ") && md.Contains("### Note page 2")
                && md.Contains("### Slide 2") && md.Contains("### Slide 4") == !scoped
                && md.Split("Missing slide background").Length == blocks.Length
                && md.ReplaceLineEndings("\n").Contains("### Slide 1\n\n> Missing slide background"),
                "Missing or misidentified page or warning");
            var links = File.ReadLines(path).Where(line => line.StartsWith("![")).ToArray();
            Check(links.Length == (scoped ? 3 : 4), "Unexpected number of images");
            foreach (var line in links)
            {
                var target = line[(line.IndexOf("](", StringComparison.Ordinal) + 2)..^1];
                const string prefix = "data:image/png;base64,";
                Check(separate == false ? target.StartsWith(prefix) : target.StartsWith("indicoink-"), "Wrong image format");
                using var bytes = new MemoryStream(separate == false
                    ? Convert.FromBase64String(target[prefix.Length..])
                    : File.ReadAllBytes(Path.Combine(root, target)));
                using var image = new Bitmap(bytes);
                if (!line.StartsWith("![Slide 1]")) continue;
                var center = image.GetPixel(800, 1100);
                Check(image.Height == 2200 && center.R > 200 && center.G < 40, "Missing original ink or wrong PDF");
                Check(Enumerable.Range(120, 45).Any(y => Enumerable.Range(90, 240).Any(x => image.GetPixel(x, y).R < 80)),
                    "Lost typed text on recovered slide");
            }
        }
        db.Change(db.Open(cached), [new(2, mark, null)]);
        Console.WriteLine("PASS saved-only MCP exports, linked and inline images, missing and out-of-range backgrounds.");
    }
}
