namespace IndicoInk.Core;

public static class AgendaQuery
{
    public static IEnumerable<Talk> Search(IEnumerable<Talk> talks, string query)
    {
        var text = query.Trim();
        return text.Length == 0 ? talks : talks.Where(t =>
            string.Join(" ", t.Title, t.Speaker, t.Session, t.Id, t.Room, t.Keywords)
                .Contains(text, StringComparison.CurrentCultureIgnoreCase));
    }

    // The caller supplies display times, so the selected day follows the active time zone.
    public static List<Talk> Select(IEnumerable<Talk> talks, string list, string day,
        string agendaFilter, string query, IReadOnlySet<string> bookmarks, ICollection<string> annotatedIds)
    {
        if (list == "Agenda")
            talks = talks.Where(t => t.Day == day);

        var matches = list switch
        {
            "Search" => Search(talks, query),
            "Bookmarks" => talks.Where(t => bookmarks.Contains(t.Id)),
            "Annotated" => talks.Where(t => annotatedIds.Contains(t.Id)),
            "Agenda" => agendaFilter switch
            {
                "Bookmarked" => talks.Where(t => bookmarks.Contains(t.Id)),
                "Annotated" => talks.Where(t => annotatedIds.Contains(t.Id)),
                "Slides available" => talks.Where(t => t.Materials.Any(m => m.IsSlide)),
                _ => talks,
            },
            _ => talks,
        };
        return matches.OrderBy(t => t.Start).ThenBy(t => t.Title).ToList();
    }
}
