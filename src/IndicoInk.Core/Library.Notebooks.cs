namespace IndicoInk.Core;

public sealed partial class Library
{
    public SlideReference? SlideLink(long id, int page) =>
        Rows("SELECT data FROM notebook_links WHERE book=$p0 AND page=$p1",
            r => Parse<SlideReference>(r.GetString(0)), id, page).FirstOrDefault();

    public void SetSlideLink(long id, int page, SlideReference reference) => Atomic(() =>
    {
        if (SlideLink(id, page) == reference)
            return;
        StoreSlideReference(id, page, reference);
        if (SyncConnection != null && HasMarks(id, page))
            Record(PageKey(id, BookFor(id), page, "reference"), Json(reference));
    });

    private void StoreSlideReference(long id, int page, SlideReference reference)
    {
        Exec("INSERT OR REPLACE INTO notebook_links VALUES($p0,$p1,$p2)", id, page, Json(reference));
        Reference(id, page, reference.Slide);
    }

    private void SeedLegacyNotebookPages(long id)
    {
        if (Rows("SELECT 1 FROM notebook_pages WHERE book=$p0 LIMIT 1", r => r.GetInt32(0), id).Count > 0)
            return;
        var book = BookFor(id);
        foreach (int page in Pages(id))
        {
            // Two profiles migrated from the same old library address the same legacy page.
            var stable = Links.Hash(Json(new { book.Event, book.Talk, page }))[..32];
            Exec("INSERT INTO notebook_pages VALUES($p0,$p1,$p2,$p1)",
                id, page, Guid.ParseExact(stable, "N").ToString("D"));
        }
    }

    private (Guid Id, int Position) EnsureNotebookPage(long id, int page)
    {
        SeedLegacyNotebookPages(id);
        var present = Rows("SELECT id,position FROM notebook_pages WHERE book=$p0 AND page=$p1",
            r => (Guid.Parse(r.GetString(0)), r.GetInt32(1)), id, page);
        if (present.Count > 0)
            return present.Single();
        var pageId = Guid.NewGuid();
        // Display numbers compact on receipt. A remote page at position 3 can
        // be displayed as page 1, so appends must follow its stored position.
        // Reserve the intervening positions if the user skips blank pages.
        var position = Rows(
            """
            SELECT position + ($p1 - page) FROM notebook_pages
            WHERE book=$p0 AND page<$p1 ORDER BY page DESC LIMIT 1
            """, r => r.GetInt32(0), id, page).DefaultIfEmpty(page).Single();
        Exec("INSERT INTO notebook_pages VALUES($p0,$p1,$p2,$p3)", id, page, pageId.ToString("D"), position);
        return (pageId, position);
    }

    private int LocateNotebookPage(long id, SyncKey key)
    {
        SeedLegacyNotebookPages(id);
        var pageId = key.Page.ToString("D");
        var present = Rows("SELECT page,position FROM notebook_pages WHERE book=$p0 AND id=$p1",
            r => (Page: r.GetInt32(0), Position: r.GetInt32(1)), id, pageId);
        if (present.Count > 0)
        {
            if (present[0].Position != key.Position)
                throw new InvalidDataException("Conflicting notebook page identity.");
            return present[0].Page;
        }
        var slot = Rows("SELECT coalesce(max(page),0)+1 FROM notebook_pages WHERE book=$p0",
            r => r.GetInt32(0), id).Single();
        ClearBlankReference(id, slot);
        Exec("INSERT INTO notebook_pages VALUES($p0,$p1,$p2,$p3)", id, slot, pageId, key.Position);
        return slot;
    }

    // Browsing a deck can set a reference before the first mark creates a
    // page. A remote or compacted page must never inherit that blank's link.
    private void ClearBlankReference(long id, int page)
    {
        Exec("DELETE FROM refs WHERE book=$p0 AND page=$p1", id, page);
        Exec("DELETE FROM notebook_links WHERE book=$p0 AND page=$p1", id, page);
    }

    private void SortNotebook(long id)
    {
        var pages = Rows("SELECT page FROM notebook_pages WHERE book=$p0 ORDER BY position,id",
            r => r.GetInt32(0), id);
        var moves = pages.Select((old, index) => (Old: old, New: index + 1))
            .Where(move => move.Old != move.New).ToList();
        if (moves.Count == 0)
            return;
        foreach (var blank in moves.Select(m => m.New).Except(pages))
            ClearBlankReference(id, blank);
        foreach (var table in new[] { "notebook_pages", "marks", "sync_marks", "refs", "notebook_links" })
        {
            foreach (var (old, _) in moves)
                Exec($"UPDATE {table} SET page=-page WHERE book=$p0 AND page=$p1", id, old);
            foreach (var (old, next) in moves)
                Exec($"UPDATE {table} SET page=$p2 WHERE book=$p0 AND page=$p1", id, -old, next);
        }
        var view = View(id);
        var moveTo = moves.FirstOrDefault(move => move.Old == view.Page).New;
        if (moveTo > 0)
            SaveView(id, view with { Page = moveTo, Offset = 0 });
        Exec("DELETE FROM edits WHERE book=$p0", id);
    }
}
