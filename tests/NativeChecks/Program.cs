using System.Drawing;
using System.Net;
using System.Runtime.InteropServices;
using IndicoInk;
using IndicoInk.Core;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var temp = Directory.CreateTempSubdirectory("IndicoInk-native-check").FullName;
        try
        {
            CheckSlideFilter();
            BuildVisibilityChecks.Run(temp);
            string? ppt = null;
            SyncIndicatorChecks.Run(temp);
            if (args.Contains("--powerpoint"))
            {
                ppt = Path.Combine(temp, "fixture.pptx");
                CreatePresentation(ppt);
            }
            SavedKeysChecks.Run();
            Run(temp, ppt).GetAwaiter().GetResult();
            return 0;
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void CheckSlideFilter()
    {
        var marks = new HashSet<int> { 2, 5 };
        var filter = new SlideFilter(true, marks);
        var pages = Enumerable.Range(1, 6);
        if (!pages.Where(filter.Includes).SequenceEqual([2, 5]) ||
            !pages.Select(filter.Select).SequenceEqual(new int?[] { 2, 2, 5, 5, 5, 5 }))
            throw new Exception("Filtered navigation lost original slide numbers.");
        marks.Remove(5);
        if (filter.Select(5) != 2) throw new Exception("Deleted slide stayed visible.");
        marks.Clear();
        if (pages.Any(filter.Includes) || filter.Select(2) != null)
            throw new Exception("Empty filter returned an unmarked slide.");
        marks.Add(5);
        if (filter.Select(2) != 5) throw new Exception("Undo did not restore a slide.");
        var all = new SlideFilter(false, marks);
        if (!pages.All(all.Includes) || all.Select(4) != 4)
            throw new Exception("Show all slides did not restore exact navigation.");
        Console.WriteLine("PASS annotated slide visibility, original indices, delete, empty, undo and show all.");
    }

    private static void CreatePresentation(string file)
    {
        var type = Type.GetTypeFromProgID("PowerPoint.Application")
            ?? throw new InvalidOperationException("PowerPoint is unavailable.");
        dynamic app = Activator.CreateInstance(type)!;
        dynamic decks = app.Presentations;
        dynamic deck = decks.Add(0);
        try
        {
            dynamic slides = deck.Slides,
                slide = slides.Add(1, 12);
            Marshal.FinalReleaseComObject(slide);
            Marshal.FinalReleaseComObject(slides);
            deck.SaveAs(file, 24);
        }
        finally
        {
            deck.Close();
            Marshal.FinalReleaseComObject(deck);
            Marshal.FinalReleaseComObject(decks);
            Marshal.FinalReleaseComObject(app);
        }
    }

    private static async Task CheckOptionalPdf(string temp, Library db, byte[] data, Windows.Data.Pdf.PdfDocument rendered)
    {
        var material = new Material("Reference", "https://indico.example/reference.pdf");
        var book = new Book("https://indico.example/event/9", "t", material.Url);
        var slides = new Slides(db, new Network(_ => null, new Payload(data)));
        // Seed damaged bytes directly, before the native loader maps the cached file.
        var hash = await Library.PdfHash(Path.Combine(AppContext.BaseDirectory, "multi-page.pdf"), default);
        var partial = Path.Combine(temp, "truncated.pdf");
        await File.WriteAllBytesAsync(partial, data[..12]);
        db.BindCachedBook(book, partial, hash);
        var path = db.CachePath(book);
        var exact = book with { Version = hash };
        var notebook = db.Open(book with { Deck = Book.Notebook });
        db.Change(notebook, [new(1, null, new("entry", "#111111", 1, [new(.5f, .5f)], "Kept"))]);
        db.SetSlideLink(notebook, 1, new(book.Deck, exact.Version!, 2));
        if (await Slides.TryOpenReference(path) != null || db.Marks(notebook, 1).Single().Text != "Kept")
            throw new Exception("Truncated reference blocked the notebook.");
        using (var broken = new PdfLinks())
            if (broken.Open(path) || broken.Page(1).Count != 0)
                throw new Exception("Broken link reader did not degrade gracefully.");

        var changed = new Slides(db, new Network(_ => null, new Payload([.. data, 10])));
        try
        {
            await changed.RepairReference(exact, material, default);
            throw new Exception("Accepted a different PDF for a versioned reference.");
        }
        catch (InvalidDataException) { }
        if (new FileInfo(path).Length != 12) throw new Exception("Failed recovery changed the cache.");
        await slides.RepairReference(exact, material, default);
        if (await Slides.TryOpenReference(path) == null || db.SlideLink(notebook, 1)?.Version != exact.Version)
            throw new Exception("Original reference was not recovered.");

        using var links = new PdfLinks();
        if (!links.Open(path) || links.Page(99).Count != 0 || !links.PageFailed)
            throw new Exception("Page extraction failure was not reported.");
        using var image = await Slides.Render(rendered, 1, 400);
        _ = links.Page(1);
        if (links.PageFailed || image.Size == 0) throw new Exception("Later pages must still render and parse.");
        Console.WriteLine("PASS corrupt reference recovery, preserved notebook and optional link failures.");
    }

    private static void CheckMcpSettings(string temp)
    {
        const string server = @"C:\Moved folder\IndicoInk.Mcp.exe";
        if (!McpConfig.Arguments("codex", null).SequenceEqual(["mcp", "remove", "indicoink"]) ||
            !McpConfig.Arguments("claude", null).SequenceEqual(["mcp", "remove", "--scope", "user", "indicoink"]) ||
            !McpConfig.Arguments("codex", server).SequenceEqual(["mcp", "add", "indicoink", "--", server]) ||
            !McpConfig.Arguments("claude", server).SequenceEqual(
                ["mcp", "add", "--scope", "user", "--transport", "stdio", "indicoink", "--", server]))
            throw new InvalidDataException("Incorrect MCP user registration command.");

        void Check(string client, string? contents, McpRegistration expected)
        {
            var file = Path.Combine(temp, client + ".fixture");
            if (contents == null) File.Delete(file);
            else File.WriteAllText(file, contents);
            if (McpConfig.Read(client, file) != expected)
                throw new InvalidDataException($"Expected {expected} for {client}.");
        }
        Check("codex", "[mcp_servers.\"indicoink\"]\ncommand = 'C:\\A folder\\IndicoInk.Mcp.exe'", McpRegistration.Installed);
        Check("codex", "# [mcp_servers.indicoink]\n[mcp_servers.other]", McpRegistration.Missing);
        Check("codex", "mcp_servers.indicoink = {command='other.exe'}", McpRegistration.Conflict);
        Check("codex", "[mcp_servers", McpRegistration.Unknown);
        Check("claude", """{"mcpServers":{"indicoink":{"command":"IndicoInk.Mcp.exe"}}}""", McpRegistration.Installed);
        Check("claude", """{"projects":{"example":{"mcpServers":{"indicoink":{}}}}}""", McpRegistration.Missing);
        Check("claude", """{"mcpServers":{"indicoink":{"url":"https://example.org"}}}""", McpRegistration.Conflict);
        Check("claude", "{", McpRegistration.Unknown);
        foreach (var client in new[] { "codex", "claude" }) Check(client, null, McpRegistration.Missing);
        Console.WriteLine("PASS independent MCP user registrations, conflicts, invalid configs and removal.");
    }

    private static void CheckDiagnosticLog(string temp)
    {
        using var db = new Library(Path.Combine(temp, "diagnostics"));
        var path = Path.Combine(db.Folder, "indicoink.log");
        var error = new InvalidOperationException("Private details");
        DiagnosticLog.Record(db.Folder, false, error);
        if (!Directory.Exists(db.Folder) || File.Exists(path))
            throw new Exception("The library folder should exist without a log while logging is off.");

        DiagnosticLog.Record(db.Folder, true, error);
        var entry = File.ReadAllText(path);
        if (!System.Text.RegularExpressions.Regex.IsMatch(entry,
                @"\A\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}Z InvalidOperationException\n\z"))
            throw new Exception("Expected only the UTC timestamp and error type.");
        DiagnosticLog.Record(db.Folder, false, error);
        if (File.ReadAllText(path) != entry)
            throw new Exception("Disabling logging should leave the existing file untouched.");
    }

    private static async Task Run(string temp, string? ppt)
    {
        CheckDiagnosticLog(temp);
        CheckMcpSettings(temp);
        await RevisionChecks.Run(temp);
        await SaveChecks.Run(temp);
        await AgendaSourceChecks.Run(Path.Combine(temp, "agenda-source"));
        foreach (int count in new[] { 2, 3 })
            await MissingOriginal.Check(Path.Combine(temp, $"missing-{count}"), count);
        var data = await File.ReadAllBytesAsync(
            Path.Combine(AppContext.BaseDirectory, "multi-page.pdf")
        );
        using var db = new Library(temp);
        var uri = "https://indico.example/event/9";
        var mat = new Material("Slides", "https://indico.example/slides.pdf", "application/pdf");
        var talk = new Talk("t", "Workshop", "", "", "", "", "", uri, [mat]);
        db.Save(new(uri, "Workshop", "", "UTC", [talk]));
        var fetch = new Payload(data);
        var slides = new Slides(db, new Network(_ => null, fetch));
        var b = new Book(uri, talk.Id, mat.Url);
        ReaderSearchChecks.Run(Path.Combine(temp, "reader-search"));
        await CheckAccess(db, uri, data);
        await GoogleSlidesChecks.Run(temp, data);
        await CheckPowerPoint(Path.Combine(temp, "conversion"), data);
        var file = await slides.Fetch(b, mat, default);
        var doc = await Slides.Open(file);
        if (doc.PageCount != 3)
            throw new InvalidDataException("Expected three native PDF pages.");
        await BuildDetectorChecks.Run(temp);
        await CheckOptionalPdf(temp, db, data, doc);
        var again = await slides.Fetch(b, mat, default);
        if (fetch.Requests != 1 || again != file)
            throw new Exception("Offline cache miss.");
        await DownloadScopeChecks.Run(db, uri, talk, mat);
        var workshop = new Conference(uri, "Workshop", "", "UTC", [
            talk,
            talk with { Id = "2", Materials = [mat, mat with { Url = uri + "/two.pdf" }] },
            talk with { Id = "3", Archived = true },
        ]);
        var batch = DownloadBatch.Choices(workshop, workshop.Talks, talk.Day, workshop.Talks, db.AvailableOffline)[0];
        var failed = await batch.Attempt(job => job.Talk.Id == talk.Id
            ? slides.Fetch(b, job.Deck, default)
            : Task.FromException(new IOException("Offline")), _ => { }, default);
        if (failed.Count != 2 || batch.Available != 1 || batch.Total != 3 || fetch.Requests != 1)
            throw new Exception("Bulk results lost a failure or missed the cache.");
        var retried = new List<DownloadBatch.Job>();
        var remaining = await batch.Attempt(job =>
        {
            retried.Add(job);
            return Task.CompletedTask;
        }, _ => { }, default);
        if (!retried.SequenceEqual(failed.Select(f => f.Job)) || remaining.Count != 0 || batch.Available != 3)
            throw new Exception("Retry must fetch only failed jobs, including duplicate deck titles.");
        Console.WriteLine("PASS offline batch failures and selective retry.");
        using var stream = await Slides.Render(doc, 1, 800);
        using var buffer = stream.AsStreamForRead();
        using var image = new Bitmap(buffer);
        using var output = new Bitmap(image);
        using (var gfx = Graphics.FromImage(output))
        {
            Artwork.Paint(
                gfx,
                new("p", "#ff0000", 6, [new(.25f, .4f), new(.75f, .4f)]),
                image.Width,
                image.Height
            );
        }
        var pixel = output.GetPixel(image.Width / 2, (int)(image.Height * .4));
        if (pixel.R < 200 || pixel.G > 60)
            throw new Exception("Expected red vector ink over the PDF.");
        Console.WriteLine(
            "PASS native PDF download, validation, offline cache, page rendering and stroke compositing."
        );
        using (var darkSlide = new Bitmap(400, 200))
        using (var gfx = Graphics.FromImage(darkSlide))
        {
            gfx.Clear(Color.Black);
            Artwork.Paint(gfx, new("note", "#202124", 1, [new(.9f, .96f)], "First line\nSecond line", .3f), 400, 200);
            // The whole card shifts inward from the lower right. Sample its blank padding
            // and check both text lines so bare black text on a black slide cannot pass.
            if (darkSlide.GetPixel(285, 196).R < 215 || darkSlide.GetPixel(275, 196).R != 0)
                throw new Exception("Exported note backing is missing or extends past its expected bounds.");
            var textRows = Enumerable.Range(0, 196).Where(y =>
                Enumerable.Range(289, 83).Any(x => darkSlide.GetPixel(x, y).R < 128) &&
                darkSlide.GetPixel(285, y).R > 215).ToList();
            if (!textRows.Zip(textRows.Skip(1)).Any(pair => pair.Second > pair.First + 1))
                throw new Exception("Both lines should be legible on the dark slide.");
        }
        Console.WriteLine("PASS exported multiline note contrast and placement at the page edge.");
        using (var page = new Bitmap(400, 200))
        {
            var first = "First\n\n```\n" + string.Concat(Enumerable.Repeat("literal [link](url)\n", 100)) + "Last";
            var second = first + " <more>";
            var overflow = new List<string>();
            var mark = new Mark("a", "#222222", 1, [new(.8f, .95f)], first, .3f);
            Artwork.ExportPng(page, [mark, mark with { Id = "b", Text = "Fits" }, mark with { Id = "c", Text = second }], 400, overflow);
            if (!overflow.SequenceEqual([first, second]) || Artwork.FullNotes([]) != "" ||
                Artwork.FullNotes(overflow) != $"\n**Full note**\n\n````\n{first}\n````\n\n**Full note**\n\n````\n{second}\n````\n")
                throw new Exception("Oversized notes must be included in full with literal line breaks and markup.");
            Console.WriteLine("PASS only oversized cards are included as full text in reading order.");
        }
        using (var sheet = new Bitmap(400, 200))
        using (var gfx = Graphics.FromImage(sheet))
        {
            Artwork.Paint(gfx, new("green", "#107c10", 1, [new(0, 0)], "Note", .4f), 400, 200);
            var paper = sheet.GetPixel(150, 5);
            if (paper.G <= paper.R + 20 || paper.G <= paper.B + 20 || paper.R < 175)
                throw new Exception("Expected a pale green background for the green note.");
        }
        // The API takes a logical render width. Exercise physical rasters from
        // both standard and scaled displays with a mark directly on a PDF target.
        foreach (var rasterWidth in new[] { 1600, 2000, 2400 })
        {
            using var raster = new Bitmap(rasterWidth, rasterWidth * 9 / 16);
            raster.SetResolution(96f * rasterWidth / 1600, 96f * rasterWidth / 1600);
            using (var gfx = Graphics.FromImage(raster))
            {
                gfx.Clear(Color.White);
                gfx.FillRectangle(Brushes.Blue, raster.Width * .94f, raster.Height * .88f,
                    raster.Width * .05f, raster.Height * .1f);
            }
            Mark dot = new("right-edge", "#ff0000", 12, [new(.965f, .93f)]);
            using var png = new MemoryStream(Artwork.ExportPng(raster, [dot], 1600));
            using var exported = new Bitmap(png);
            if (exported.Size != new Size(1600, 900) || exported.GetPixel(1517, 819).B < 240
                || exported.GetPixel(1517, 819).R > 15 || exported.GetPixel(1544, 837).G > 15
                || exported.GetPixel(1544, 837).R < 240)
                throw new Exception($"Right-edge content or ink misaligned for {rasterWidth}px source, {exported.Size} output.");
        }
        Console.WriteLine("PASS complete widescreen slide and right-edge ink at 100%, 125% and 150% raster scales.");
        var id = db.Open(b);
        db.Change(id, [new(1, null, new("s", "#111111", 2, [new(.5f, .5f)]))]);
        var original = b with { Version = db.CachedVersion(b) };
        var newPdf = Path.Combine(temp, "updated.pdf");
        File.Copy(file, newPdf);
        File.AppendAllText(newPdf, "\n% fixture revision\n");
        var newHash = await Library.PdfHash(newPdf, default);
        db.BindCachedBook(b, newPdf, newHash);
        if (
            !File.Exists(db.CachePath(b))
            || !File.Exists(db.CachePath(original))
            || db.AnnotatedVersions(b).Single() != original
            || db.Marks(db.Open(original), 1).Single().Id != "s"
            || db.Pages(db.Open(b)).Count != 0
        )
            throw new Exception("Replacement did not switch the book atomically.");
        Console.WriteLine(
            "PASS deck replacement opens new slides and preserves the original PDF and ink."
        );
        if (ppt != null)
        {
            var power = new Material("Talk.pptx", "https://indico.example/talk.pptx");
            var converter = new Slides(
                db,
                new Network(_ => null, new Payload(await File.ReadAllBytesAsync(ppt)))
            ) { ConfirmPowerPoint = () => Task.FromResult(PowerPointChoice.Convert) };
            var result = await converter.Fetch(new(uri, "t", power.Url), power, default);
            if ((await Slides.Open(result)).PageCount != 1)
                throw new InvalidDataException("Expected one converted slide.");
            Console.WriteLine(
                "PASS installed PowerPoint converts a downloaded presentation into a cached native PDF."
            );
        }
    }

    private static async Task CheckAccess(Library db, string uri, byte[] pdf)
    {
        var mat = new Material("TaoHan.pdf", "https://indico.example/attachments/185684/255690/TaoHan.pdf");
        var book = new Book(uri, "t", mat.Url);
        int verifications = 0;
        async Task Verify(Uri resource, Stream stream, CancellationToken token)
        {
            if (resource.AbsoluteUri != mat.Url) throw new Exception("Unexpected verification URL.");
            verifications++;
            await stream.WriteAsync(pdf, token);
        }
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            var denied = new Slides(db, new Network(_ => null, new Denied(code, false)), Verify);
            try { await denied.Fetch(book, mat, default); throw new Exception("Expected a private deck."); }
            catch (KeyRequiredException) { }
        }
        var challenged = new Slides(db, new Network(_ => null, new Denied(HttpStatusCode.Forbidden, true)), Verify);
        var verified = await challenged.Fetch(book, mat, default);
        if ((await Slides.Open(verified)).PageCount != 3 || await challenged.Fetch(book, mat, default) != verified
            || verifications != 1) throw new Exception("Expected verification once and offline reuse.");
        Console.WriteLine("PASS public PDF browser challenge, native validation, cache and private 401/403 handling.");
    }

    private sealed class Denied(HttpStatusCode code, bool challenge) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = new HttpResponseMessage(code);
            if (challenge) response.Headers.Add("Cf-Mitigated", "challenge");
            return Task.FromResult(response);
        }
    }

    private sealed class Payload(byte[] value) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken token
        )
        {
            Requests++;
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(value) }
            );
        }
    }
}
