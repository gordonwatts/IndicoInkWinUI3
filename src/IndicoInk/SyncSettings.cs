using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer syncTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private CancellationTokenSource? syncAttempt;
    private TextBlock? syncCaption;
    private string? syncError;
    private SyncFile[] discoveredSyncFiles = [];
    private Guid? lastReadSyncFile;
    private DateTimeOffset nextFolderScan;
    private DateTimeOffset retryFolderAfter;
    private int syncFailures;
    private bool syncClosing;
    private sealed record SyncActivity(DateTimeOffset? Published = null, DateTimeOffset? Checked = null,
        DateTimeOffset? Received = null);

    private void StartFolderSync()
    {
        if (syncTimer.IsEnabled)
            return;
        syncTimer.Tick += (_, _) => _ = SyncFolder();
        syncTimer.Start();
    }

    private FrameworkElement SyncSettings()
    {
        var connection = Db.SyncConnection;
        syncCaption = Label("");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            syncCaption, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var actions = Tools(Btn(connection == null ? "Choose sync folder" : "Locate sync folder",
            () => Run(PairFolder)));
        if (connection != null)
        {
            actions.Children.Add(Btn(connection.Paused ? "Resume sync" : "Pause sync", () =>
            {
                Db.Setting("folderSync", connection with { Paused = !connection.Paused });
                if (!connection.Paused)
                    syncAttempt?.Cancel();
                retryFolderAfter = nextFolderScan = default;
                Show("Settings");
            }));
            if (!connection.Paused)
                actions.Children.Add(Btn("Check now", () =>
                {
                    retryFolderAfter = nextFolderScan = default;
                    _ = SyncFolder();
                }));
        }
        UpdateSyncCaption();
        return Surface(Column(Label("Folder sync", 20),
            Label(connection?.Folder ?? "Choose the same OneDrive or Dropbox folder on each computer."),
            syncCaption, actions), 12);
    }

    private async Task PairFolder(CancellationToken ct)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, (nint)Hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null)
            return;
        FolderSync.CheckLocation(Db.Folder, folder.Path);
        var current = Db.SyncConnection;
        var result = await ExchangeFolder(new(folder.Path, current?.Workspace), ct);
        if (result.Error != null)
            throw new IOException(result.Error);
        foreach (var book in Db.LegacyCachedBooks())
        {
            var path = Db.CachePath(book);
            if (File.Exists(path))
                Db.BindCachedBook(book, path, await Library.PdfHash(path, ct), adoptLegacy: true);
        }
        ct.ThrowIfCancellationRequested();
        Db.ConnectSync(new(folder.Path, result.Workspace));
        syncAttempt?.Cancel();
        syncError = null;
        discoveredSyncFiles = [];
        lastReadSyncFile = null;
        retryFolderAfter = nextFolderScan = default;
        Show("Settings");
    }

    private static Task<FolderResult> ExchangeFolder(FolderRequest request, CancellationToken ct) =>
        FolderSync.Run(Environment.ProcessPath!, request, ct);

    private async Task SyncFolder()
    {
        var connection = Db.SyncConnection;
        var now = DateTimeOffset.UtcNow;
        if (syncClosing || syncAttempt != null || connection == null || connection.Paused || now < retryFolderAfter)
            return;
        var scan = now >= nextFolderScan;
        var outbox = Db.SyncOutbox(8);
        var canImport = viewer == null && running == null && refreshing == null;
        if (!scan && outbox.Count == 0 && (!canImport || (discoveredSyncFiles.Length == 0 && Db.WaitingSync == 0)))
            return;
        using var attempt = new CancellationTokenSource();
        syncAttempt = attempt;
        var ct = attempt.Token;
        var activity = Db.Setting<SyncActivity>("syncActivity") ?? new();
        string? error = null;
        var changed = 0;
        try
        {
            UpdateSyncCaption();
            if (scan || outbox.Count != 0)
            {
                var result = await ExchangeFolder(new(connection.Folder, connection.Workspace,
                    Publish: [.. outbox], List: scan), ct);
                ct.ThrowIfCancellationRequested();
                foreach (var id in result.Published)
                    Db.PublishedSync(id);
                if (result.Published.Length != 0)
                    activity = activity with { Published = DateTimeOffset.UtcNow };
                error = result.Error;
                if (scan && result.Workspace == connection.Workspace)
                {
                    var seen = Db.SeenSyncFiles();
                    discoveredSyncFiles = result.Files.Where(f => !seen.Contains(f.Id))
                        .OrderByDescending(f => f.Conference).ThenBy(f => f.Id).ToArray();
                    nextFolderScan = DateTimeOffset.UtcNow.AddSeconds(15);
                    if (error == null)
                        activity = activity with { Checked = DateTimeOffset.UtcNow };
                    if (result.Files.Length >= 8000)
                        error ??= "The shared folder has more than 8,000 change files. Keep the files for new devices.";
                }
            }
            if (viewer == null && running == null && refreshing == null)
            {
                var index = Array.FindIndex(discoveredSyncFiles, f => f.Id == lastReadSyncFile);
                var read = discoveredSyncFiles.Skip(index + 1).Concat(discoveredSyncFiles.Take(index + 1))
                    .Take(8).ToArray();
                if (read.Length != 0)
                {
                    lastReadSyncFile = read[^1].Id;
                    var batch = await ExchangeFolder(new(connection.Folder, connection.Workspace, Read: read), ct);
                    ct.ThrowIfCancellationRequested();
                    error ??= batch.Error;
                    if (viewer == null && running == null && refreshing == null)
                    {
                        var received = new HashSet<Guid>();
                        foreach (var file in batch.Files)
                        {
                            try
                            {
                                changed += Db.ImportSync([(file.Id, file.Body!)]);
                                received.Add(file.Id);
                            }
                            catch (Exception ex) when (ex is InvalidDataException or JsonException)
                            {
                                error ??= $"A shared change could not be imported. {ex.Message}";
                            }
                        }
                        if (received.Count != 0)
                        {
                            activity = activity with { Received = DateTimeOffset.UtcNow };
                            discoveredSyncFiles = discoveredSyncFiles.Where(f => !received.Contains(f.Id)).ToArray();
                        }
                    }
                }
                if (viewer == null && running == null && refreshing == null && Db.WaitingSync != 0)
                    changed += Db.ImportSync([]);
            }
            syncFailures = 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            error = ex.Message;
            retryFolderAfter = DateTimeOffset.UtcNow.AddSeconds(Math.Min(120, 5 * (1 << Math.Min(++syncFailures, 5))));
        }
        finally
        {
            syncAttempt = null;
            if (!syncClosing && !ct.IsCancellationRequested)
            {
                syncError = error;
                Db.Setting("syncActivity", activity);
                UpdateSyncCaption();
                if (changed > 0)
                {
                    if (conference != null)
                        conference = Db.Get(conference.Url);
                    if (section == "Library")
                        body.Content = LibraryPage();
                }
            }
        }
    }

    private void UpdateSyncCaption()
    {
        if (syncCaption == null)
            return;
        var connection = Db.SyncConnection;
        var times = Db.Setting<SyncActivity>("syncActivity") ?? new();
        var text = new List<string>();
        if (connection == null)
            text.Add("Your edits are saved on this device.");
        else
        {
            var pending = Db.PendingSync;
            text.Add(connection.Paused ? "Paused. New edits are saved locally and queued."
                : syncAttempt != null ? "Checking shared folder…"
                : pending > 0 ? $"{pending} local changes waiting to publish."
                : "Local changes are saved.");
            if (viewer != null && discoveredSyncFiles.Length != 0)
                text.Add("Shared edits will be imported when you leave the reader.");
            if (Db.WaitingSync > 0)
                text.Add("Some shared edits are waiting for their conference agenda.");
            if (syncError != null)
                text.Add(syncError);
            if (times.Published is { } published)
                text.Add($"Published to this folder {published.ToLocalTime():g}. Delivery to other devices is unconfirmed.");
            if (times.Checked is { } checkedAt)
                text.Add($"Last folder check {checkedAt.ToLocalTime():g}");
            if (times.Received is { } received)
                text.Add($"Last change received from the folder {received.ToLocalTime():g}");
        }
        syncCaption.Text = string.Join(Environment.NewLine, text);
    }
}
