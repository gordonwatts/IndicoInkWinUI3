using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace IndicoInk;

public sealed partial class MainWindow
{
    private readonly ProgressRing syncRing = new() { Width = 20, Height = 20, IsActive = false };
    private readonly StackPanel syncStatus = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Margin = new Thickness(8, 4, 8, 4),
        Visibility = Visibility.Collapsed,
    };
    private bool pairing;

    private void ConfigureSyncFooter()
    {
        Named(syncRing, "Syncing library");
        syncStatus.Children.Add(syncRing);
        syncStatus.Children.Add(Label("Syncing library…"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            syncStatus, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var footer = new StackPanel();
        footer.Children.Add(syncStatus);
        footer.Children.Add(feedback);
        Grid.SetRow(footer, 1);
        shell.Children.Add(footer);
    }

    private void UpdateSyncIndicator()
    {
        var active = pairing || syncAttempt != null;
        syncRing.IsActive = active;
        syncStatus.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private CancellationTokenSource? syncAttempt;
    private TextBlock? syncCaption;
    private string? syncError;
    private SyncFile[] discoveredSyncFiles = [];
    private Guid? lastReadSyncFile;
    private DateTimeOffset retryFolderAfter;
    private int syncFailures;
    private bool syncClosing;
    private bool folderLarge;
    private sealed record SyncActivity(DateTimeOffset? Published = null, DateTimeOffset? Checked = null,
        DateTimeOffset? Received = null);

    private FrameworkElement SyncSettings()
    {
        var connection = Db.SyncConnection;
        syncCaption = Label("");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            syncCaption, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var actions = Tools(Btn(connection == null ? "Choose sync folder" : "Locate sync folder",
            () => Run(PairFolder, "Connecting sync folder…")));
        if (connection != null)
        {
            actions.Children.Add(Btn(connection.Paused ? "Resume sync" : "Pause sync", () => Run(_ =>
            {
                Db.Setting("folderSync", connection with { Paused = !connection.Paused });
                ConfigureFolderSync();
                Show("Settings");
                return Task.CompletedTask;
            })));
            if (!connection.Paused)
                actions.Children.Add(Btn("Check now", CheckFolderNow));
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
        pairing = true;
        try
        {
            UpdateSyncIndicator();
            await ConnectFolder(folder, ct);
        }
        finally
        {
            pairing = false;
            UpdateSyncIndicator();
        }
    }

    private async Task ConnectFolder(Windows.Storage.StorageFolder folder, CancellationToken ct)
    {
        FolderSync.CheckLocation(Db.Folder, folder.Path);
        var current = Db.SyncConnection;
        var preview = await ExchangeFolder(new(folder.Path, current?.Workspace, Pairing: PairingMode.Preview), ct);
        if (preview.Error != null)
            throw new IOException(preview.Error);
        var create = preview.Workspace == Guid.Empty;
        var totals = await OnSyncDatabase(db => db.SyncPreview(), ct);
        var details = Column(
            Label(folder.Path),
            Label(create ? "This folder is empty. IndicoInk will create a shared library here."
                : "Changes from this shared library will merge with your local notes and agendas."),
            Label($"All local conferences will sync, including any hidden on this device. "
                + $"Agendas: {totals.Agendas}   Bookmarks: {totals.Bookmarks}   Annotated pages: {totals.Pages}"),
            Label("Anyone who can read the folder can see your agendas, bookmarks, ink and text. "
                + "People with write access can change them. Only use a folder you trust."),
            Label("PDFs, API keys, settings and reading position stay on this device."));
        ct.ThrowIfCancellationRequested();
        if (!await Dialog(create ? "Create a shared library?" : "Join this shared library?",
                details, create ? "Create and sync" : "Join and sync"))
            return;
        ct.ThrowIfCancellationRequested();
        var result = await ExchangeFolder(create
            ? new(folder.Path, null, Pairing: PairingMode.Create)
            : new(folder.Path, preview.Workspace), ct);
        if (result.Error != null)
            throw new IOException(result.Error);
        var path = folder.Path;
        await OnSyncDatabase(db =>
        {
            foreach (var book in db.LegacyCachedBooks())
            {
                ct.ThrowIfCancellationRequested();
                var cached = db.CachePath(book);
                if (File.Exists(cached))
                    db.BindCachedBook(book, cached, Library.PdfHash(cached, ct).GetAwaiter().GetResult(),
                        adoptLegacy: true);
            }
            ct.ThrowIfCancellationRequested();
            db.ConnectSync(new(path, result.Workspace));
            return true;
        }, ct);
        syncError = null;
        ConfigureFolderSync();
        Show("Settings");
    }

    private static Task<FolderResult> ExchangeFolder(FolderRequest request, CancellationToken ct) =>
        Task.Run(() => FolderSync.Run(Environment.ProcessPath!, request, ct), ct);

    private async Task SyncFolder()
    {
        if (!SyncEnabled || syncAttempt != null)
            return;
        var connection = syncConnection!;
        var scan = scanRequested;
        scanRequested = syncRequested = false;
        using var attempt = new CancellationTokenSource();
        syncAttempt = attempt;
        var ct = attempt.Token;
        var activity = Db.Setting<SyncActivity>("syncActivity") ?? new();
        var previousActivity = activity;
        string? error = null;
        var changed = 0;
        var pending = 0;
        var eventUrl = conference?.Url;
        Conference? currentConference = null;
        try
        {
            UpdateSyncIndicator();
            UpdateSyncCaption();
            var outbox = await OnSyncDatabase(db => db.SyncOutbox(8), ct);
            foreach (var file in outbox)
                knownSyncFiles.TryAdd(file.Id, 0);
            if (scan || outbox.Count != 0)
            {
                var result = await ExchangeFolder(new(connection.Folder, connection.Workspace,
                    Publish: [.. outbox], List: scan), ct);
                ct.ThrowIfCancellationRequested();
                var seen = await OnSyncDatabase(db =>
                {
                    foreach (var id in result.Published)
                        db.PublishedSync(id);
                    return scan ? db.SeenSyncFiles() : [];
                }, ct);
                if (result.Published.Length != 0)
                    activity = activity with { Published = DateTimeOffset.UtcNow };
                error = result.Error;
                if (scan && result.Workspace == connection.Workspace)
                {
                    foreach (var id in seen)
                        knownSyncFiles.TryAdd(id, 0);
                    discoveredSyncFiles = result.Files.Concat(discoveredSyncFiles)
                        .Where(f => !knownSyncFiles.ContainsKey(f.Id)).DistinctBy(f => f.Id)
                        .OrderByDescending(f => f.Conference).ThenBy(f => f.Id).ToArray();
                    if (error == null)
                        activity = activity with { Checked = DateTimeOffset.UtcNow };
                    folderLarge = result.Files.Length >= 8000;
                }
            }
            if (CanApplySync)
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
                    if (CanApplySync)
                    {
                        var imported = await OnSyncDatabase(db =>
                        {
                            var received = new HashSet<Guid>();
                            string? failure = null;
                            var applied = 0;
                            foreach (var file in batch.Files)
                            {
                                ct.ThrowIfCancellationRequested();
                                try
                                {
                                    applied += db.ImportSync(new[] { (file.Id, file.Body!) });
                                    received.Add(file.Id);
                                }
                                catch (Exception ex) when (ex is InvalidDataException or JsonException)
                                {
                                    failure ??= $"A shared change could not be imported. {ex.Message}";
                                }
                            }
                            if (db.WaitingSync != 0)
                                applied += db.ImportSync([]);
                            return (Received: received, Error: failure, Applied: applied,
                                Conference: applied > 0 && eventUrl != null ? db.Get(eventUrl) : null);
                        }, ct);
                        changed = imported.Applied;
                        currentConference = imported.Conference;
                        error ??= imported.Error;
                        if (imported.Received.Count != 0)
                        {
                            activity = activity with { Received = DateTimeOffset.UtcNow };
                            foreach (var id in imported.Received)
                                knownSyncFiles.TryAdd(id, 0);
                            discoveredSyncFiles = discoveredSyncFiles
                                .Where(f => !imported.Received.Contains(f.Id)).ToArray();
                        }
                    }
                }
                else if (waitingToApply || scan)
                {
                    var imported = await OnSyncDatabase(db =>
                    {
                        var applied = db.WaitingSync == 0 ? 0 : db.ImportSync([]);
                        return (Applied: applied, Conference: applied > 0 && eventUrl != null ? db.Get(eventUrl) : null);
                    }, ct);
                    changed = imported.Applied;
                    currentConference = imported.Conference;
                }
            }
            var applyDeferred = !CanApplySync;
            (pending, waitingToApply) = await OnSyncDatabase(db =>
            {
                if (activity != previousActivity)
                    db.Setting("syncActivity", activity);
                return (db.PendingSync, (applyDeferred || changed > 0) && db.WaitingSync != 0);
            }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            syncAttempt = null;
            UpdateSyncIndicator();
            if (!syncClosing && !ct.IsCancellationRequested)
            {
                syncError = error;
                if (error != null)
                {
                    retryFolderAfter = DateTimeOffset.UtcNow.AddSeconds(Math.Min(120, 5 * (1 << Math.Min(++syncFailures, 5))));
                    scanRequested = true;
                }
                else
                {
                    retryFolderAfter = default;
                    syncFailures = 0;
                }
                UpdateSyncCaption();
                if (changed > 0)
                {
                    if (currentConference != null && conference?.Url == eventUrl)
                        conference = currentConference;
                    if (section == "Library")
                        RefreshLibraryCards();
                    else if (viewer == null && currentConference != null && conference?.Url == eventUrl)
                        refreshSyncedPage?.Invoke();
                }
            }
            if (syncRequested || scanRequested || pending > 0)
                ScheduleFolderSync();
            else
                ScheduleDeferredImport();
        }
    }

    private void UpdateSyncCaption()
    {
        UpdateDeferredNotice();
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
            if (Db.WaitingSync > 0)
                text.Add("Some shared edits are waiting for their conference agenda.");
            var localOnly = Db.LocalOnlyChanges();
            if (localOnly.Count > 0)
            {
                text.Add("These changes exceed sync limits and remain on this device. "
                    + "Shorten long notes to 65,536 characters or fewer, or split them across notes.");
                text.AddRange(localOnly);
            }
            if (syncError != null)
                text.Add(syncError);
            if (folderLarge)
                text.Add("The shared folder exceeds 8,000 change files. Keep the files for new devices.");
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
