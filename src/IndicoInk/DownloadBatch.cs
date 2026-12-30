using IndicoInk.Core;

namespace IndicoInk;

internal sealed class DownloadBatch(Conference conference)
{
    internal sealed record Job(Talk Talk, Material Deck);
    internal sealed record Failure(Job Job, string Message);

    private List<Job> pending = conference.CurrentPresentations().Select(p => new Job(p.Talk, p.Deck)).ToList();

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
