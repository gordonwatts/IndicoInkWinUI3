using System.Text;
using System.Text.Json;

namespace IndicoInk.Core;

public sealed partial class Library
{
    private bool importingSync;

    private void CreateSyncSchema() => Exec(
        """
        CREATE TABLE IF NOT EXISTS sync_log(id TEXT PRIMARY KEY, body TEXT NOT NULL, pending INTEGER NOT NULL, batch TEXT);
        CREATE INDEX IF NOT EXISTS sync_pending ON sync_log(pending);
        CREATE TABLE IF NOT EXISTS sync_batches(id TEXT PRIMARY KEY, body TEXT NOT NULL, catalog INTEGER NOT NULL, pending INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS sync_batch_pending ON sync_batches(pending);
        CREATE TABLE IF NOT EXISTS sync_heads(entity TEXT, id TEXT, PRIMARY KEY(entity,id));
        CREATE TABLE IF NOT EXISTS sync_superseded(entity TEXT, id TEXT, PRIMARY KEY(entity,id));
        CREATE TABLE IF NOT EXISTS sync_dirty(entity TEXT PRIMARY KEY, kind TEXT, event TEXT, talk TEXT);
        CREATE TABLE IF NOT EXISTS sync_marks(
            book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, id TEXT, entity TEXT, heads TEXT,
            PRIMARY KEY(book,page,id)
        );
        CREATE INDEX IF NOT EXISTS sync_marks_entity ON sync_marks(book,entity);
        CREATE TABLE IF NOT EXISTS sync_hidden(event TEXT PRIMARY KEY);
        CREATE TABLE IF NOT EXISTS notebook_pages(
            book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, id TEXT, position INTEGER,
            PRIMARY KEY(book,page), UNIQUE(book,id)
        );
        CREATE TABLE IF NOT EXISTS notebook_links(
            book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, data TEXT,
            PRIMARY KEY(book,page)
        );
        """
    );

    public SyncConnection? SyncConnection => Setting<SyncConnection>("folderSync");

    public void ConnectSync(SyncConnection connection)
    {
        if (SyncConnection is { } current && current.Workspace != connection.Workspace)
            throw new InvalidOperationException("Choose the folder for the library already paired with this device.");
        Atomic(() =>
        {
            Setting("folderSync", connection);
            SeedSync();
        });
    }

    public List<Book> LegacyCachedBooks() => Rows(
        """
        SELECT b.event,b.talk,b.deck FROM books b
        WHERE b.deck NOT LIKE 'revision:%' AND b.deck <> 'notebook:'
        AND NOT EXISTS (SELECT 1 FROM cache_versions c
            WHERE c.event=b.event AND c.talk=b.talk AND c.deck=b.deck)
        """,
        r => new Book(r.GetString(0), r.GetString(1), r.GetString(2))
    );

    // Also called by the Electron import transaction. Existing journal entries include
    // erased marks and unbookmarked talks and must never be treated as a fresh baseline.
    private void SeedSync()
    {
        if (SyncConnection == null)
            return;
        foreach (var ev in Rows("SELECT data FROM events", r => Parse<Conference>(r.GetString(0))))
        {
            var key = new SyncKey("conference", ev.Url);
            var heads = Heads(Json(key));
            if (heads.Count == 0)
                Record(key, Json(ev), []);
            foreach (var id in Bookmarks(ev.Url))
            {
                key = new("bookmark", ev.Url, id);
                if (Heads(Json(key)).Count == 0)
                    Record(key, "true", []);
            }
        }
        foreach (var (id, page, mark) in Rows(
            """
            SELECT m.book,m.page,m.data FROM marks m
            LEFT JOIN sync_marks s ON s.book=m.book AND s.page=m.page AND s.id=m.id
            WHERE s.id IS NULL ORDER BY m.book,m.page,m.id
            """,
            r => (r.GetInt64(0), r.GetInt32(1), Parse<Mark>(r.GetString(2)))))
            RecordMark(id, page, mark.Id, mark);
    }

    public int PendingSync => Rows("SELECT count(*) FROM sync_log WHERE pending=1", r => r.GetInt32(0)).Single();
    public int WaitingSync => Rows("SELECT count(*) FROM sync_dirty", r => r.GetInt32(0)).Single();
    public List<SyncFile> SyncOutbox(int limit)
    {
        if (PendingSync == 0)
            return [];
        var records = Rows(
            "SELECT body FROM sync_log WHERE pending=1 AND batch IS NULL ORDER BY rowid LIMIT 64",
            r => Parse<SyncRecord>(r.GetString(0)));
        var batches = new List<(SyncBatch Batch, string Body, bool Catalog)>();
        foreach (var group in records.GroupBy(r => r.Key.Kind == "conference"))
        {
            var pending = new List<SyncRecord>();
            int bytes = 128;
            void SaveBatch()
            {
                if (pending.Count == 0)
                    return;
                var batch = new SyncBatch(Guid.NewGuid(), [.. pending]);
                batches.Add((batch, Json(batch), group.Key));
                pending.Clear();
                bytes = 128;
            }
            foreach (var record in group)
            {
                int size = Encoding.UTF8.GetByteCount(Json(record)) + 1;
                if (size + bytes > SyncRecord.MaxBytes)
                    SaveBatch();
                pending.Add(record);
                bytes += size;
            }
            SaveBatch();
        }
        // Encoding large records can take longer than writing the batch. Only
        // hold the SQLite writer lock while persisting the prepared records.
        if (batches.Count > 0)
            Atomic(() =>
            {
                foreach (var (batch, body, catalog) in batches)
                {
                    var id = batch.Id.ToString("D");
                    Exec("INSERT INTO sync_batches VALUES($p0,$p1,$p2,1)", id, body, catalog ? 1 : 0);
                    foreach (var record in batch.Records)
                        Exec("UPDATE sync_log SET batch=$p1 WHERE id=$p0", record.Id.ToString("D"), id);
                }
            });
        return Rows(
            "SELECT id,body,catalog FROM sync_batches WHERE pending=1 ORDER BY rowid LIMIT $p0",
            r => new SyncFile(Guid.Parse(r.GetString(0)), r.GetBoolean(2), r.GetString(1)), limit);
    }

