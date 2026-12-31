using IndicoInk.Core;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private CancellationTokenSource? openingRefresh;

    private async void RefreshOnOpen(Conference saved)
    {
        using var cts = new CancellationTokenSource();
        openingRefresh = cts;
        try
        {
            // Cached content is already visible. Never enter interactive key, browser,
            // AI fallback or deck download flows on this best-effort path.
            var update = Db.LastAgendaUpdate(saved.Url);
            var incoming = await Task.Run(() => update.OnOpen(saved, Net, cts.Token), cts.Token);
            if (incoming == null || cts.IsCancellationRequested) return;
            var removed = new List<string>();
            var copies = new List<SplitCopies>();
            var next = await OnSyncDatabase(db =>
                db.ApplyOpeningRefresh(saved, incoming, DateTimeOffset.UtcNow, removed, copies), cts.Token);
            if (next == null || cts.IsCancellationRequested) return;
            ScheduleFolderSync();
            if (conference?.Url != saved.Url) return;
            conference = next;
            if (section == "Agenda" && viewer == null && running == null)
                body.Content = AgendaPage("Agenda");
            await ShowAgendaRemovals(next, removed);
            if (await ReviewSplitCopies(next, copies)) return;
        }
        catch (Exception e)
        {
            // Keep the cached agenda available offline. Explicit Refresh reports errors.
            System.Diagnostics.Debug.WriteLine($"Automatic agenda refresh skipped ({e.GetType().Name}).");
        }
        finally
        {
            if (openingRefresh == cts) openingRefresh = null;
        }
    }
}
