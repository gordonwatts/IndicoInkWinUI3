namespace IndicoInk.Core;

public sealed record NoteReview(string Ticket, Book Book, int Page, string[] Copies);

public sealed partial class Library
{
    // Undoing a pre-merge snapshot could silently erase edits from another device.
    // Only record a reason when Undo itself (not just Redo) was previously available.
    private void ClearMergedHistory(long id)
    {
        Exec("""
            INSERT OR IGNORE INTO sync_lost_undo SELECT book FROM edits
                WHERE book=$p0 AND undone=0 LIMIT 1;
            DELETE FROM edits WHERE book=$p0;
            """, id);
    }

    public bool UndoClearedBySync(long id) =>
        Rows("SELECT 1 FROM sync_lost_undo WHERE book=$p0", r => r.GetInt32(0), id).Count != 0;

    // Resolve marks at review time. Notebook pages can move, and an author may
    // have edited or removed a copy since the merge. Don't retain deleted text.
    private const string ReviewSource = """
        FROM sync_reviews r
        JOIN sync_marks s ON s.book=r.book AND s.entity=r.entity
        JOIN marks m ON m.book=s.book AND m.page=s.page AND m.id=s.id
        WHERE json_extract(m.data,'$.Text') IS NOT NULL
        """;

    public bool HasNoteReviews() =>
        Rows("SELECT 1 " + ReviewSource + " GROUP BY r.ticket HAVING count(*)>1 LIMIT 1",
            r => r.GetInt32(0)).Count != 0;

    public List<NoteReview> NoteReviews() =>
        Rows("SELECT r.ticket,r.book,m.page,json_extract(m.data,'$.Text') " + ReviewSource +
            " ORDER BY r.book,m.page,r.ticket,m.id",
            r => (Ticket: r.GetString(0), Book: r.GetInt64(1), Page: r.GetInt32(2), Text: r.GetString(3)))
        .GroupBy(x => (x.Ticket, x.Book, x.Page)).Where(g => g.Count() > 1)
        .Select(g => new NoteReview(g.Key.Ticket, BookFor(g.Key.Book), g.Key.Page, g.Select(x => x.Text).ToArray()))
        .ToList();

    public void AcknowledgeReviews(IEnumerable<NoteReview> reviews) => Atomic(() =>
    {
        foreach (var review in reviews)
            Exec("DELETE FROM sync_reviews WHERE ticket=$p0", review.Ticket);
    });
}
