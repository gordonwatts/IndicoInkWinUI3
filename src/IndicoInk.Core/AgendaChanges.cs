namespace IndicoInk.Core;

public sealed record AgendaChanges(DateTimeOffset Updated, List<string> Added, List<string> Edited,
    List<string> Removed, List<string> Restored)
{
    public bool Any => Added.Count + Edited.Count + Removed.Count + Restored.Count > 0;

    internal static AgendaChanges Compare(Conference old, Conference current, DateTimeOffset now)
    {
        var changes = new AgendaChanges(now, [], [], [], []);
        var prior = old.Talks.ToDictionary(t => t.Id);
        // Compare the merged catalog. Missing talks survive as archived entries, whereas
        // a retired identity after a split is not a removal.
        foreach (var talk in current.Talks)
        {
            var name = talk.Start.Length == 0 ? talk.Title : $"{talk.Title} ({talk.Start})";
            if (!prior.TryGetValue(talk.Id, out var before))
            {
                if (!talk.Archived) changes.Added.Add(name);
            }
            else if (talk.Archived != before.Archived)
                (talk.Archived ? changes.Removed : changes.Restored).Add(name);
            else if (!talk.Archived && (before with { Materials = talk.Materials } != talk
                || !before.Materials.SequenceEqual(talk.Materials)))
                changes.Edited.Add(name);
        }
        return changes;
    }
}

public sealed partial class Library
{
    public AgendaChanges? LastAgendaChanges(string url) =>
        Rows("SELECT summary FROM agenda_changes WHERE event=$p0",
            r => Parse<AgendaChanges>(r.GetString(0)), url).SingleOrDefault();
}
