using IndicoInk.Core;

namespace IndicoInk;

internal sealed class DownloadBatch
{
    internal sealed record Job(Talk Talk, Material Deck);
    internal sealed record Failure(Job Job, string Message);

    private List<Job> pending = [];

    private DownloadBatch(IEnumerable<(Job Job, bool Cached)> items)
    {
        foreach (var (job, cached) in items)
            if (cached) Available++;
            else pending.Add(job);
    }

    public static DownloadBatch[] Choices(Conference ev, IEnumerable<Talk> displayTalks,
        string day, IEnumerable<Talk> displayed, Func<Book, bool> availableOffline)
    {
        // Display times may have crossed midnight. Use talk IDs to match the original decks.
        var today = displayTalks.Where(t => t.Day == day).Select(t => t.Id).ToHashSet();
        var visible = displayed.Select(t => t.Id).ToHashSet();
        var all = ev.CurrentPresentations().Select(p => (
            Job: new Job(p.Talk, p.Deck),
            Cached: availableOffline(new(ev.Url, p.Talk.Id, p.Deck.Url))
        )).ToList();
        return [new(all), new(all.Where(p => today.Contains(p.Job.Talk.Id))),
            new(all.Where(p => visible.Contains(p.Job.Talk.Id)))];
    }

    public string Summary
    {
        get
        {
            var counts = $"{Available} already downloaded · {pending.Count} remaining";
            if (pending.Count == 0) return counts;
            var sizes = pending.Select(j => j.Deck.SizeBytes).OfType<long>().ToList();
            if (sizes.Count == 0) return counts + "\nEstimated size unavailable";
            double bytes = sizes.Sum(size => (double)size);
            var size = bytes < 1_000_000 ? $"{Math.Ceiling(bytes / 1000):N0} KB" : $"{bytes / 1_000_000:N1} MB";
            return counts + (sizes.Count == pending.Count ? $"\nEstimated download: {size}"
                : $"\nEstimated download: {size} for {sizes.Count} of {pending.Count} (other sizes unknown)");
        }
    }

    public int Available { get; private set; }
    public int Total => Available + pending.Count;

    public async Task<List<Failure>> Attempt(Func<Job, Task> fetch, Action<string> report, CancellationToken ct)
    {
        List<Failure> failures = [];
        for (int i = 0; i < pending.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var job = pending[i];
            report($"Downloading {i + 1} of {pending.Count} · {job.Deck.Title}");
            try
            {
                await fetch(job);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add(new(job, ex.Message));
            }
        }
        ct.ThrowIfCancellationRequested();
        Available += pending.Count - failures.Count;
        pending = failures.Select(f => f.Job).ToList();
        return failures;
    }
}
