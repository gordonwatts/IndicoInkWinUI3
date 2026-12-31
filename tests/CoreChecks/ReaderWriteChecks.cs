using IndicoInk.Core;
using Microsoft.Data.Sqlite;

internal static class ReaderWriteChecks
{
    internal static async Task Run(Conference conference, Book book, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-writes-");
        try
        {
            CheckTextEdits(Path.Combine(root.FullName, "text"), conference, book, check);
            var local = Path.Combine(root.FullName, "writer");
            var other = Path.Combine(root.FullName, "peer");
            var sync = new SyncConnection(root.FullName, Guid.NewGuid());
            book = book with { Version = new string('a', 64) };
            using (var db = new Library(local))
            {
                db.Save(conference);
                db.ConnectSync(sync);
                var id = db.Open(book);
                int published = 0, errors = 0;
                var writes = new ReaderWrites(local, () => published++, _ => errors++);
                using var blocker = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(local, "library.sqlite3"), Pooling = false,
                }.ToString());
                blocker.Open();
                using var transaction = blocker.BeginTransaction(deferred: false);
                var marks = Enumerable.Range(0, 32).Select(i => new Mark(Mark.NewId(), "#111111", 2,
                    Enumerable.Repeat(new Sample(.2f, .3f), i == 8 ? 3000 : 2).ToList())).ToArray();
                bool fail = true;
                foreach (var stroke in marks)
                    writes.Enqueue(writer =>
                    {
                        writer.Change(id, [new(1, null, stroke)]);
                        if (stroke == marks[10] && fail)
                        {
                            fail = false;
                            throw new IOException("Simulated save failure");
                        }
                    });
                var pending = writes.Flush();
                await Task.Delay(250);
                check(!pending.IsCompleted && db.Marks(id, 1).Count == 0,
                    "handwriting enqueues while another SQLite writer holds the lock");
                transaction.Commit();
                check(!await pending && errors == 1 && published == 10 && db.Marks(id, 1).Count == 10,
                    "failed stroke rolls back and pauses later writes");
                check(await writes.Flush() && published == 32 &&
                    db.Marks(id, 1).Select(m => m.Id).SequenceEqual(marks.Select(m => m.Id)),
                    "retry saves short and long strokes in order without duplicates");
                check(db.History(id, false) == 1 && db.Marks(id, 1).Count == 31 &&
                    db.History(id, true) == 1 && db.Marks(id, 1).Last().Id == marks.Last().Id,
                    "undo and redo target the last queued stroke");
            }
            using var reopened = new Library(local);
            using var peer = new Library(other);
            peer.ConnectSync(sync);
            while (reopened.PendingSync > 0)
            {
                var files = reopened.SyncOutbox(8);
                if (files.Count == 0) throw new Exception("Missing queued records.");
                peer.ImportSync(files.Select(f => (f.Id, f.Body!)).ToArray());
                foreach (var file in files) reopened.PublishedSync(file.Id);
            }
            while (peer.ImportSync([]) > 0) { }
            var saved = reopened.Marks(reopened.Open(book), 1);
            check(saved.Count == 32 && peer.Marks(peer.Open(book), 1).Select(m => m.Id)
                .ToHashSet().SetEquals(saved.Select(m => m.Id)), "queued strokes survive restart and folder exchange");
        }
        finally { root.Delete(true); }
    }

    private static void CheckTextEdits(string folder, Conference conference, Book slide, Action<bool, string> check)
    {
        foreach (var book in new[] { slide, slide with { Deck = Book.Notebook } })
        {
            var original = new Mark(Mark.NewId(), "#111111", 1, [new(.2f, .3f)], "First\nsecond", .36f);
            var moved = original with { Points = [new(.6f, .7f)], TextWidth = .5f };
            using (var db = new Library(folder))
            {
                db.Save(conference);
                var id = db.Open(book);
                check(Edit.CommitText(1, null, moved, " \t\r\n") == null &&
                    Edit.CommitText(1, original, original, "First\r\nsecond") == null &&
                    !db.HasHistory(id, false), "empty drafts and unchanged text create no edit");
                check(Edit.CommitText(1, original, moved, "New\r\nline")?.After == (moved with { Text = "New\nline" }),
                    "multiline edits retain the new note position");
                db.Change(id, [new(1, null, original)]);
            }
            foreach (var blank in new[] { "", " \t\r\n" })
            {
                using (var db = new Library(folder))
                    db.Change(db.Open(book), [Edit.CommitText(1, original, moved, blank)!]);
                using var reopened = new Library(folder);
                var id = reopened.Open(book);
                check(reopened.Marks(id, 1).Count == 0 && reopened.History(id, false) == 1,
                    $"blank edit deletes a {(book.IsNotebook ? "notebook" : "slide")} note across restart");
                var restored = reopened.Marks(id, 1).Single();
                check(restored.Id == original.Id && restored.Text == original.Text &&
                    restored.TextWidth == original.TextWidth && restored.Points.SequenceEqual(original.Points),
                    "one undo restores the original note and position");
            }
        }
    }
}
