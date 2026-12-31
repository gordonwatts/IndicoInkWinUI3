using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using IndicoInk.Core;
using ModelContextProtocol;

public sealed partial class LibraryTools
{
    private sealed record SearchResult(string ConferenceUrl, string ConferenceTitle, string Id,
        string Title, string Speaker, string Session, DateOnly? Date, string Start, string Zone,
        bool Bookmarked, int Pages, bool RemovedFromAgenda);

    [Description("Search saved talk metadata across conferences. Use ConferenceUrl and Id as url and talkId for export_notes. Dates are inclusive in each conference's time zone. Either date bound excludes unscheduled talks.")]
    public string SearchTalks(
        [Description("Case-insensitive substring of title, speaker, session, contribution ID, room or keywords. Blank matches all.")]
        string query = "",
        [Description("Exact saved URL from list_conferences. Omit for all conferences.")]
        string? conferenceUrl = null,
        bool annotatedOnly = false, bool bookmarkedOnly = false,
        [Description("First date (yyyy-MM-dd).")] string? startDate = null,
        [Description("Last date (yyyy-MM-dd).")] string? endDate = null,
        [Description("Page size, 1 to 200 (default 50).")] int limit = 50,
        [Description("Number of matches to skip, zero or greater (default 0).")] int offset = 0)
    {
        var first = Bound(startDate, nameof(startDate));
        var last = Bound(endDate, nameof(endDate));
        if (first > last)
            throw new McpException("startDate must be on or before endDate.");
        if (limit is < 1 or > 200 || offset < 0)
            throw new McpException("Use limit from 1 to 200 and a nonnegative offset.");

        using var db = new Library(folder);
        return db.ReadSnapshot(() =>
        {
            var urls = db.Events().Select(e => e.Url);
            if (conferenceUrl != null)
            {
                if (!urls.Contains(conferenceUrl))
                    throw new McpException("Use a saved URL from list_conferences.");
                urls = [conferenceUrl];
            }
            // A talk ID is unique only within its conference. Break ties independently
            // of the order in which the user last opened conferences.
            var page = urls.SelectMany(Matches)
                .OrderBy(m => m.Date == null)
                .ThenBy(m => m.Start, StringComparer.Ordinal)
                .ThenBy(m => m.Title)
                .ThenBy(m => m.ConferenceUrl, StringComparer.Ordinal)
                .ThenBy(m => m.Id, StringComparer.Ordinal)
                .Skip(offset).Take(limit);
            return JsonSerializer.Serialize(page);
        });

        IEnumerable<SearchResult> Matches(string url)
        {
            var conference = Find(db, url);
            var bookmarks = db.Bookmarks(url);
            var counts = db.Counts(url);
            foreach (var talk in AgendaQuery.Search(conference.Talks, query))
            {
                var bookmarked = bookmarks.Contains(talk.Id);
                var pages = counts.GetValueOrDefault(talk.Id);
                if ((bookmarkedOnly && !bookmarked) || (annotatedOnly && pages == 0))
                    continue;
                var date = ParseDate(talk.Day);
                if (date == null && (first != null || last != null))
                    continue;
                if (date < first || date > last)
                    continue;
                yield return new(url, conference.Title, talk.Id, talk.Title, talk.Speaker, talk.Session,
                    date, talk.Start, conference.Zone, bookmarked, pages, talk.Archived);
            }
        }
    }

    private static DateOnly? Bound(string? value, string name) => value == null ? null :
        ParseDate(value) ?? throw new McpException($"Use yyyy-MM-dd for {name}.");

    private static DateOnly? ParseDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : null;
}
