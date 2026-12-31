using IndicoInk.Core;

internal static class LinkedAgendaChecks
{
    public static async Task Run(Conference parent, Talk talk, Action<bool, string> check)
    {
        var session = talk with { Id = "session/1", Url = parent.Url + "/sessions/1/" };
        check(LinkedAgendaRoute.DefaultTarget("") == AgendaTarget.Automatic,
            "unknown linked agenda does not advertise a browser or app destination");
        foreach (var (link, expected) in new[]
        {
            ("https://indico.example/event/8/timetable/?day=2", AgendaTarget.IndicoInk),
            ("https://external.example/schedule?day=2", AgendaTarget.Browser),
        })
        foreach (var known in new[] { true, false })
        foreach (var requested in Enum.GetValues<AgendaTarget>())
        {
            int calls = 0;
            var resolved = session with { LinkedAgenda = link };
            var route = await LinkedAgendaRoute.Resolve(known ? resolved : session, parent.Url, requested, uri =>
            {
                calls++;
                if (uri.AbsoluteUri != parent.Url)
                    throw new Exception("Expected lookup of the parent agenda.");
                return Task.FromResult(parent with { Talks = [talk, resolved] });
            });
            var target = requested == AgendaTarget.Automatic ? expected : requested;
            check(route == new LinkedAgendaRoute(link, target) && calls == (known ? 0 : 1),
                $"linked agenda {link}, known={known}, {requested} opens via {target}");
        }
        check(await LinkedAgendaRoute.Resolve(session, parent.Url, AgendaTarget.Browser,
            _ => Task.FromResult(parent)) == null, "missing link never falls back to the parent session URL");
    }
}
