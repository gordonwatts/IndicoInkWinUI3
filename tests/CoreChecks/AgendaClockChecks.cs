using IndicoInk.Core;

internal static class AgendaClockChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+03", TimeSpan.FromHours(3), "East", "East");
        var selected = new Talk("late", "Workshop", "", "", "", "2026-07-07 22:15", "2026-07-07 23:00", "", []);
        Talk[] talks = [selected with { Id = "early", Start = "2026-07-07 11:00" }, selected];
        var prefs = new Preferences { LocalAgendaTime = true };
        var clock = new AgendaClock("UTC", prefs.LocalAgendaTime, zone);
        var local = clock.Follow(talks, selected.Id)!;
        check(local.Id == "late" && local.Day == "2026-07-08" && local.Time == "01:15"
            && local.End == "2026-07-08 02:00:00" && clock.Label.Contains(zone.Id),
            "selected Tuesday session follows its ID across midnight with the local zone");
        var original = new AgendaClock("UTC", false, zone);
        check(original.Follow(talks, local.Id) == selected && original.Label.Contains("UTC"),
            "switching back restores the selected Tuesday talk without double conversion");
        foreach (var list in new[] { "Agenda", "Search", "Bookmarks", "Annotated" })
        {
            var results = AgendaQuery.Select(talks.Select(clock.Display), list, local.Day, "All", "Workshop",
                new HashSet<string> { selected.Id }, new[] { selected.Id });
            check(results.Contains(local), $"{list} uses the same selected time");
        }
        var unknown = new AgendaClock("No/SuchZone", prefs.LocalAgendaTime, zone);
        check(!unknown.UsesLocal && !unknown.CanConvert && unknown.Display(selected) == selected
            && unknown.Label.Contains("unavailable") && unknown.Label.Contains("No/SuchZone"),
            "unavailable zone shows event time with an explanation");
        var next = new AgendaClock("UTC", prefs.LocalAgendaTime, zone);
        check(next.UsesLocal && next.Display(selected) == local && next.Follow(talks, "removed") == null,
            "unavailable zone leaves global preference intact for the next conference");
        var malformed = selected with { End = "unknown" };
        check(clock.Display(malformed, out var failed) == malformed && failed,
            "unconvertible end time leaves both times in the same zone");
    }
}
