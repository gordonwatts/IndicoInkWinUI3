namespace IndicoInk.Core;

public sealed record LocalOnlyChange(string Event, string Talk, string Location, string Reason)
{
    public string Message => $"{Location} is saved only on this device. {Reason} Other devices may have an older copy.";
}

public sealed record LocalOnlyTalk(string Event, string ConferenceTitle, string Talk, string TalkTitle, string Details);

public sealed partial class Library
{
    // Rejected records stay in the journal (state 2), but only current heads
    // matter. Include oversized notes still awaiting validation, even on pause.
    public List<LocalOnlyChange> LocalOnlyChanges(string? url = null, string? talk = null)
    {
        var candidates = Rows(
            """
            SELECT l.body, m.page, l.pending
            FROM sync_log l JOIN sync_heads h ON h.id=l.id
            LEFT JOIN sync_marks m ON m.entity=h.entity AND m.id=json_extract(l.body,'$.Branch')
            WHERE l.pending IN (1,2)
            AND (l.pending=2 OR (l.batch IS NULL AND length(CAST(l.body AS BLOB))>$p0 AND json_extract(h.entity,'$.Kind')='mark'))
            AND ($p1 IS NULL OR (json_extract(h.entity,'$.Event')=$p1 AND json_extract(h.entity,'$.Talk')=$p2))
            ORDER BY l.rowid
            """,
            r => (Record: Parse<SyncRecord>(r.GetString(0)), Page: r.IsDBNull(1) ? (int?)null : r.GetInt32(1),
                Rejected: r.GetInt32(2) == 2), SyncRecord.MaxNoteLength, url, talk);
        var result = new List<LocalOnlyChange>();
        foreach (var (record, page, rejected) in candidates)
        {
            var key = record.Key;
            var text = key.Kind == "mark" && record.Value != null ? Parse<Mark>(record.Value).Text : null;
            var oversized = text?.Length > SyncRecord.MaxNoteLength;
            if (!rejected && !oversized) continue;
            var location = key.Deck == Book.Notebook ? $"notebook page {page ?? key.Position}"
                : key.Slide > 0 ? $"slide {key.Slide}" : "";
            var item = key.Kind switch
            {
                "mark" when text != null => $"Note “{Preview(text)}”",
                "mark" => "Ink",
                "reference" => "Slide reference",
                "bookmark" => "Bookmark",
                _ => "Agenda",
            };
            result.Add(new(key.Event, key.Talk, location == "" ? item : $"{item} on {location}",
                oversized ? "The note exceeds the sync limit. Shorten it to 65,536 characters or fewer or split it across notes."
                    : "This change exceeds sync limits. Try a smaller edit."));
        }
        return result;
    }

    private static string Preview(string text)
    {
        var preview = text[..Math.Min(text.Length, 36)].ReplaceLineEndings(" ").Trim();
        if (preview.Length > 0 && char.IsHighSurrogate(preview[^1])) preview = preview[..^1];
        return text.Length > 36 ? preview + "…" : preview;
    }

    public IEnumerable<LocalOnlyTalk> LocalOnlyTalks()
    {
        foreach (var group in LocalOnlyChanges().GroupBy(c => c.Event))
        {
            var ev = Get(group.Key);
            if (ev == null) continue;
            foreach (var changes in group.GroupBy(c => c.Talk))
            {
                var talk = ev.Talks.FirstOrDefault(t => t.Id == changes.Key);
                yield return new(ev.Url, ev.Title, changes.Key, talk?.Title ?? "",
                    string.Join(Environment.NewLine, changes.Select(c => c.Message)));
            }
        }
    }
}
