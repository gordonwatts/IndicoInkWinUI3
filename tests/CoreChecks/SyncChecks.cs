using System.Diagnostics;
using IndicoInk.Core;

internal static class SyncChecks
{
    private static void CheckSparseAndOversizedNotes(string root, Conference conference, Book deck,
        SyncConnection connection, Action<bool, string> check)
    {
        var left = Path.Combine(root, "sparse-left");
        var right = Path.Combine(root, "sparse-right");
        var book = deck with { Deck = Book.Notebook };
        var first = new SlideReference(deck.Deck, new string('a', 64), 1);
        var second = first with { Slide = 2 };
        static Mark Note(string text) => new(Mark.NewId(), "#111111", 2, [new(.2f, .2f)], text);
        static (Guid Id, string Body)[] Deliver(Library from, Library to)
        {
            var files = from.SyncOutbox(8).Select(file => (file.Id, file.Body!)).ToArray();
            foreach (var file in files)
                from.PublishedSync(file.Id);
            to.ImportSync(files);
            while (to.ImportSync([]) > 0) { }
            return files;
        }
        void CheckOrder(Library db)
        {
            var id = db.Open(book);
            check(db.Pages(id).SequenceEqual(new[] { 1, 2 })
                && db.Marks(id, 1).Single().Text == "A" && db.SlideLink(id, 1) == first
                && db.Marks(id, 2).Single().Text == "B" && db.SlideLink(id, 2) == second,
                "a sparse notebook and a remote append converge with their original slide references");
        }

        (Guid Id, string Body)[] outgoing, incoming;
        using (var a = new Library(left))
        using (var b = new Library(right))
        {
            a.Save(conference);
            a.ConnectSync(connection);
            b.ConnectSync(connection);
            a.SetSlideLink(a.Open(book), 1, second);
            a.Change(a.Open(book), [new(3, null, Note("A"))]);
            a.SetSlideLink(a.Open(book), 3, first);
            outgoing = Deliver(a, b);
            b.Change(b.Open(book), [new(2, null, Note("B"))]);
            b.SetSlideLink(b.Open(book), 2, second);
            incoming = Deliver(b, a);
            CheckOrder(a);
            CheckOrder(b);
        }
        using (var a = new Library(left))
        using (var b = new Library(right))
        {
            check(a.ImportSync(incoming) == 0 && b.ImportSync(outgoing) == 0,
                "duplicate sparse notebook batches are ignored after restart");
            CheckOrder(a);
            CheckOrder(b);
            var id = a.Open(book);
            var old = a.Marks(id, 1).Single();
            var tooLong = old with { Text = new string('x', 65537) };
            var atLimit = Note(new string('x', 65536));
            a.Change(id, [new(1, old, tooLong), new(2, null, atLimit), new(2, null, Note("ordinary"))]);
            Deliver(a, b);
            var received = b.Marks(b.Open(book), 2);
            check(received.Any(m => m.Text == atLimit.Text) && received.Any(m => m.Text == "ordinary")
                && b.Marks(b.Open(book), 1).Single().Text == "A",
                "valid edits, including 65,536 characters, publish independently of a rejected note");
            check(a.Marks(id, 1).Single().Text == tooLong.Text && a.PendingSync == 0
                && a.SyncOutbox(8).Count == 0 && a.LocalOnlyChanges().Single().Location.Contains("notebook page 1"),
                "an oversized note stays local with an actionable warning and no retry loop");
        }
        using (var a = new Library(left))
        using (var b = new Library(right))
        {
            var id = a.Open(book);
            var old = a.Marks(id, 1).Single();
            var longer = old with { Text = old.Text + "!" };
            a.Change(id, [new(1, old, longer)]);
            a.Change(id, [new(1, longer, old with { Text = "corrected" })]);
            Deliver(a, b);
            check(a.LocalOnlyChanges().Count == 0 && b.Marks(b.Open(book), 1).Single().Text == "corrected",
                "correction bypasses local-only ancestors across restarts and in the same batch");

            a.Change(id, [new(3, null, Note("left"))]);
            b.Change(b.Open(book), [new(3, null, Note("right"))]);
            Deliver(a, b);
            Deliver(b, a);
            b.Change(b.Open(book), [new(5, null, Note("after concurrent pages"))]);
            Deliver(b, a);
            foreach (var db in new[] { a, b })
                check(db.Marks(db.Open(book), 5).Single().Text == "after concurrent pages",
                    "a new page follows both concurrent pages even when their sort positions tie");
        }
    }

