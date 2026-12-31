namespace IndicoInk.Core;

// Resolve against the imported conference, not against friendly IDs or filenames.
// A single shared attachment can be inherited by several different talks.
public sealed record IndicoDestination(Talk? Talk = null, Material? Deck = null, string? Notice = null)
{
    public static IndicoDestination Resolve(Conference conference, Uri requested)
    {
        if (conference.Web || Links.Event(requested.AbsoluteUri) is not Uri parent ||
            Links.Event(conference.Url) != parent)
            return new();

        string path = requested.AbsolutePath.TrimEnd('/');
        if (path == parent.AbsolutePath)
            return new();

        bool Matches(string value) => Links.Https(value) is Uri link &&
            link.Authority == requested.Authority && link.AbsolutePath.TrimEnd('/') == path;

        var talks = conference.Talks.Where(t => !t.Archived).ToList();
        var decks = (from t in talks
                     from m in t.Materials
                     where !m.Archived && m.IsSlide && Matches(m.Url)
                     select (Talk: t, Deck: m)).ToList();
        if (decks.Count > 0)
        {
            // Preserve distinct query-based downloads even when the paths coincide.
            var exact = decks.Where(d => new Uri(d.Deck.Url).Query == requested.Query).ToList();
            if (exact.Count == 1)
                return new(exact[0].Talk, exact[0].Deck);
            if (exact.Count == 0 && decks.Count == 1 && new Uri(decks[0].Deck.Url).Query.Length == 0)
                return new(decks[0].Talk, decks[0].Deck);
            return new(Notice: "Couldn’t identify a unique slide deck. Showing the conference agenda.");
        }

        var matches = talks.Where(t => Matches(t.Url)).Take(2).ToList();
        if (matches.Count == 1)
            return new(matches[0]);
        if (matches.Count > 1)
            return new(Notice: "More than one talk matches this link. Showing the conference agenda.");
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Skip(2).Any(s => s is "contributions" or "attachments" or "slides" or "material")
            || new Material("", requested.AbsoluteUri).IsSlide
            ? new(Notice: "Couldn’t find the linked talk or slides. Showing the conference agenda.")
            : new();
    }
}
