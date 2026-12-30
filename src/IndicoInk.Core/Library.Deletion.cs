namespace IndicoInk.Core;

public sealed partial class Library
{
    // An event's initial generation is zero, including every pre-upgrade record.
    // Simultaneous deletes advance to the same generation without relying on clocks.
    private long Generation(string url) =>
        Rows("SELECT generation FROM sync_generations WHERE event=$p0", r => r.GetInt64(0), url)
            .SingleOrDefault();

    public void DeleteEverywhere(string url)
    {
        if (SyncConnection == null)
            throw new InvalidOperationException("This device is not paired.");
        Atomic(() =>
        {
            if (Get(url) == null)
                return;
            AdvanceGeneration(url, checked(Generation(url) + 1));
            var deletion = Record(new("delete", url), null, []);
            deletion.Validate(deletion.Workspace, deletion.Id);
        });
    }

    private void AdvanceGeneration(string url, long generation)
    {
        Exec("INSERT OR REPLACE INTO sync_generations VALUES($p0,$p1)", url, generation);
        // Include received batches and prepared but not yet published outbox files.
        // Keep only IDs and a digest in the durable cleanup queue, never the deleted text.
        var affected = Rows(
            """
            SELECT b.id FROM sync_batches b WHERE EXISTS (
                SELECT 1 FROM json_each(b.body,'$.Records') r
                WHERE json_extract(r.value,'$.Key.Event')=$p0 AND json_extract(r.value,'$.Key.Kind')!='delete'
            )
            """, r => r.GetString(0), url);
        foreach (var id in affected)
        {
            var body = Rows("SELECT body FROM sync_batches WHERE id=$p0", r => r.GetString(0), id).Single();
            var batch = Parse<SyncBatch>(body);
            RetireBatch(batch.Id, body,
                batch.Records.Where(r => r.Key.Event == url && r.Key.Kind != "delete").Select(r => r.Id).ToArray());
            // Repack unrelated queued edits under a new filename if publication raced deletion.
            Exec("UPDATE sync_log SET batch=NULL WHERE batch=$p0; DELETE FROM sync_batches WHERE id=$p0", id);
        }
        Exec(
            """
            DELETE FROM sync_dirty WHERE event=$p0;
            DELETE FROM sync_heads WHERE json_extract(entity,'$.Event')=$p0;
            DELETE FROM sync_superseded WHERE json_extract(entity,'$.Event')=$p0;
            DELETE FROM sync_log WHERE json_extract(body,'$.Key.Event')=$p0
                AND json_extract(body,'$.Key.Kind')!='delete';
            """, url);
        RemoveLocalConference(url);
    }

    private void RetireBatch(Guid id, string body, Guid[] obsolete) =>
        Exec("INSERT OR REPLACE INTO sync_retired VALUES($p0,$p1)",
            id.ToString("D"), Json(new RetiredBatch(id, Links.Hash(body), obsolete)));

    public List<RetiredBatch> RetiredBatches(int limit) =>
        Rows("SELECT cleanup FROM sync_retired ORDER BY rowid LIMIT $p0",
            r => Parse<RetiredBatch>(r.GetString(0)), limit);

    public void RetiredSync(Guid id) => Exec("DELETE FROM sync_retired WHERE id=$p0", id.ToString("D"));
}