    public HashSet<Guid> SeenSyncFiles() => Rows("SELECT id FROM sync_batches",
        r => Guid.Parse(r.GetString(0))).ToHashSet();

    public void PublishedSync(Guid id) => Atomic(() =>
    {
        var batch = id.ToString("D");
        Exec("UPDATE sync_log SET pending=0 WHERE batch=$p0 AND pending=1", batch);
        Exec("UPDATE sync_batches SET pending=0 WHERE id=$p0", batch);
    });

    private List<SyncRecord> Heads(string entity) => Rows(
        """
        SELECT l.body FROM sync_heads h JOIN sync_log l ON l.id=h.id
        WHERE h.entity=$p0 ORDER BY h.id
        """,
        r => Parse<SyncRecord>(r.GetString(0)), entity);

    private SyncRecord Record(SyncKey key, string? value, Guid[]? parents = null, string? branch = null)
    {
        var entity = Json(key);
        var record = new SyncRecord(SyncConnection!.Workspace, Guid.NewGuid(), key,
            parents ?? Heads(entity).Select(h => h.Id).ToArray(), value, branch);
        AppendSync(record, Json(record), true);
        notifySync = true;
        return record;
    }

    private void AppendSync(SyncRecord record, string body, bool pending)
    {
        string entity = Json(record.Key), id = record.Id.ToString("D");
        Exec("INSERT INTO sync_log(id,body,pending) VALUES($p0,$p1,$p2)", id, body, pending ? 1 : 0);
        foreach (var parent in record.Parents)
        {
            string obsolete = parent.ToString("D");
            Exec("INSERT OR IGNORE INTO sync_superseded VALUES($p0,$p1)", entity, obsolete);
            Exec("DELETE FROM sync_heads WHERE entity=$p0 AND id=$p1", entity, obsolete);
        }
        Exec(
            """
            INSERT INTO sync_heads SELECT $p0,$p1
            WHERE NOT EXISTS(SELECT 1 FROM sync_superseded WHERE entity=$p0 AND id=$p1)
            """,
            entity, id);
        if (!pending)
            Exec("INSERT OR IGNORE INTO sync_dirty VALUES($p0,$p1,$p2,$p3)", entity,
                record.Key.Kind, record.Key.Event, record.Key.Talk);
    }

    public int ImportSync(IReadOnlyList<(Guid Id, string Body)> items)
    {
        var connection = SyncConnection ?? throw new InvalidOperationException("No paired library.");
        var batches = items.Select(item =>
        {
            if (Encoding.UTF8.GetByteCount(item.Body) > SyncRecord.MaxBytes)
                throw new InvalidDataException("A sync record exceeds the supported size.");
            var batch = Parse<SyncBatch>(item.Body);
            if (batch == null || batch.Id != item.Id || batch.Id == Guid.Empty || batch.Records == null
                || batch.Records.Length is < 1 or > 64 || batch.Records.Any(r => r == null)
                || batch.Records.Select(r => r.Id).Distinct().Count() != batch.Records.Length)
                throw new InvalidDataException("Invalid sync file identity.");
            foreach (var record in batch.Records)
                record.Validate(connection.Workspace, record.Id);
            return (Batch: batch, item.Body);
        }).ToList();
        var changed = 0;
        Atomic(() =>
        {
            foreach (var (batch, body) in batches)
            {
                var batchId = batch.Id.ToString("D");
                var saved = Rows("SELECT body FROM sync_batches WHERE id=$p0", r => r.GetString(0), batchId)
                    .FirstOrDefault();
                if (saved != null && saved != body)
                    throw new InvalidDataException("A published sync file was modified.");
                if (saved != null)
                    continue;
                foreach (var record in batch.Records)
                {
                    var encoded = Json(record);
                    var existing = Rows("SELECT body FROM sync_log WHERE id=$p0", r => r.GetString(0),
                        record.Id.ToString("D")).FirstOrDefault();
                    if (existing == null)
                        AppendSync(record, encoded, false);
                    else if (existing != encoded)
                        throw new InvalidDataException("A published sync record was modified.");
                }
                Exec("INSERT INTO sync_batches VALUES($p0,$p1,0,0)", batchId, body);
            }
            var keys = Rows(
                """
                SELECT entity FROM sync_dirty s
                WHERE kind='conference' OR EXISTS(SELECT 1 FROM talks t WHERE t.event=s.event AND t.id=s.talk)
                ORDER BY CASE kind WHEN 'conference' THEN 0 ELSE 1 END
                LIMIT 128
                """,
                r => Parse<SyncKey>(r.GetString(0)));
            var notebooks = new HashSet<long>();
            foreach (var key in keys)
            {
                Materialize(key, notebooks);
                Exec("DELETE FROM sync_dirty WHERE entity=$p0", Json(key));
                changed++;
            }
            foreach (var id in notebooks)
                SortNotebook(id);
        });
        return changed;
    }