    internal static async Task RunApp(string executable, Conference conference, Book deck, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-sync-app-").FullName;
        var processes = new List<Process>();
        try
        {
            var exchange = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var ct = timeout.Token;
            // Use the actual app executable to pair the folder and verify its worker startup.
            var result = await FolderSync.Run(executable, new(exchange, null), ct);
            if (result.Error != null || result.Workspace == Guid.Empty)
                throw new IOException(result.Error ?? "The WinUI folder worker could not create a library.");
            using var first = new Library(Path.Combine(root, "first"));
            using var second = new Library(Path.Combine(root, "second"));
            first.Save(conference);
            var notebook = deck with { Deck = Book.Notebook };
            first.Change(first.Open(notebook), [new(1, null,
                new(Mark.NewId(), "#111111", 2, [new(.4f, .4f)], "From the other profile"))]);
            foreach (var profile in new[] { first, second })
            {
                profile.ConnectSync(new(exchange, result.Workspace));
                var settings = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                settings.Environment["INDICOINK_NATIVE_DATA"] = profile.Folder;
                processes.Add(Process.Start(settings) ?? throw new IOException("Could not launch the WinUI app."));
            }
            while (second.Get(conference.Url) == null || second.Marks(second.Open(notebook), 1).Count == 0)
            {
                if (processes.Any(p => p.HasExited))
                    throw new IOException("A WinUI test instance exited before syncing.");
                await Task.Delay(300, ct);
            }
            check(second.Marks(second.Open(notebook), 1).Single().Text == "From the other profile",
                "two running WinUI instances exchange an editable notebook through the app worker");

            // Let startup reconciliation complete before checking for extra scans.
            await Task.Delay(1500, ct);
            var checkedBefore = second.Setting<System.Text.Json.JsonElement>("syncActivity").GetProperty("Checked").GetString();
            var outside = Path.Combine(root, "outside");
            using var publisher = new Library(outside);
            publisher.Save(conference);
            publisher.Change(publisher.Open(notebook), [new(1, null,
                new(Mark.NewId(), "#111111", 2, [new(.2f, .4f)], "Arrived while idle"))]);
            publisher.ConnectSync(new(exchange, result.Workspace));
            var clock = Stopwatch.StartNew();
            var published = await FolderSync.Run(executable, new(exchange, result.Workspace,
                Publish: [.. publisher.SyncOutbox(8)]), ct);
            if (published.Published.Length == 0)
                throw new IOException(published.Error ?? "The outside profile did not publish.");
            while (!second.Marks(second.Open(notebook), 1).Any(mark => mark.Text == "Arrived while idle")
                && !second.Marks(second.Open(notebook), 2).Any(mark => mark.Text == "Arrived while idle"))
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(8))
                    throw new TimeoutException("A new file did not trigger an import before the old scan interval.");
                await Task.Delay(100, ct);
            }
            check(true, $"incoming files wake the idle watcher in {clock.Elapsed.TotalMilliseconds:F0} ms");
            // The activity record changes on full scans, including empty ones.
            await Task.Delay(TimeSpan.FromSeconds(17), ct);
            var checkedAfter = second.Setting<System.Text.Json.JsonElement>("syncActivity").GetProperty("Checked").GetString();
            check(checkedBefore != null && checkedBefore == checkedAfter,
                "watcher delivery uses targeted reads and the app stays idle across the old scan interval");
        }
        finally
        {
            foreach (var process in processes)
            {
                using (process)
                {
                    if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(3000)))
                    {
                        process.Kill();
                        process.WaitForExit(3000);
                    }
                }
            }
            Directory.Delete(root, true);
        }
    }

    internal static async Task Run(Conference conference, Book source, Action<bool, string> check)
    {
        SyncBatchChecks.Run(check);
        await SyncVersionChecks.Run(conference, source, check);
        await DeletionChecks.Run(conference, source, check);
        var root = Directory.CreateTempSubdirectory("IndicoInk-sync-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "exchange")).FullName;
            var left = Path.Combine(root, "tablet");
            var right = Path.Combine(root, "laptop");
            var executable = Environment.ProcessPath!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var ct = timeout.Token;
            async Task<FolderResult> Exchange(FolderRequest request)
            {
                var result = await FolderSync.Run(executable, request, ct);
                if (result.Error != null)
                    throw new IOException(result.Error);
                return result;
            }
            var preview = await Exchange(new(folder, null, Pairing: PairingMode.Preview));
            check(preview.Workspace == Guid.Empty && !Directory.EnumerateFileSystemEntries(folder).Any(),
                "canceling after a folder preview leaves the empty folder untouched");
            var workspace = (await Exchange(new(folder, null, Pairing: PairingMode.Create))).Workspace;
            check(workspace != Guid.Empty, "a separate process pairs a disposable folder");
            var manifest = Path.Combine(folder, "workspace.json");
            var originalManifest = await File.ReadAllBytesAsync(manifest, ct);
            var entries = Directory.GetFileSystemEntries(folder).Order().ToArray();
            var joinPreview = await Exchange(new(folder, null, Pairing: PairingMode.Preview));
            var previewedManifest = await File.ReadAllBytesAsync(manifest, ct);
            check(entries.SequenceEqual(Directory.GetFileSystemEntries(folder).Order())
                && originalManifest.SequenceEqual(previewedManifest),
                "canceling a join preview leaves the existing library and its manifest unchanged");
            check(joinPreview.Workspace == workspace
                && (await FolderSync.Run(executable, new(folder, null, Pairing: PairingMode.Create), ct)).Error != null,
                "preview identifies an existing library and create cannot silently join it");
            TalkWarningChecks.Run(root, conference, new(folder, workspace), check);
            CheckSparseAndOversizedNotes(root, conference, source, new(folder, workspace), check);
            var unrelated = Directory.CreateDirectory(Path.Combine(root, "unrelated")).FullName;
            var other = await Exchange(new(unrelated, null));
            check(other.Workspace != workspace && (await FolderSync.Run(executable, new(unrelated, workspace), ct)).Error != null,
                "pairing refuses a different library UUID");
            var notebook = source with { Deck = Book.Notebook };
            var unknown = source with { Version = Book.UnknownVersion };
            var testBytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "multi-page.pdf"), ct);
            async Task<Book> Cache(Library library, string suffix, bool select)
            {
                var pending = library.CachePath(source) + ".download";
                Directory.CreateDirectory(Path.GetDirectoryName(pending)!);
                await File.WriteAllBytesAsync(pending, [.. testBytes, .. System.Text.Encoding.UTF8.GetBytes(suffix)], ct);
                var hash = await Library.PdfHash(pending, ct);
                library.BindCachedBook(source, pending, hash, select: select);
                File.Delete(pending);
                return source with { Version = hash };
            }
            static Mark Note(string text) => new(Mark.NewId(), "#111111", 2, [new(.25f, .25f)], text);
            async Task Publish(Library library)
            {
                while (library.PendingSync > 0)
                {
                    var result = await Exchange(new(folder, workspace, Publish: [.. library.SyncOutbox(16)]));
                    if (result.Published.Length == 0)
                        throw new IOException("The worker did not publish queued records.");
                    foreach (var id in result.Published)
                        library.PublishedSync(id);
                }
            }
            async Task Receive(Library library, bool reverse = false)
            {
                var seen = library.SeenSyncFiles();
                var files = (await Exchange(new(folder, workspace, List: true))).Files
                    .Where(f => !seen.Contains(f.Id));
                if (reverse)
                    files = files.Reverse();
                foreach (var part in files.Chunk(8))
                {
                    var read = (await Exchange(new(folder, workspace, Read: part))).Files
                        .Select(f => (f.Id, f.Body!)).ToArray();
                    library.ImportSync(read);
                    while (library.ImportSync([]) > 0) { }
                    check(library.ImportSync(read) == 0, "duplicate delivery is idempotent");
                }
                library.ImportSync([]);
                check(library.WaitingSync == 0, "deferred edits materialize once their agenda arrives");
            }

            Book original;
            Mark shared;
            using (var tablet = new Library(left))
            {
                tablet.Save(conference);
                tablet.Bookmark(source.Event, source.Talk, true);
                // A workspace with no original cached bytes must remain explicitly unknown.
                tablet.Change(tablet.Open(unknown), [new(1, null, Note("Legacy ink"))]);
                var legacy = tablet.CachePath(source);
                Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
                await File.WriteAllBytesAsync(legacy, testBytes, ct);
                check(tablet.AnnotatedPdfPath(unknown) == legacy, "unknown slides use the unselected legacy cache");
            }
            using (var tablet = new Library(left))
            {
                check(tablet.AnnotatedPdfPath(unknown) == tablet.CachePath(source)
                    && File.Exists(tablet.AnnotatedPdfPath(unknown)), "legacy path survives restart");
                original = await Cache(tablet, "", select: true);
                check(tablet.AnnotatedPdfPath(original) == tablet.CachePath(source)
                    && !File.Exists(tablet.AnnotatedPdfPath(unknown)), "selection blocks legacy fallback");
                shared = Note("Shared text");
                tablet.Change(tablet.Open(original), [new(1, null, shared)]);
                tablet.Change(tablet.Open(notebook), [new(1, null, Note("First page"))]);
                tablet.Touch(source.Event);
                tablet.SetSlideLink(tablet.Open(notebook), 1, new(original.Deck, original.Version!, 1));
                check(tablet.SyncPreview() == (1, 1, 3), "pairing preview counts the agendas, bookmarks and marked pages");
                tablet.ConnectSync(new(folder, workspace));
                check(tablet.PendingSync > 0, "original library is queued on first connection");
            }
            using var laptop = new Library(right);
            laptop.ConnectSync(new(folder, workspace));
            using var reopened = new Library(left);
            await Publish(reopened);
            // Simulate interruption after a worker read but before the database transaction.
            using (var interrupted = new Library(Path.Combine(root, "interrupted")))
            {
                interrupted.ConnectSync(new(folder, workspace));
                var files = (await Exchange(new(folder, workspace, List: true))).Files;
                var read = await Exchange(new(folder, workspace, Read: FolderSync.NextBatch(files, null)));
                check(read.Files.Length > 0 && interrupted.SeenSyncFiles().Count == 0,
                    "a completed read alone does not acknowledge a batch");
            }
            using (var restarted = new Library(Path.Combine(root, "interrupted")))
            {
                await Receive(restarted);
                check(restarted.Marks(restarted.Open(original), 1).Single().Text == "Shared text"
                    && restarted.PendingSync == 0, "interrupted delivery recovers once without echo after restart");
            }
            await Receive(laptop, reverse: true);
            var initial = reopened.ConferenceHistory().Single();
            var received = laptop.ConferenceHistory().Single();
            check(initial.LastOpened != null && received.LastOpened == null
                && initial.LastAnnotated != null && received.LastAnnotated == initial.LastAnnotated,
                "sync seeds original edit times but keeps opens local");
            check(laptop.Events().Single().Url == source.Event && laptop.Bookmarks(source.Event).Contains(source.Talk),
                "a fresh profile discovers the agenda and bookmark");
            check(!File.Exists(laptop.CachePath(original)) && laptop.Marks(laptop.Open(original), 1).Single().Text == "Shared text",
                "editable marks arrive without copying PDF cache bytes");
            var absent = laptop.CachePath(original);
            check(laptop.CachedVersion(source) == null && laptop.AnnotatedPdfPath(original) == absent,
                "a missing exact revision remains pinned without a selection");
            using (var restarted = new Library(right))
                check(restarted.AnnotatedPdfPath(original) == absent, "missing original path survives restart");
            check(reopened.VersionDetails(original) is (1, not null) && laptop.VersionDetails(original) == (1, null),
                "saved versions show annotated page counts and a file date only where the PDF exists");
            check(laptop.SlideLink(laptop.Open(notebook), 1) == new SlideReference(original.Deck, original.Version!, 1),
                "a notebook reference retains the original slide version");

            var leftNote = Note("Tablet's offline page");
            check(!laptop.HasNoteReviews() && !laptop.UndoClearedBySync(laptop.Open(original)),
                "routine sync leaves an empty history unexplained and raises no duplicate review");
            var rightNote = Note("Laptop's offline page");
            foreach (var (device, text, page) in new[] { (reopened, "Tablet text", leftNote), (laptop, "Laptop text", rightNote) })
            {
                var deck = device.Open(original);
                device.Change(deck, [new(1, shared, shared with { Text = text }), new(1, null, Note(text + " stroke") with { Text = null })]);
                var notes = device.Open(notebook);
                device.Change(notes, [new(2, null, page)]);
                device.SetSlideLink(notes, 2, new(original.Deck, original.Version!, device == reopened ? 1 : 2));
                device.SaveView(deck, new(2, 1.75f));
            }
            var newer = await Cache(laptop, "\n% new bytes\n", select: true);
            void CheckPaths(Library library)
            {
                check(library.AnnotatedPdfPath(original) == library.CachePath(original)
                    && library.AnnotatedPdfPath(original) != library.CachePath(newer)
                    && library.AnnotatedPdfPath(unknown) == library.CachePath(unknown)
                    && !File.Exists(library.AnnotatedPdfPath(unknown)),
                    "original and unknown annotations stay off replacement slides");
            }
            CheckPaths(laptop);
            using (var restarted = new Library(right))
                CheckPaths(restarted);
            check(laptop.Pages(laptop.Open(newer)).Count == 0, "updated bytes open with a separate annotation workspace");
            await Publish(reopened);
            await Publish(laptop);
            var latestEdit = new[] { reopened, laptop }.Max(db => db.ConferenceHistory().Single().LastAnnotated);
            await Receive(reopened, reverse: true);
            await Receive(laptop);
            foreach (var device in new[] { reopened, laptop })
            {
                check(device.ConferenceHistory().Single().LastAnnotated == latestEdit,
                    "concurrent edits retain the newest original timestamp despite reverse delivery");
                var merged = device.Marks(device.Open(original), 1);
                var review = device.NoteReviews().Single();
                check(device.HasNoteReviews() && review.Book == original && review.Page == 1 &&
                    review.Copies.Order().SequenceEqual(new[] { "Laptop text", "Tablet text" }),
                    "review locates both competing notes on the exact revision without needing the PDF");
                check(device.UndoClearedBySync(device.Open(original)) && !device.UndoClearedBySync(device.Open(newer)),
                    "merge explains lost Undo only on the affected revision");
                device.AcknowledgeReviews([review]);
                check(!device.HasNoteReviews() && device.Marks(device.Open(original), 1).Count == 4,
                    "acknowledging duplicate notes leaves both intact");
                check(merged.Count == 4 && merged.Select(m => m.Text).OfType<string>().Order().SequenceEqual(
                    new[] { "Laptop text", "Tablet text" }), "offline strokes merge and both edited text notes survive");
                var notes = device.Open(notebook);
                check(device.Pages(notes).SequenceEqual(new[] { 1, 2, 3 }), "both independently appended notebook pages survive");
                foreach (int page in new[] { 2, 3 })
                {
                    var text = device.Marks(notes, page).Single().Text;
                    var link = device.SlideLink(notes, page);
                    check(link != null && link.Version == original.Version && link.Slide == (text == leftNote.Text ? 1 : 2),
                        "reordering keeps the notebook page and its reference together");
                }
                check(device.View(device.Open(original)).Zoom == 1.75f && !device.HasHistory(device.Open(original), false),
                    "the local viewport is preserved and stale undo is cleared after merge");
                check(device.Marks(device.Open(unknown), 1).Single().Text == "Legacy ink",
                    "legacy ink without original bytes does not attach to a later download");
            }
            var oldStroke = reopened.Marks(reopened.Open(original), 1).First(m => m.Text == null);
            reopened.Change(reopened.Open(original), [new(1, oldStroke, null)]);
            check(!reopened.UndoClearedBySync(reopened.Open(original)) && reopened.HasHistory(reopened.Open(original), false),
                "a new local edit restores normal Undo");
            await Publish(reopened);
            await Receive(laptop);
            check(laptop.Marks(laptop.Open(original), 1).All(m => m.Id != oldStroke.Id), "an observed erase propagates");
            check(reopened.History(reopened.Open(original), redo: false) == 1 && reopened.PendingSync > 0,
                "local undo queues a new edit");
            check(!reopened.UndoClearedBySync(reopened.Open(original)), "normal exhaustion of Undo stays unexplained");
            await Publish(reopened);
            await Receive(laptop);
            check(laptop.Marks(laptop.Open(original), 1).Count(m => m.Id == oldStroke.Id) == 1
                && laptop.PendingSync == 0 && laptop.SyncOutbox(8).Count == 0,
                "the remote undo restores the stroke once without publishing an echo");
            reopened.Delete(source.Event);
            check(reopened.Events().Count == 0 && laptop.Events().Count == 1, "hiding a conference affects only the local library");
            reopened.Touch(source.Event);
            check(reopened.Events().Count == 1, "opening a hidden conference restores its local visibility");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
