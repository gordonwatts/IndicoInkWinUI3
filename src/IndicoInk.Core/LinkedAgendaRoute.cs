namespace IndicoInk.Core;

public enum AgendaTarget { Automatic, IndicoInk, Browser }

public sealed record LinkedAgendaRoute(string Url, AgendaTarget Target)
{
    public static AgendaTarget DefaultTarget(string link) =>
        string.IsNullOrWhiteSpace(link) ? AgendaTarget.Automatic :
        Links.Event(link) != null ? AgendaTarget.IndicoInk : AgendaTarget.Browser;

    public static async Task<LinkedAgendaRoute?> Resolve(
        Talk session, string parentUrl, AgendaTarget requested, Func<Uri, Task<Conference>> lookup)
    {
        var link = session.LinkedAgenda;
        if (string.IsNullOrWhiteSpace(link))
        {
            // The session URL belongs to the parent event, not the linked agenda.
            if (Links.Event(parentUrl) is not Uri parent)
                return null;
            var latest = await lookup(parent);
            link = latest.Talks.FirstOrDefault(t => t.Id == session.Id)?.LinkedAgenda;
            if (string.IsNullOrWhiteSpace(link))
                return null;
        }
        return new(link, requested == AgendaTarget.Automatic ? DefaultTarget(link) : requested);
    }
}
