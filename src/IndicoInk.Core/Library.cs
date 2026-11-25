using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace IndicoInk.Core;

// One connection belongs to one foreground application instance. Each completed gesture
// and its undo record are committed together, independently of PDF rendering.
public sealed partial class Library : IDisposable
{
    private readonly SqliteConnection db;
    public string Folder { get; }

    public Library(string folder)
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
        Exec(
            """
            PRAGMA foreign_keys=ON;
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS events(url TEXT PRIMARY KEY, data TEXT NOT NULL, opened INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS talks(event TEXT REFERENCES events ON DELETE CASCADE, id TEXT, bookmark INTEGER DEFAULT 0, selected TEXT DEFAULT '', PRIMARY KEY(event,id));
            CREATE TABLE IF NOT EXISTS books(id INTEGER PRIMARY KEY, event TEXT, talk TEXT, deck TEXT, view TEXT, UNIQUE(event,talk,deck), FOREIGN KEY(event,talk) REFERENCES talks ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS marks(book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, id TEXT, data TEXT, PRIMARY KEY(book,page,id));
            CREATE TABLE IF NOT EXISTS edits(seq INTEGER PRIMARY KEY, book INTEGER REFERENCES books ON DELETE CASCADE, data TEXT, undone INTEGER DEFAULT 0);
            CREATE INDEX IF NOT EXISTS edits_by_book ON edits(book,undone,seq);
            CREATE TABLE IF NOT EXISTS refs(book INTEGER REFERENCES books ON DELETE CASCADE, page INTEGER, slide INTEGER, PRIMARY KEY(book,page));
            CREATE TABLE IF NOT EXISTS cache_versions(event TEXT,talk TEXT,deck TEXT,hash TEXT,PRIMARY KEY(event,talk,deck),FOREIGN KEY(event,talk) REFERENCES talks ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS imports(event TEXT REFERENCES events ON DELETE CASCADE, marker TEXT, PRIMARY KEY(event, marker));
            CREATE TABLE IF NOT EXISTS settings(id TEXT PRIMARY KEY, data TEXT);
            """
        );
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

    private void Atomic(Action action)
    {
        var savepoint = "atomic_" + Guid.NewGuid().ToString("N");
        Exec("SAVEPOINT " + savepoint);
        try
        {
            action();
            Exec("RELEASE " + savepoint);
        }
        catch
        {
            Exec("ROLLBACK TO " + savepoint);
            Exec("RELEASE " + savepoint);
            throw;
        }
    }

    private static string Json<T>(T obj) => JsonSerializer.Serialize(obj);

    private static T Parse<T>(string value) => JsonSerializer.Deserialize<T>(value)!;

    public List<(string Url, string Title, string Dates, long Opened)> Events() =>
        Rows(
            "SELECT url,json_extract(data,'$.Title'),json_extract(data,'$.Dates'),opened FROM events ORDER BY opened DESC",
            r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3))
        );

    public Conference? Get(string url) =>
        Rows("SELECT data FROM events WHERE url=$p0", r => Parse<Conference>(r.GetString(0)), url)
            .FirstOrDefault();

    public void Touch(string url) =>
        Exec(
            "UPDATE events SET opened=$p1 WHERE url=$p0",
            url,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        );

    public Conference Save(Conference incoming)
    {
        var old = Get(incoming.Url);
        var fresh = incoming.Talks.ToDictionary(t => t.Id);
        if (old != null)
            foreach (var before in old.Talks)
            {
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
                "INSERT INTO events VALUES($p0,$p1,$p2) ON CONFLICT(url) DO UPDATE SET data=excluded.data,opened=excluded.opened",
                merged.Url,
                Json(merged),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            );
            foreach (var t in merged.Talks)
                Exec("INSERT OR IGNORE INTO talks(event,id) VALUES($p0,$p1)", merged.Url, t.Id);
        });
        return merged;
    }

    public void Delete(string url)
    {
        Exec("DELETE FROM events WHERE url=$p0", url);
        var dir = Path.Combine(Folder, "decks", Links.Hash(url));
        if (Directory.Exists(dir))
            Directory.Delete(dir, true);
    }

    public string CachePath(Book book)
    {
        var version = Rows(
                "SELECT hash FROM cache_versions WHERE event=$p0 AND talk=$p1 AND deck=$p2",
                r => r.GetString(0),
                book.Event,
                book.Talk,
                book.Deck
            )
            .FirstOrDefault();
        return VersionPath(book, version);
    }

    private string VersionPath(Book b, string? version) =>
        Path.Combine(
            Folder,
            "decks",
            Links.Hash(b.Event),
            Links.Hash(b.Talk + "\n" + b.Deck) + (version == null ? "" : "." + version) + ".pdf"
        );

    public void ReplaceCachedBook(Book b, string downloaded, string hash)
    {
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new ArgumentException("Invalid content hash.");
        var previous = CachePath(b);
        var next = VersionPath(b, hash);
        if (!File.Exists(next))
            File.Move(downloaded, next);
        // Switch to the validated file and discard the superseded workspace as a
        // single transaction. A failed transaction still points to the previous PDF.
        Atomic(() =>
        {
            Exec(
                "INSERT OR REPLACE INTO cache_versions VALUES($p0,$p1,$p2,$p3)",
                b.Event,
                b.Talk,
                b.Deck,
                hash
            );
            Exec(
                "DELETE FROM books WHERE event=$p0 AND talk=$p1 AND deck=$p2",
                b.Event,
                b.Talk,
                b.Deck
            );
        });
        if (previous != next)
            File.Delete(previous);
    }

    public HashSet<string> Bookmarks(string url) =>
        Rows("SELECT id FROM talks WHERE event=$p0 AND bookmark=1", r => r.GetString(0), url)
            .ToHashSet();

    public void Bookmark(string url, string id, bool value) =>
        Exec("UPDATE talks SET bookmark=$p2 WHERE event=$p0 AND id=$p1", url, id, value);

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
        Exec(
            "INSERT OR IGNORE INTO books(event,talk,deck) VALUES($p0,$p1,$p2)",
            b.Event,
            b.Talk,
            b.Deck
        );
        return Rows(
                "SELECT id FROM books WHERE event=$p0 AND talk=$p1 AND deck=$p2",
                r => r.GetInt64(0),
                b.Event,
                b.Talk,
                b.Deck
            )
            .Single();
    }

    public List<(long Id, string Talk, string Deck)> Annotated(string url) =>
        Rows(
            "SELECT id,talk,deck FROM books WHERE event=$p0 AND EXISTS(SELECT 1 FROM marks WHERE book=books.id)",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2)),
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
            foreach (var edit in edits)
                Apply(id, edit, true);
            Exec("DELETE FROM edits WHERE book=$p0 AND undone=1", id);
            Exec("INSERT INTO edits(book,data) VALUES($p0,$p1)", id, Json(edits));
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
