using System.Globalization;

namespace IndicoInk.Core;

// Indico timestamps are wall-clock values. Always project from the saved talk,
// never from a previously displayed (possibly already converted) copy.
public sealed class AgendaClock(string zoneId, bool preferLocal, TimeZoneInfo? localZone = null)
{
    private readonly TimeZoneInfo? source = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var zone) ? zone : null;
    private readonly TimeZoneInfo local = localZone ?? TimeZoneInfo.Local;
    public bool CanConvert => source != null;
    public bool UsesLocal => preferLocal && CanConvert;
    private string EventLabel => string.IsNullOrWhiteSpace(zoneId) ? "Event time" : $"Event time · {zoneId}";
    public string Label => !CanConvert ? $"{EventLabel} · Local time unavailable because the event time zone is missing or unknown."
        : UsesLocal ? $"Local time · {local.Id}" : EventLabel;

    public Talk Display(Talk talk) => Display(talk, out _);

    public Talk Display(Talk talk, out bool unavailable)
    {
        unavailable = false;
        if (!UsesLocal) return talk;
        string? Convert(string value)
        {
            if (value.Length == 0) return value;
            if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                return null;
            var time = DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
            if (source!.IsInvalidTime(time) || source.IsAmbiguousTime(time)) return null;
            return TimeZoneInfo.ConvertTime(time, source, local).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        var start = Convert(talk.Start);
        var end = Convert(talk.End);
        unavailable = start == null || end == null;
        return unavailable ? talk : talk with { Start = start!, End = end! };
    }

    public string FallbackLabel => $"{EventLabel} · This talk’s time cannot be converted reliably.";

    public Talk? Follow(IEnumerable<Talk> originals, string? id) =>
        originals.FirstOrDefault(t => t.Id == id) is { } selected ? Display(selected) : null;
}
