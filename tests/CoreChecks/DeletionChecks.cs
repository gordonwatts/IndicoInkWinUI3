using IndicoInk;
using IndicoInk.Core;

internal static class DeletionChecks
{
    internal static async Task Run(Conference ev, Book deck, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-deletion-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
            var workspace = FolderSync.Exchange(new(folder, null)).Workspace;
            var connection = new SyncConnection(folder, workspace);
            using var a = new Library(Path.Combine(root, "a"));
            using var b = new Library(Path.Combine(root, "b"));
            using var fresh = new Library(Path.Combine(root, "fresh"));
            var other = ev with { Url = ev.Url + "2", Title = "Keep this conference" };
            var book = deck with { Deck = Book.Notebook };
            var keep = book with { Event = other.Url };
            static void Write(Library db, Book book, string text) =>
                db.Change(db.Open(book), [new(1, null, new(Mark.NewId(), "#111111", 2, [new(.2f, .3f)], text))]);
            static void Receive(Library db, SyncFile[] files)
            {
                db.ImportSync(files.Select(f => (f.Id, f.Body!)).ToArray());
                while (db.ImportSync([]) != 0) { }
            }
            FolderResult Exchange(FolderRequest request)
            {
                var result = FolderSync.Exchange(request);
                if (result.Error != null)
                    throw new IOException(result.Error);
                return result;
            }
            SyncFile[] Publish(Library db)
            {
                var files = db.SyncOutbox(8).ToArray();
                foreach (var id in Exchange(new(folder, workspace, Publish: files)).Published)
                    db.PublishedSync(id);
                return files;
            }
            void Clean(Library db)
            {
                var retired = db.RetiredBatches(100);
                Exchange(new(folder, workspace, Retire: [.. retired]));
                foreach (var batch in retired)
                    db.RetiredSync(batch.Id);
            }
            SyncFile[] ReadAll() => Exchange(new(folder, workspace,
                Read: Exchange(new(folder, workspace, List: true)).Files)).Files;
            static Task<bool> Accept(string title, string body, string button) => Task.FromResult(true);

            a.Save(ev);
            a.Save(other);
            a.Bookmark(ev.Url, deck.Talk, true);
            Write(a, book, "remove-this-text");
            Write(a, keep, "preserved");
            a.ConnectSync(connection);
            b.ConnectSync(connection);
            var history = Publish(a);
            Receive(b, history);
            var card = a.Summaries(default).Single(s => s.Url == ev.Url);
            var canceled = await ConferenceRemoval.Request(a, card, true, (title, message, button) =>
            {
                check(title.Contains(ev.Title) && message.Contains("all devices syncing this library")
                    && button == "Delete on all devices", "shared deletion names conference and affected scope");
                return Task.FromResult(false);
            }, default);
            check(!canceled && a.Get(ev.Url) != null && a.PendingSync == 0, "cancel queues no deletion");

            var cached = b.CachePath(deck with { Version = new string('a', 64) });
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            File.WriteAllText(cached, "old marked-up PDF");
            await ConferenceRemoval.Request(b, card, false, Accept, default);
            check(b.Get(ev.Url) != null && b.Events().All(e => e.Url != ev.Url) && b.PendingSync == 0,
                "hide is local and keeps notes accessible");
            b.Setting("folderSync", connection with { Paused = true });
            Write(b, book, "offline-edit");
            Write(b, keep, "retained-offline");
            var delayed = b.SyncOutbox(8).ToArray();
            await ConferenceRemoval.Request(a, card, true, Accept, default);
            var deletion = Publish(a);
            using (var restarted = new Library(a.Folder))
            {
                var retired = restarted.RetiredBatches(1).Single();
                var conflict = FolderSync.Exchange(new(folder, workspace,
                    Retire: [retired with { Digest = "mismatch" }]));
                check(conflict.Error != null && ReadAll().Any(f => f.Id == retired.Id),
                    "cleanup survives a restart and refuses to remove changed files");
            }
            Clean(a);
            check(!ReadAll().Any(f => f.Body!.Contains("remove-this-text")) && b.Get(ev.Url) != null,
                "history is scrubbed while paused device retains its local copy");
            b.Setting("folderSync", connection);
            Receive(b, deletion);
            check(!File.Exists(cached) && b.Annotated(ev.Url).Count == 0 && b.Bookmarks(ev.Url).Count == 0
                && b.Get(ev.Url) == null && b.PendingSync == 1, "hidden event and queued edits go, other work survives");
            Publish(b);
            Clean(b);
            Exchange(new(folder, workspace, Publish: delayed));
            Receive(a, ReadAll());
            Clean(a);
            fresh.ConnectSync(connection);
            Receive(fresh, ReadAll());
            check(fresh.Get(ev.Url) == null && fresh.Marks(fresh.Open(keep), 1).Count == 2
                && !ReadAll().Any(f => f.Body!.Contains("offline-edit")),
                "new peer recovers unrelated history after delayed mixed-file cleanup");

            a.Save(ev);
            Write(a, book, "new notes");
            var reopened = Publish(a);
            using var late = new Library(Path.Combine(root, "late"));
            late.ConnectSync(connection);
            Receive(late, history);
            Receive(late, reopened);
            Receive(late, deletion);
            Receive(late, history);
            Receive(late, delayed);
            check(late.Marks(late.Open(book), 1).Single().Text == "new notes" && late.Bookmarks(ev.Url).Count == 0,
                "reopening starts fresh even when old edits and the deletion arrive last");
            a.DeleteEverywhere(ev.Url);
            Receive(late, Publish(a));
            Receive(late, reopened);
            check(late.Get(ev.Url) == null, "a second deletion suppresses the reopened generation");

            using var local = new Library(Path.Combine(root, "local"));
            local.Save(ev);
            await ConferenceRemoval.Request(local, local.Summaries(default).Single(), false, Accept, default);
            check(local.Get(ev.Url) == null && local.PendingSync == 0, "unpaired deletion stays local");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
