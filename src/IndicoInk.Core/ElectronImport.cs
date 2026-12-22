using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace IndicoInk.Core;

public sealed partial class Library
{
    // Take a read transaction over the source, including its WAL. Each conference
    // is committed independently. A canceled or interrupted run can be repeated.
    public (int Events, int Marks, int Files) ImportElectron(string source, CancellationToken ct)
    {
        using var old = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = source,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()
        );
        old.Open();
        using var snapshot = old.BeginTransaction(deferred: true);
        List<Dictionary<string, string>> Read(string sql, string? id = null)
        {
            using var cmd = old.CreateCommand();
            cmd.Transaction = snapshot;
            cmd.CommandText = sql;
            if (id != null)
                cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            var rows = new List<Dictionary<string, string>>();
            while (r.Read())
                rows.Add(
                    Enumerable
                        .Range(0, r.FieldCount)
                        .ToDictionary(r.GetName, i =>
                            r.IsDBNull(i) ? "" : r.GetValue(i).ToString() ?? ""
                        )
                );
            return rows;
        }
        var events = Read("SELECT * FROM conferences ORDER BY last_opened_at");
        var imported = 0;
        var marks = 0;
        var files = 0;
        var cache = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!, "deck-cache");
        if (
            !Directory.Exists(cache)
            && Path.GetFileName(Path.GetDirectoryName(source)) == "history"
        )
            cache = Path.Combine(
                Directory.GetParent(Path.GetDirectoryName(source)!)!.FullName,
                "deck-cache"
            );
        foreach (var ev in events)
        {
            ct.ThrowIfCancellationRequested();
            var url = ev["source_url"];
            string eventId = ev["id"];
            var talks = Read("SELECT * FROM talks WHERE conference_id=$id", eventId);
            var decks = Read("SELECT * FROM decks WHERE conference_id=$id", eventId)
                .ToLookup(r => r["talk_id"]);
            var zone = ev.GetValueOrDefault("time_zone") ?? "UTC";
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var tz))
                tz = TimeZoneInfo.Utc;
            string Stamp(string s) =>
                long.TryParse(s, out var time)
                    ? TimeZoneInfo
                        .ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(time), tz)
                        .ToString("yyyy-MM-dd HH:mm:ss")
                    : "";
            var mapped = new List<Talk>();
            var oldById = new Dictionary<string, Talk>();
            foreach (var t in talks)
            {
                var linked = t.GetValueOrDefault("entry_kind") == "linked-agenda";
                var id = (linked ? "session/" : "") + t["contribution_id"];
                var mats = decks[t["id"]]
                    .Where(d =>
                        d.GetValueOrDefault("kind") != "notebook"
                        && !d["source_url"].StartsWith("notebook:")
                    )
                    .Select(d => new Material(
                        d["display_name"],
                        d["source_url"],
                        d["mime_type"],
                        d.GetValueOrDefault("upstream_status") == "missing"
                    ))
                    .ToList();
                var item = new Talk(
                    id,
                    t["title"],
                    t["speaker"],
                    t["session_title"],
                    t["room"],
                    Stamp(t["starts_at"]),
                    Stamp(t["ends_at"]),
                    t["contribution_url"],
                    mats,
                    "",
                    t.GetValueOrDefault("linked_agenda_url") ?? "",
                    t.GetValueOrDefault("upstream_status") == "missing"
                );
                mapped.Add(item);
                oldById[t["id"]] = item;
            }
            var existing = Get(url);
            var combined =
                existing == null
                    ? new Conference(
                        url,
                        ev["title"],
                        ev["dates"],
                        zone,
                        mapped,
                        ev.GetValueOrDefault("source_kind") == "web"
                    )
                    : existing with
                    {
                        Talks = existing
                            .Talks.Select(t =>
                                oldById.Values.FirstOrDefault(oldTalk => oldTalk.Id == t.Id)
                                    is Talk fromOld
                                    ? t with
                                    {
                                        Materials = t
                                            .Materials.Concat(fromOld.Materials)
                                            .DistinctBy(m => m.Url)
                                            .ToList(),
                                    }
                                    : t
                            )
                            .Concat(mapped.Where(t => existing.Talks.All(x => x.Id != t.Id)))
                            .ToList(),
                    };
            var staged = new List<string>();
            try
            {
                Atomic(() =>
                {
                    Save(combined);
                    foreach (var t in talks)
                    {
                        var item = oldById[t["id"]];
                        // Older builds recorded annotation imports but had no bookmark marker.
                        // A previously imported annotation also identifies a returning talk.
                        var returningTalk = false;
                        foreach (var d in decks[t["id"]])
                        {
                            ct.ThrowIfCancellationRequested();
                            var key = new Book(
                                url,
                                item.Id,
                                d.GetValueOrDefault("kind") == "notebook"
                                || d["source_url"].StartsWith("notebook:")
                                    ? Book.Notebook
                                    : d["source_url"]
                            );
                            if (!key.IsNotebook)
                            {
                                key = key with { Version = Book.UnknownVersion };
                                if (Regex.IsMatch(eventId, "^[a-zA-Z0-9_-]+$")
                                    && Regex.IsMatch(d["id"], "^[a-zA-Z0-9_-]+$"))
                                {
                                    var file = Path.Combine(cache, eventId, d["id"] + ".pdf");
                                    if (File.Exists(file))
                                    {
                                        var active = key with { Version = null };
                                        var targetPath = CachePath(active);
                                        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                                        var temp = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                                        staged.Add(temp);
                                        File.Copy(file, temp);
                                        using var pdf = File.OpenRead(temp);
                                        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pdf));
                                        pdf.Close();
                                        key = key with { Version = hash };
                                        if (!File.Exists(CachePath(key)))
                                            files++;
                                        BindCachedBook(active, temp, hash,
                                            select: CachedVersion(active) == null && !File.Exists(targetPath));
                                    }
                                }
                            }
                            var target = Open(key);
                            if (
                                d["selected"] == "1"
                                && !key.IsNotebook
                                && string.IsNullOrEmpty(Selection(url, item.Id))
                            )
                                Select(key);
                            var annotations = Read(
                                "SELECT a.id,a.kind,a.payload_json,s.slide_number FROM annotations a JOIN slides s ON s.id=a.slide_id WHERE a.deck_id=$id ORDER BY a.created_at",
                                d["id"]
                            );
                            foreach (var a in annotations)
                            {
                                var marker =
                                    "import/" + Links.Hash(url + "|" + d["id"] + "|" + a["id"]);
                                if (
                                    Rows(
                                        "SELECT 1 FROM imports WHERE event=$p0 AND marker=$p1",
                                        r => true,
                                        url,
                                        marker
                                    ).Count != 0
                                )
                                {
                                    returningTalk = true;
                                    continue;
                                }
                                var payload = JsonNode.Parse(a["payload_json"])
                                    ?? throw new InvalidDataException(
                                        "Empty annotation in the source database."
                                    );
                                float Number(JsonNode? n, string name, float def) =>
                                    n is JsonObject
                                    && float.TryParse(
                                        n[name]?.ToString(),
                                        System.Globalization.CultureInfo.InvariantCulture,
                                        out var f
                                    )
                                    && float.IsFinite(f)
                                        ? f
                                        : def;
                                var color = payload.Str("color");
                                if (!Regex.IsMatch(color, "^#[0-9A-Fa-f]{6}$"))
                                    color = "#111111";
                                List<Sample> points =
                                    a["kind"] == "text"
                                        ? [new(Number(payload, "x", 0), Number(payload, "y", 0))]
                                        : (
                                            payload as JsonArray
                                            ?? payload["points"] as JsonArray
                                            ?? throw new InvalidDataException(
                                                "Missing stroke points."
                                            )
                                        )
                                            .Select(p => new Sample(
                                                Number(p, "x", 0),
                                                Number(p, "y", 0),
                                                Number(p, "pressure", .5f)
                                            ))
                                            .ToList();
                                var mark = new Mark(
                                    a["id"],
                                    color,
                                    Number(payload, "baseWidth", 2),
                                    points,
                                    a["kind"] == "text"
                                        ? payload["text"]?.GetValue<string>() ?? ""
                                        : null,
                                    Math.Clamp(Number(payload, "width", .32f), .06f, 1)
                                );
                                Exec(
                                    "INSERT OR IGNORE INTO marks(book,page,id,data) VALUES($p0,$p1,$p2,$p3)",
                                    target,
                                    int.Parse(a["slide_number"]),
                                    mark.Id,
                                    Json(mark)
                                );
                                Exec("INSERT INTO imports VALUES($p0,$p1)", url, marker);
                                marks++;
                            }
                            if (
                                Rows(
                                        "SELECT view IS NULL FROM books WHERE id=$p0",
                                        r => r.GetBoolean(0),
                                        target
                                    )
                                    .Single()
                            )
                            {
                                var view = Read(
                                        "SELECT * FROM view_state WHERE deck_id=$id",
                                        d["id"]
                                    )
                                    .FirstOrDefault();
                                var max = Read(
                                    "SELECT max(slide_number) n FROM slides WHERE deck_id=$id",
                                    d["id"]
                                )[0]["n"];
                                int.TryParse(max, out var pages);
                                int.TryParse(
                                    view?.GetValueOrDefault("current_slide_number"),
                                    out var page
                                );
                                SaveView(
                                    target,
                                    new(Math.Max(page, 1), 1, 0, 0, Math.Max(1, pages))
                                );
                            }
                        }
                        // Mark both source states, even for talks without decks. The event foreign
                        // key clears the marker if the entire conference is deleted and reimported.
                        using var first = Command("INSERT OR IGNORE INTO imports VALUES($p0,$p1)",
                            url, "bookmark/" + item.Id);
                        if (first.ExecuteNonQuery() == 1 && !returningTalk && t["bookmarked"] == "1")
                            Bookmark(url, item.Id, true);
                    }
                    SeedSync();
                });
                imported++;
            }
            finally
            {
                foreach (var f in staged)
                    File.Delete(f);
            }
        }
        return (imported, marks, files);
    }
}
