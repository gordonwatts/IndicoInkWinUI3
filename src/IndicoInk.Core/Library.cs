using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace IndicoInk.Core;

// One connection belongs to one foreground application instance. Each completed gesture
// and its undo record are committed together, independently of PDF rendering.
public sealed partial class Library : IDisposable
{
    private readonly SqliteConnection db;
    public string Folder { get; }

    public static string ResolveFolder() =>
        Environment.GetEnvironmentVariable("INDICOINK_NATIVE_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IndicoInk.Native");

    public Library(string folder, bool initialize = true)
    {
        Folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(Folder);
        db = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(Folder, "library.sqlite3"),
                Pooling = false,
            }.ToString()
        );
        db.Open();
        if (!initialize)
        {
            Exec("PRAGMA foreign_keys=ON");
            return;
        }
        Exec(
            """
            PRAGMA foreign_keys=ON;
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS events(url TEXT PRIMARY KEY, data TEXT NOT NULL, opened INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS event_activity(event TEXT PRIMARY KEY REFERENCES events ON DELETE CASCADE, last_opened INTEGER, last_annotated INTEGER);
            CREATE TABLE IF NOT EXISTS talks(event TEXT REFERENCES events ON DELETE CASCADE, id TEXT, bookmark INTEGER DEFAULT 0, selected TEXT DEFAULT '', PRIMARY KEY(event,id));
            CREATE TABLE IF NOT EXISTS books(id INTEGER PRIMARY KEY, event TEXT, talk TEXT, deck TEXT, view TEXT, UNIQUE(event,talk,deck), FOREIGN KEY(event,talk) REFERENCES talks ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS marks(book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, id TEXT, data TEXT, PRIMARY KEY(book,page,id));
            CREATE TABLE IF NOT EXISTS edits(seq INTEGER PRIMARY KEY, book INTEGER REFERENCES books ON DELETE CASCADE, data TEXT, undone INTEGER DEFAULT 0);
            CREATE INDEX IF NOT EXISTS edits_by_book ON edits(book,undone,seq);
            CREATE TABLE IF NOT EXISTS refs(book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, slide INTEGER, PRIMARY KEY(book,page));
            CREATE TABLE IF NOT EXISTS cache_versions(event TEXT,talk TEXT,deck TEXT,hash TEXT,PRIMARY KEY(event,talk,deck),FOREIGN KEY(event,talk) REFERENCES talks ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS agenda_changes(event TEXT PRIMARY KEY REFERENCES events ON DELETE CASCADE, summary TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS agenda_updates(event TEXT PRIMARY KEY REFERENCES events ON DELETE CASCADE, fetched INTEGER NOT NULL, final INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS settings(id TEXT PRIMARY KEY, data TEXT);
            """
        );
        CreateSyncSchema();
        if (!Setting<bool>("versionedBooks"))
            Atomic(() =>
            {
                // The older cache schema tracked a selected hash, while the book
                // itself still used the deck URL as its key.
                Exec(
                    """
                    UPDATE books SET deck='revision:' || c.hash || ':' || books.deck
                    FROM cache_versions c
                    WHERE books.event=c.event AND books.talk=c.talk AND books.deck=c.deck
                    """);
                Setting("versionedBooks", true);
            });
    }

    private SqliteCommand Command(string sql, params object?[] args)
    {
        var c = db.CreateCommand();
        c.CommandText = sql;
        for (var i = 0; i < args.Length; i++)
            c.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value);
        return c;
    }

    private void Exec(string sql, params object?[] args)
    {
        using var c = Command(sql, args);
        c.ExecuteNonQuery();
    }

    private List<T> Rows<T>(string sql, Func<SqliteDataReader, T> read, params object?[] args)
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    }

    private int transactionDepth;
    private bool notifySync;
    public event Action? SyncEditsQueued;

    private void Atomic(Action action)
    {
        var savepoint = "atomic_" + Guid.NewGuid().ToString("N");
        Exec("SAVEPOINT " + savepoint);
        var previousNotice = notifySync;
        transactionDepth++;
        try
        {
            action();
            Exec("RELEASE " + savepoint);
        }
        catch
        {
            notifySync = previousNotice;
            Exec("ROLLBACK TO " + savepoint);
            Exec("RELEASE " + savepoint);
            throw;
        }
        finally
        {
            transactionDepth--;
        }
        if (transactionDepth == 0 && notifySync)
        {
            notifySync = false;
            SyncEditsQueued?.Invoke();
        }
    }

    private static string Json<T>(T obj) => JsonSerializer.Serialize(obj);

    private static T Parse<T>(string value) => JsonSerializer.Deserialize<T>(value)!;

    public List<(string Url, string Title, string Dates, long? Opened)> Events() =>
        Rows(
            """
            SELECT e.url,json_extract(e.data,'$.Title'),json_extract(e.data,'$.Dates'),a.last_opened
            FROM events e LEFT JOIN event_activity a ON a.event=e.url
            WHERE e.url NOT IN (SELECT event FROM sync_hidden)
            ORDER BY a.last_opened DESC, CASE WHEN a.last_opened IS NOT NULL THEN a.rowid END DESC, e.url
            """,
            r => (r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? (long?)null : r.GetInt64(3))
        );

    public List<ConferenceSummary> Summaries(CancellationToken ct)
    {
        var totals = Rows(
            """
            SELECT b.event,count(*) FROM books b
            JOIN (SELECT DISTINCT book,page FROM marks) p ON p.book=b.id GROUP BY b.event
            """,
            r => (Event: r.GetString(0), Pages: r.GetInt32(1))).ToDictionary(v => v.Event, v => v.Pages);
        var hiddenAction = SyncConnection != null;
        var cards = new List<ConferenceSummary>();
        foreach (var item in Events())
        {
            ct.ThrowIfCancellationRequested();
            if (Get(item.Url) is not { } conference)
                continue;
            int available = 0, total = 0;
            foreach (var (talk, deck) in conference.CurrentPresentations())
            {
                ct.ThrowIfCancellationRequested();
                total++;
                if (AvailableOffline(new(item.Url, talk.Id, deck.Url)))
                    available++;
            }
            cards.Add(new ConferenceSummary(item.Url, item.Title, item.Dates, item.Opened,
                totals.GetValueOrDefault(item.Url), available, total, hiddenAction));
        }
        return cards;
    }

    public Conference? Get(string url) =>
        Rows("SELECT data FROM events WHERE url=$p0", r => Parse<Conference>(r.GetString(0)), url)
            .FirstOrDefault();

    // The legacy library sort key also advances on import, add and refresh.
    // Only a user opening an agenda supplies reliable last-opened history.
    public void Touch(string url) => Atomic(() =>
        Exec(
            """
            UPDATE events SET opened=$p1 WHERE url=$p0;
            DELETE FROM sync_hidden WHERE event=$p0;
            -- A fresh rowid breaks ties between opens within the same millisecond.
            INSERT OR REPLACE INTO event_activity(event,last_opened,last_annotated)
            SELECT e.url,$p1,a.last_annotated FROM events e LEFT JOIN event_activity a ON a.event=e.url
            WHERE e.url=$p0;
            """,
            url,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        ));

    private void RecordAnnotationTime(string url, long timestamp) => Exec(
        """
        INSERT INTO event_activity(event,last_annotated) VALUES($p0,$p1)
        ON CONFLICT(event) DO UPDATE SET last_annotated=excluded.last_annotated
        WHERE last_annotated IS NULL OR last_annotated < excluded.last_annotated
        """, url, timestamp);

    public List<ConferenceActivity> ConferenceHistory() => Rows(
        """
        SELECT e.url,json_extract(e.data,'$.Title'),json_extract(e.data,'$.Dates'),
               a.last_opened,a.last_annotated,
               EXISTS(SELECT 1 FROM books b JOIN marks m ON m.book=b.id WHERE b.event=e.url)
        FROM events e LEFT JOIN event_activity a ON a.event=e.url
        WHERE e.url NOT IN (SELECT event FROM sync_hidden)
        ORDER BY a.last_opened DESC, CASE WHEN a.last_opened IS NOT NULL THEN a.rowid END DESC, e.url
        """,
        r => new ConferenceActivity(r.GetString(0), r.GetString(1), r.GetString(2),
            r.IsDBNull(3) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),
            r.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)),
            r.GetBoolean(5)));

    // Keep related reads on one WAL snapshot. Release it before PDF rendering or I/O.
    public T ReadSnapshot<T>(Func<T> read)
    {
        T result = default!;
        Atomic(() => { result = read(); });
        return result;
    }

    // Reserve the WAL writer before Change reads the book and sync heads.
    // A concurrent publisher must not invalidate that read snapshot mid-edit.
    internal void WriteReaderEdit(Action<Library> write)
    {
        Exec("BEGIN IMMEDIATE");
        try
        {
            write(this);
            Exec("COMMIT");
        }
        catch
        {
            Exec("ROLLBACK");
            throw;
        }
    }

    // Reserve the writer only for the check and insert, never during the download.
    public bool TryAdd(Conference conference)
    {
        Exec("BEGIN IMMEDIATE");
        try
        {
            var missing = Get(conference.Url) == null;
            if (missing)
                SaveFetched(conference, false, DateTimeOffset.UtcNow);
            Exec("COMMIT");
            return missing;
        }
        catch
        {
            Exec("ROLLBACK");
            throw;
        }
    }

    public Conference Save(Conference incoming) => Save(incoming, null);

    private Conference Save(Conference incoming, List<SplitCopies>? copies)
    {
        var old = Get(incoming.Url);
        var fresh = incoming.Talks.ToDictionary(t => t.Id);
        var splits = FindTalkSplits(old, fresh);
        if (old != null)
            foreach (var before in old.Talks)
            {
                if (splits.TryGetValue(before.Id, out var owners))
                {
                    // Keep removed materials accessible, but never reattach a sibling's deck.
                    var missing = before.Materials.Where(m => owners.All(t => t.Materials.All(d => d.Url != m.Url)))
                        .Select(m => m with { Archived = true }).ToList();
                    foreach (var owner in owners)
                        fresh[owner.Id] = owner with { Materials = [.. owner.Materials, .. missing] };
                    continue;
                }
                if (!fresh.TryGetValue(before.Id, out var now))
                {
                    fresh[before.Id] = before with { Archived = true };
                    continue;
                }
                var present = now.Materials.Select(m => m.Url).ToHashSet();
                var retained = before
                    .Materials.Where(m => !present.Contains(m.Url))
                    .Select(m => m with { Archived = true });
                fresh[now.Id] = now with { Materials = [.. now.Materials, .. retained] };
            }
        var merged = incoming with
        {
            Talks = fresh
                .Values.OrderBy(t => t.Start.Length == 0)
                .ThenBy(t => t.Start)
                .ThenBy(t => t.Title)
                .ToList(),
        };
        Atomic(() =>
        {
            Exec(
                """
                INSERT INTO events VALUES($p0,$p1,$p2) ON CONFLICT(url) DO UPDATE SET
                data=excluded.data, opened=CASE WHEN $p3 THEN events.opened ELSE excluded.opened END
                """,
                merged.Url,
                Json(merged),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                importingSync
            );
            foreach (var t in merged.Talks)
            {
                Exec(
                    """
                    INSERT INTO talks(event,id,selected) VALUES($p0,$p1,$p2)
                    ON CONFLICT(event,id) DO UPDATE SET selected=excluded.selected
                    WHERE talks.selected='' AND excluded.selected!=''
                    """, merged.Url, t.Id, InitialDeck(t)?.Url ?? "");
                // A new profile may receive the split catalog before deletion
                // records addressed to an earlier, now retired identity.
                if (importingSync && t.PreviousId is { Length: > 0 } previous)
                    Exec("INSERT OR IGNORE INTO talks(event,id) VALUES($p0,$p1)", merged.Url, previous);
            }
            // The originating refresh publishes both copies and removals through the journal.
            // Replaying that migration on receipt could revive a copy the user already deleted.
            if (!importingSync)
                foreach (var (source, owners) in splits)
                {
                    var duplicated = SplitTalk(merged.Url, source, owners);
                    if (duplicated.Count > 0)
                        copies?.Add(new(old!.Talks.First(t => t.Id == source), duplicated));
                }
            if (!importingSync && SyncConnection != null)
            {
                Exec("DELETE FROM sync_hidden WHERE event=$p0", merged.Url);
                Record(new("conference", merged.Url), Json(merged));
            }
        });
        return merged;
    }

    public void Delete(string url)
    {
        if (SyncConnection != null)
        {
            Exec("INSERT OR IGNORE INTO sync_hidden VALUES($p0)", url);
            return;
        }
        RemoveLocalConference(url);
    }

    private void RemoveLocalConference(string url)
    {
        Exec("DELETE FROM events WHERE url=$p0; DELETE FROM sync_hidden WHERE event=$p0", url);
        var dir = Path.Combine(Folder, "decks", Links.Hash(url));
        if (Directory.Exists(dir))
            Directory.Delete(dir, true);
    }

    public string? CachedVersion(Book book) =>
        Rows(
                "SELECT hash FROM cache_versions WHERE event=$p0 AND talk=$p1 AND deck=$p2",
                r => r.GetString(0),
                book.Event,
                book.Talk,
                book.Deck
            )
            .FirstOrDefault();

    public string CachePath(Book book) => VersionPath(book, book.Version ?? CachedVersion(book));

    // Only an unversioned cache with no selected revision can stand in for legacy annotations.
    public string AnnotatedPdfPath(Book book)
    {
        if (book.IsNotebook || book.Version == null)
            throw new ArgumentException("Expected an annotated slide revision.", nameof(book));
        var legacy = book.Version == Book.UnknownVersion && CachedVersion(book) == null;
        return VersionPath(book, legacy ? null : book.Version);
    }

    private string VersionPath(Book b, string? version, bool migrate = true)
    {
        var folder = Path.Combine(Folder, "decks", Links.Hash(b.Event));
        var key = b.Talk + "\n" + b.Deck;
        if (version == null)
            return Path.Combine(folder, Links.Hash(key) + ".pdf");
        var path = Path.Combine(folder, Links.Hash(key + "\n" + version) + ".pdf");
        var previous = Path.Combine(folder, Links.Hash(key) + "." + version + ".pdf");
        if (!File.Exists(path) && File.Exists(previous))
        {
            if (!migrate)
                return previous;
            File.Move(previous, path);
        }
        return path;
    }

    public void BindCachedBook(Book b, string downloaded, string hash, bool adoptLegacy = false,
        bool select = true)
    {
        if (!SyncRecord.IsVersion(hash))
            throw new ArgumentException("Invalid content hash.");
        var next = VersionPath(b, hash);
        if (!File.Exists(next))
        {
            if (adoptLegacy)
                File.Copy(downloaded, next);
            else
                File.Move(downloaded, next);
        }
        Atomic(() =>
        {
            if (adoptLegacy && CachedVersion(b) == null)
                AdoptLegacyBook(b, hash);
            if (select)
                Exec("INSERT OR REPLACE INTO cache_versions VALUES($p0,$p1,$p2,$p3)",
                    b.Event, b.Talk, b.Deck, hash);
        });
    }

    private void AdoptLegacyBook(Book book, string hash)
    {
        var legacy = Rows("SELECT id FROM books WHERE event=$p0 AND talk=$p1 AND deck=$p2",
            r => r.GetInt64(0), book.Event, book.Talk, book.Deck);
        if (legacy.Count == 0)
            return;
        var id = legacy.Single();
        if (Rows("SELECT 1 FROM sync_marks WHERE book=$p0 LIMIT 1", r => r.GetInt32(0), id).Count > 0)
            return; // Already shared under the unknown version. Keep that association.
        var exact = book with { Version = hash };
        var target = Rows("SELECT id FROM books WHERE event=$p0 AND talk=$p1 AND deck=$p2",
            r => r.GetInt64(0), book.Event, book.Talk, StorageDeck(exact));
        if (target.Count == 0)
        {
            Exec("UPDATE books SET deck=$p1 WHERE id=$p0", id, StorageDeck(exact));
            return;
        }
        var destination = target.Single();
        foreach (var page in Pages(id))
        {
            var existing = Marks(destination, page).ToDictionary(m => m.Id);
            foreach (var mark in Marks(id, page))
            {
                var copy = mark;
                if (existing.TryGetValue(mark.Id, out var current))
                {
                    if (Json(mark) == Json(current))
                        continue;
                    copy = mark with { Id = Mark.NewId() };
                }
                Exec("INSERT INTO marks VALUES($p0,$p1,$p2,$p3)", destination, page, copy.Id, Json(copy));
                if (SyncConnection != null)
                    RecordMark(destination, page, copy.Id, copy);
            }
        }
        if (View(destination) == new ViewState())
            SaveView(destination, View(id));
        Exec("DELETE FROM books WHERE id=$p0", id);
    }

    public static async Task<string> PdfHash(string path, CancellationToken ct)
    {
        await using var data = File.OpenRead(path);
        return Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(data, ct));
    }

    private const string VersionPrefix = "revision:";

    private string StorageDeck(Book book)
    {
        var version = book.Version ?? CachedVersion(book);
        return book.IsNotebook || version is null or Book.UnknownVersion
            ? book.Deck
            : VersionPrefix + version + ":" + book.Deck;
    }

    private static Book ReadBook(string ev, string talk, string deck) => deck.StartsWith(VersionPrefix)
        ? new(ev, talk, deck[(VersionPrefix.Length + 65)..], deck.Substring(VersionPrefix.Length, 64))
        : new(ev, talk, deck, deck == Book.Notebook ? null : Book.UnknownVersion);

    public List<Book> AnnotatedVersions(Book book) => Annotated(book.Event)
        .Where(b => b.Book.Talk == book.Talk && b.Book.Deck == book.Deck)
        .Select(b => b.Book).ToList();

    public (int Pages, DateTime? LocalFileDate) VersionDetails(Book book)
    {
        var count = Rows(
            """
            SELECT count(DISTINCT m.page) FROM books b JOIN marks m ON m.book=b.id
            WHERE b.event=$p0 AND b.talk=$p1 AND b.deck=$p2
            """, r => r.GetInt32(0), book.Event, book.Talk, StorageDeck(book)).Single();
        var file = new FileInfo(CachePath(book));
        return (count, book.Version != Book.UnknownVersion && file.Exists ? file.LastWriteTime : null);
    }

    public HashSet<string> Bookmarks(string url) =>
        Rows("SELECT id FROM talks WHERE event=$p0 AND bookmark=1", r => r.GetString(0), url)
            .ToHashSet();

    public void Bookmark(string url, string id, bool value) => Atomic(() =>
    {
        Exec("UPDATE talks SET bookmark=$p2 WHERE event=$p0 AND id=$p1", url, id, value);
        if (SyncConnection != null)
            Record(new("bookmark", url, id), Json(value));
    });

    private static Material? InitialDeck(Talk talk) =>
        talk.Materials.Where(m => m.IsSlide)
            .OrderBy(m => m.Archived)
            .ThenBy(m => m.IsPowerPoint)
            .FirstOrDefault();

    public Material? DefaultDeck(string url, Talk talk)
    {
        var choice = Selection(url, talk.Id);
        var saved = talk.Materials.FirstOrDefault(m => m.Url == choice && m.IsSlide);
        if (saved != null) return saved;

        // Existing installations may have no choice yet. A talk split can also
        // move the saved deck to a different talk, requiring a new default.
        var initial = InitialDeck(talk);
        if (initial != null) Select(new(url, talk.Id, initial.Url));
        return initial;
    }

    public string? Selection(string url, string id) =>
        Rows("SELECT selected FROM talks WHERE event=$p0 AND id=$p1", r => r.GetString(0), url, id)
            .FirstOrDefault();

    public void Select(Book b) =>
        Exec("UPDATE talks SET selected=$p2 WHERE event=$p0 AND id=$p1", b.Event, b.Talk, b.Deck);

    public Dictionary<string, int> Counts(string url) =>
        Rows(
                """
                SELECT talk,count(*) FROM (SELECT DISTINCT b.talk,b.id,m.page FROM books b JOIN marks m ON m.book=b.id WHERE b.event=$p0) GROUP BY talk
                """,
                r => (r.GetString(0), r.GetInt32(1)),
                url
            )
            .ToDictionary();

    public long Open(Book b)
    {
        var deck = StorageDeck(b);
        Exec(
            "INSERT OR IGNORE INTO books(event,talk,deck) VALUES($p0,$p1,$p2)",
            b.Event,
            b.Talk,
            deck
        );
        return Rows(
                "SELECT id FROM books WHERE event=$p0 AND talk=$p1 AND deck=$p2",
                r => r.GetInt64(0),
                b.Event,
                b.Talk,
                deck
            )
            .Single();
    }

    public List<(long Id, Book Book)> Annotated(string url) =>
        Rows(
            "SELECT id,talk,deck FROM books WHERE event=$p0 AND EXISTS(SELECT 1 FROM marks WHERE book=books.id)",
            r => (r.GetInt64(0), ReadBook(url, r.GetString(1), r.GetString(2))),
            url
        );

    public List<int> Pages(long id) =>
        Rows(
            "SELECT DISTINCT page FROM marks WHERE book=$p0 ORDER BY page",
            r => r.GetInt32(0),
            id
        );

    public bool HasMarks(long id, int page) =>
        Rows("SELECT 1 FROM marks WHERE book=$p0 AND page=$p1 LIMIT 1", r => true, id, page).Count
        != 0;

    public List<Mark> Marks(long id, int page) =>
        Rows(
            "SELECT data FROM marks WHERE book=$p0 AND page=$p1 ORDER BY rowid",
            r => Parse<Mark>(r.GetString(0)),
            id,
            page
        );

    public ViewState View(long id) =>
        Rows(
                "SELECT view FROM books WHERE id=$p0 AND view IS NOT NULL",
                r => Parse<ViewState>(r.GetString(0)),
                id
            )
            .FirstOrDefault()
        ?? new();

    public void SaveView(long id, ViewState view) =>
        Exec("UPDATE books SET view=$p1 WHERE id=$p0", id, Json(view));

    public int? Reference(long id, int page) =>
        Rows(
                "SELECT slide FROM refs WHERE book=$p0 AND page=$p1",
                r => (int?)r.GetInt32(0),
                id,
                page
            )
            .FirstOrDefault();

    public void Reference(long id, int page, int slide) =>
        Exec("INSERT OR REPLACE INTO refs VALUES($p0,$p1,$p2)", id, page, slide);

    private void Apply(long id, Edit edit, bool forward)
    {
        var target = forward ? edit.After : edit.Before;
        if (SyncConnection != null)
            RecordMark(id, edit.Page, (edit.Before ?? edit.After)!.Id, target);
        if (target == null)
            Exec(
                "DELETE FROM marks WHERE book=$p0 AND page=$p1 AND id=$p2",
                id,
                edit.Page,
                (edit.Before ?? edit.After)!.Id
            );
        else
            Exec(
                "INSERT INTO marks VALUES($p0,$p1,$p2,$p3) ON CONFLICT(book,page,id) DO UPDATE SET data=excluded.data",
                id,
                edit.Page,
                target.Id,
                Json(target)
            );
    }

    public void Change(long id, List<Edit> edits)
    {
        if (edits.Count == 0)
            return;
        Atomic(() =>
        {
            var book = BookFor(id);
            RecordAnnotationTime(book.Event, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (book.IsNotebook)
                foreach (var page in edits.Where(e => e.After != null).Select(e => e.Page).Distinct())
                    EnsureNotebookPage(id, page);
            foreach (var edit in edits)
                Apply(id, edit, true);
            Exec("DELETE FROM edits WHERE book=$p0 AND undone=1", id);
            Exec("INSERT INTO edits(book,data) VALUES($p0,$p1)", id, Json(edits));
            Exec("DELETE FROM sync_lost_undo WHERE book=$p0", id);
        });
    }

    public bool HasHistory(long id, bool redo) =>
        Rows("SELECT 1 FROM edits WHERE book=$p0 AND undone=$p1 LIMIT 1", r => r.GetInt32(0), id, redo).Count > 0;

    public int? History(long id, bool redo)
    {
        var entry = Rows(
                "SELECT seq,data FROM edits WHERE book=$p0 AND undone=$p1 ORDER BY seq "
                    + (redo ? "ASC" : "DESC")
                    + " LIMIT 1",
                r => (Seq: r.GetInt64(0), Edits: Parse<List<Edit>>(r.GetString(1))),
                id,
                redo
            )
            .FirstOrDefault();
        if (entry.Edits == null)
            return null;
        Atomic(() =>
        {
            RecordAnnotationTime(BookFor(id).Event, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            foreach (
                var edit in redo ? entry.Edits.AsEnumerable() : entry.Edits.AsEnumerable().Reverse()
            )
                Apply(id, edit, redo);
            Exec("UPDATE edits SET undone=$p1 WHERE seq=$p0", entry.Seq, !redo);
        });
        return entry.Edits[0].Page;
    }

    public T? Setting<T>(string key) =>
        Rows("SELECT data FROM settings WHERE id=$p0", r => Parse<T>(r.GetString(0)), key)
            .FirstOrDefault();

    public void Setting<T>(string key, T value) =>
        Exec("INSERT OR REPLACE INTO settings VALUES($p0,$p1)", key, Json(value));

    public void Dispose() => db.Dispose();
}
