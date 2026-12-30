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
        CREATE TABLE IF NOT EXISTS sync_generations(event TEXT PRIMARY KEY, generation INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS sync_retired(id TEXT PRIMARY KEY, cleanup TEXT NOT NULL);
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

    public (int Agendas, int Bookmarks, int Pages) SyncPreview() => Rows(
        """
        SELECT (SELECT count(*) FROM events),
               (SELECT count(*) FROM talks WHERE bookmark=1),
               (SELECT count(*) FROM (SELECT DISTINCT book,page FROM marks))
        """, r => (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2))).Single();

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

    // Existing journal entries include erased marks and unbookmarked talks
    // and must never be treated as a fresh baseline.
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

    // State 2 keeps unsupported edits in the local history without scheduling
    // retries. Only current heads need attention. Use the displayed notebook
    // page even when a subsequent import has moved it.
    public List<string> LocalOnlyChanges() => Rows(
        """
        SELECT h.entity,m.page FROM sync_log l JOIN sync_heads h ON h.id=l.id
        LEFT JOIN sync_marks m ON m.entity=h.entity AND m.id=json_extract(l.body,'$.Branch')
        WHERE l.pending=2
        """,
        r =>
        {
            var key = Parse<SyncKey>(r.GetString(0));
            var talk = key.Talk == "" ? "" : $", talk {key.Talk}";
            var page = key.Deck == Book.Notebook
                ? $", notebook page {(r.IsDBNull(1) ? key.Position : r.GetInt32(1))}"
                : key.Slide > 0 ? $", slide {key.Slide}" : "";
            return $"{key.Kind} at {key.Event}{talk}{page}";
        });

    public List<SyncFile> SyncOutbox(int limit)
    {
        if (PendingSync == 0)
            return [];
        var workspace = SyncConnection!.Workspace;
        var records = Rows(
            "SELECT body FROM sync_log WHERE pending=1 AND batch IS NULL ORDER BY rowid LIMIT 64",
            r => Parse<SyncRecord>(r.GetString(0)));
        // Records arrive in journal order. Bypass each local-only parent so
        // that a correction also replaces the last version seen by a peer.
        var blocked = new Dictionary<Guid, Guid[]>();
        Guid[] PublishedAncestors(Guid parent) =>
            blocked.TryGetValue(parent, out var ids) ? ids : Rows(
                "SELECT body FROM sync_log WHERE id=$p0 AND pending=2",
                r => Parse<SyncRecord>(r.GetString(0)).Parents, parent.ToString("D")).SingleOrDefault() ?? [parent];

        const int envelope = 128;
        var ready = new List<(SyncRecord Record, int Size)>();
        var updates = new List<(Guid Id, string Body, int State)>();
        foreach (var original in records)
        {
            var parents = original.Parents.SelectMany(PublishedAncestors).Distinct().ToArray();
            var record = original with { Parents = parents };
            var body = Json(record);
            var size = Encoding.UTF8.GetByteCount(body) + 1;
            try
            {
                record.Validate(workspace, record.Id);
                if (size + envelope > SyncRecord.MaxBytes)
                    throw new InvalidDataException("Record cannot fit in a sync file.");
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                blocked.Add(record.Id, parents);
                updates.Add((record.Id, body, 2));
                continue;
            }
            if (!parents.SequenceEqual(original.Parents))
                updates.Add((record.Id, body, 1));
            ready.Add((record, size));
        }
        var batches = new List<(SyncBatch Batch, string Body, bool Catalog)>();
        foreach (var group in ready.GroupBy(r => r.Record.Key.Kind is "conference" or "delete"))
        {
            var pending = new List<SyncRecord>();
            int bytes = envelope;
            void SaveBatch()
            {
                if (pending.Count == 0)
                    return;
                var batch = new SyncBatch(Guid.NewGuid(), [.. pending]);
                batches.Add((batch, Json(batch), group.Key));
                pending.Clear();
                bytes = envelope;
            }
            foreach (var (record, size) in group)
            {
                if (size + bytes > SyncRecord.MaxBytes)
                    SaveBatch();
                pending.Add(record);
                bytes += size;
            }
            SaveBatch();
        }
        // Encoding large records can take longer than writing the batch. Only
        // hold the SQLite writer lock while persisting the prepared records.
        if (batches.Count > 0 || updates.Count > 0)
            Atomic(() =>
            {
                foreach (var update in updates)
                    Exec("UPDATE sync_log SET body=$p1,pending=$p2 WHERE id=$p0",
                        update.Id.ToString("D"), update.Body, update.State);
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

    private SyncRecord Record(SyncKey key, string? value, Guid[]? parents = null, string? branch = null,
        long? lastAnnotated = null)
    {
        var entity = Json(key);
        var record = new SyncRecord(SyncConnection!.Workspace, Guid.NewGuid(), key,
            parents ?? Heads(entity).Select(h => h.Id).ToArray(), value, branch, lastAnnotated, Generation(key.Event));
        AppendSync(record, Json(record), true);
        notifySync = true;
        return record;
    }

    private void AppendSync(SyncRecord record, string body, bool pending)
    {
        string entity = Json(record.Key), id = record.Id.ToString("D");
        Exec("INSERT INTO sync_log(id,body,pending) VALUES($p0,$p1,$p2)", id, body, pending ? 1 : 0);
        if (record.Key.Kind == "delete")
            return;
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
        if (batches.GroupBy(b => b.Batch.Id).Any(g => g.Select(b => b.Body).Distinct().Skip(1).Any()))
            throw new InvalidDataException("Conflicting copies of a sync file.");
        var changed = 0;
        Atomic(() =>
        {
            // Check immutable identities before a newer generation can purge
            // the previous journal or touch the on-disk PDF cache.
            var savedFiles = new HashSet<Guid>();
            var savedRecords = new Dictionary<Guid, string>();
            foreach (var (batch, body) in batches)
            {
                var saved = Rows("SELECT body FROM sync_batches WHERE id=$p0", r => r.GetString(0),
                    batch.Id.ToString("D")).SingleOrDefault();
                if (saved != null)
                {
                    if (saved != body)
                        throw new InvalidDataException("A published sync file was modified.");
                    savedFiles.Add(batch.Id);
                    continue;
                }
                foreach (var record in batch.Records)
                {
                    var existing = Rows("SELECT body FROM sync_log WHERE id=$p0", r => r.GetString(0),
                        record.Id.ToString("D")).SingleOrDefault();
                    if (existing != null)
                    {
                        if (existing != Json(record))
                            throw new InvalidDataException("A published sync record was modified.");
                        savedRecords[record.Id] = existing;
                    }
                }
            }
            // A reopened event can arrive before its deletion file. Each record
            // carries the generation so delivery order cannot revive older work.
            foreach (var group in batches.SelectMany(b => b.Batch.Records).GroupBy(r => r.Key.Event))
            {
                var generation = group.Max(r => r.Generation);
                if (generation > Generation(group.Key))
                {
                    AdvanceGeneration(group.Key, generation);
                    changed++;
                }
            }
            foreach (var (batch, body) in batches)
            {
                if (!savedFiles.Add(batch.Id))
                    continue;
                var batchId = batch.Id.ToString("D");
                var stale = new List<Guid>();
                foreach (var record in batch.Records)
                {
                    if (record.Key.Kind != "delete" && record.Generation < Generation(record.Key.Event))
                    {
                        stale.Add(record.Id);
                        continue;
                    }
                    var encoded = Json(record);
                    if (savedRecords.TryAdd(record.Id, encoded))
                        AppendSync(record, encoded, false);
                    else if (savedRecords[record.Id] != encoded)
                        throw new InvalidDataException("A published sync record was modified.");
                }
                if (stale.Count != 0)
                    RetireBatch(batch.Id, body, [.. stale]);
                else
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
        if (heads.Max(h => h.LastAnnotated) is long time)
            RecordAnnotationTime(key.Event, time);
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
        // Carry the meeting's edit time even when seeding an existing library.
        // Never use the time of pairing, agenda migration or sync delivery.
        var time = Rows("SELECT last_annotated FROM event_activity WHERE event=$p0 AND last_annotated IS NOT NULL",
            r => (long?)r.GetInt64(0), book.Event).SingleOrDefault();
        var record = Record(key, mark == null ? null : Json(mark with { Id = key.Mark }), mapped.Item2, displayId, time);
        MapMark(id, page, displayId, Json(key), [record.Id]);
        if (book.IsNotebook && mark != null && SlideLink(id, page) is { } reference)
        {
            var referenceKey = PageKey(id, book, page, "reference");
            if (Heads(Json(referenceKey)).Count == 0)
                Record(referenceKey, Json(reference));
        }
    }
}
