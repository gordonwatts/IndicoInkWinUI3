using IndicoInk.Core;
using Microsoft.Data.Sqlite;

internal static class ReaderWriteChecks
{
    internal static async Task Run(Conference conference, Book book, Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("IndicoInk-writes-");
        try
        {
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
}
