using System.Globalization;

namespace IndicoInk.Core;

public readonly record struct AgendaUpdate(DateTimeOffset? Fetched, bool Final)
{
    internal static DateTimeOffset? End(string date, string time, string zoneId)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone)
            || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return null;
        // A date-only export may still have talks late on the last day.
        var end = TimeOnly.MaxValue;
        if (time.Length != 0 && !TimeOnly.TryParse(time, CultureInfo.InvariantCulture, out end))
            return null;
        var local = day.ToDateTime(end);
        return zone.IsInvalidTime(local) ? null : TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    public string Age(DateTimeOffset now)
    {
        if (Fetched == null)
            return "Last update unknown.";
        var days = Math.Max(0, (now - Fetched.Value).Days);
        return $"Last updated {days} {(days == 1 ? "day" : "days")} ago.";
    }

    public async Task<Conference?> OnOpen(Conference saved, Network network, CancellationToken ct) =>
        saved.Web || Final || Links.Event(saved.Url) is not Uri url
            ? null
            : await network.Event(url, ct).ConfigureAwait(false);
}

public sealed partial class Library
{
    public AgendaUpdate LastAgendaUpdate(string url) => Rows(
        "SELECT fetched,final FROM agenda_updates WHERE event=$p0",
        r => new AgendaUpdate(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)), r.GetBoolean(1)), url)
        .SingleOrDefault();

    public Conference SaveFetched(Conference incoming, bool refresh, DateTimeOffset now, List<string>? removed = null, List<SplitCopies>? copies = null)
    {
        Conference result = incoming;
        Atomic(() =>
        {
            var old = Get(incoming.Url);
            if (old == null || Json(old) != Json(incoming))
                result = Save(incoming, copies);
            if (refresh && old != null && AgendaChanges.Compare(old, result, now) is { Any: true } changes)
            {
                Exec("INSERT OR REPLACE INTO agenda_changes VALUES($p0,$p1)", incoming.Url, Json(changes));
                removed?.AddRange(changes.Removed);
            }
            Exec("INSERT OR REPLACE INTO agenda_updates VALUES($p0,$p1,$p2)",
                incoming.Url, now.ToUnixTimeMilliseconds(), refresh && now >= incoming.FetchedEnd);
        });
        return result;
    }

    public Conference? ApplyOpeningRefresh(Conference saved, Conference incoming, DateTimeOffset now,
        List<string>? removed = null, List<SplitCopies>? copies = null)
    {
        // A delete, hide, sync import or newer manual refresh can win during the request.
        Conference? result = null;
        Atomic(() =>
        {
            if (incoming.Url != saved.Url || Get(saved.Url) is not { } current || Json(current) != Json(saved)
                || Rows("SELECT 1 FROM sync_hidden WHERE event=$p0", r => true, saved.Url).Any())
                return;
            var updated = SaveFetched(incoming, true, now, removed, copies);
            if (Json(updated) != Json(saved)) result = updated;
        });
        return result;
    }
}