    private void Materialize(SyncKey key, HashSet<long> notebooks)
    {
        var entity = Json(key);
        var heads = Heads(entity);
        if (heads.Count == 0)
            return;
        if (key.Kind == "conference")
        {
            // Ordering by record ID makes concurrent edits deterministic. The regular
            // save path retains removed talks and materials as archived entries.
            importingSync = true;
            try
            {
                foreach (var head in heads)
                    Save(Parse<Conference>(head.Value!));
            }
            finally
            {
                importingSync = false;
            }
            return;
        }
        if (key.Kind == "bookmark")
        {
            // Concurrent bookmark and unbookmark retains the bookmark.
            Exec("UPDATE talks SET bookmark=$p2 WHERE event=$p0 AND id=$p1",
                key.Event, key.Talk, heads.Any(h => h.Value == "true") ? 1 : 0);
            return;
        }
        var id = Open(new(key.Event, key.Talk, key.Deck, key.Version));
        int page = key.Slide;
        if (key.Deck == Book.Notebook)
        {
            page = LocateNotebookPage(id, key);
            notebooks.Add(id);
        }
        if (key.Kind == "reference")
        {
            StoreSlideReference(id, page, Parse<SlideReference>(heads[^1].Value!));
            return;
        }
        var previous = Rows("SELECT id FROM sync_marks WHERE book=$p0 AND entity=$p1",
            r => r.GetString(0), id, entity);
        foreach (var mark in previous)
            Exec("DELETE FROM marks WHERE book=$p0 AND page=$p1 AND id=$p2", id, page, mark);
        Exec("DELETE FROM sync_marks WHERE book=$p0 AND entity=$p1", id, entity);
        var used = new HashSet<string>();
        foreach (var group in heads.Where(h => h.Value != null).GroupBy(h => h.Value))
        {
            var head = group.First();
            var display = head.Branch!;
            if (!used.Add(display))
                display = "sync-" + head.Id.ToString("N");
            var mark = Parse<Mark>(head.Value!) with { Id = display };
            Exec("INSERT OR REPLACE INTO marks VALUES($p0,$p1,$p2,$p3)", id, page, display, Json(mark));
            MapMark(id, page, display, entity, group.Select(h => h.Id).ToArray());
        }
        // Undoing a pre-merge snapshot could silently erase edits from another device.
        Exec("DELETE FROM edits WHERE book=$p0", id);
    }

    private Book BookFor(long id) =>
        Rows("SELECT event,talk,deck FROM books WHERE id=$p0",
            r => ReadBook(r.GetString(0), r.GetString(1), r.GetString(2)), id).Single();

    private SyncKey PageKey(long id, Book book, int page, string kind, string mark = "")
    {
        if (!book.IsNotebook)
            return new(kind, book.Event, book.Talk, book.Deck, book.Version!, page, Mark: mark);
        var (pageId, position) = EnsureNotebookPage(id, page);
        return new(kind, book.Event, book.Talk, book.Deck, Page: pageId, Position: position, Mark: mark);
    }

    private void MapMark(long id, int page, string mark, string entity, Guid[] heads) =>
        Exec("INSERT OR REPLACE INTO sync_marks VALUES($p0,$p1,$p2,$p3,$p4)",
            id, page, mark, entity, Json(heads));

    private void RecordMark(long id, int page, string displayId, Mark? mark)
    {
        var book = BookFor(id);
        var mapped = Rows("SELECT entity,heads FROM sync_marks WHERE book=$p0 AND page=$p1 AND id=$p2",
            r => (r.GetString(0), Parse<Guid[]>(r.GetString(1))), id, page, displayId).SingleOrDefault();
        var key = mapped.Item1 == null ? PageKey(id, book, page, "mark", displayId) : Parse<SyncKey>(mapped.Item1);
        var record = Record(key, mark == null ? null : Json(mark with { Id = key.Mark }), mapped.Item2, displayId);
        MapMark(id, page, displayId, Json(key), [record.Id]);
        if (book.IsNotebook && mark != null && SlideLink(id, page) is { } reference)
        {
            var referenceKey = PageKey(id, book, page, "reference");
            if (Heads(Json(referenceKey)).Count == 0)
                Record(referenceKey, Json(reference));
        }
    }
}
