using IndicoInk.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace IndicoInk;

public sealed partial class MainWindow
{
    // Navigation is hidden while reading. Leave failures there for the next
    // visit, without overlaying the paper or taking focus from the pen.
    private void SetSyncError(string? error)
    {
        syncError = error;
        UpdateSyncIndicator();
    }

    private SyncIndicator syncIndicator;
    private TextBlock? pausedQueue;

    private void UpdateSyncIndicator()
    {
        var indicator = SyncIndicator.Read(Db, syncConnection, syncError);
        if (syncIndicator == indicator) return;
        syncIndicator = indicator;
        var settings = destinations["Settings"];
        settings.InfoBadge = !indicator.Warning && indicator.PausedCount == null ? null : new InfoBadge
        {
            IconSource = new SymbolIconSource { Symbol = indicator.Warning ? Symbol.Important : Symbol.Pause },
        };
        Named(settings, indicator.SettingsName);
        if (pausedQueue != null)
            pausedQueue.Text = indicator.Caption;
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
    private Button? upgradeSyncButton;
    private bool upgradeSyncRequired;
    private sealed record SyncActivity(DateTimeOffset? Published = null, DateTimeOffset? Checked = null,
        DateTimeOffset? Received = null);

    private FrameworkElement SyncSettings()
    {
        var connection = Db.SyncConnection;
        syncCaption = Label("");
        localOnlyList = Column();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            syncCaption, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var actions = Tools(Btn(connection == null ? "Choose sync folder" : "Locate sync folder",
            () => Run(PairFolder, "Connecting sync folder…")));
        pausedQueue = null;
        if (connection != null)
        {
            if (connection.Paused)
            {
                UpdateSyncIndicator();
                var queue = pausedQueue = Label(syncIndicator.Caption);
                actions.Children.Add(queue);
                // Reveal the count and Resume command even below long status messages.
                queue.Loaded += (_, _) => queue.StartBringIntoView(
                    new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
            }
            actions.Children.Add(Btn(connection.Paused ? "Resume sync" : "Pause sync", () => Run(_ =>
            {
                Db.Setting("folderSync", connection with { Paused = !connection.Paused });
                ConfigureFolderSync();
                Show("Settings");
                return Task.CompletedTask;
            })));
            if (!connection.Paused)
            {
                actions.Children.Add(Btn("Check now", CheckFolderNow));
                upgradeSyncButton = Btn("Upgrade sync library…", () => Run(async ct =>
                {
                    if (await ConfirmSyncUpgrade(connection.Folder, connection.Workspace, ct))
                        CheckFolderNow();
                }, "Upgrading sync library…"));
                actions.Children.Add(upgradeSyncButton);
            }
        }
        UpdateSyncCaption();
        return Surface(Column(Label("Folder sync", 20),
            Label(connection?.Folder ?? "Choose the same OneDrive or Dropbox folder on each computer."),
            syncCaption, actions, localOnlyList), 12);
    }

    private async Task PairFolder(CancellationToken ct)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, (nint)Hwnd);
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null)
            return;
        await ConnectFolder(folder, ct);
    }

    private async Task<bool> ConfirmSyncUpgrade(string path, Guid workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await Dialog("Upgrade this shared library?",
                Label($"{path}\n\nThis changes the shared sync format from version 1 to version {FolderSync.CurrentVersion} "
                    + "for notebook slide references and shared deletions. It keeps the library ID, history and pending edits. "
                    + "Older apps will stop syncing when they receive the upgrade. You can’t undo it in IndicoInk.\n\n"
                    + "Finish syncing and update IndicoInk on every device first. Upgrade once, then wait for "
                    + "your cloud provider to deliver workspace.json before resuming other devices."),
                "Upgrade library"))
            return false;
        ct.ThrowIfCancellationRequested();
        var result = await ExchangeFolder(new(path, workspace, Pairing: PairingMode.Upgrade), ct);
        if (result.Error != null)
            throw new IOException(result.Error);
        return true;
    }

    private async Task ConnectFolder(Windows.Storage.StorageFolder folder, CancellationToken ct)
    {
        FolderSync.CheckLocation(Db.Folder, folder.Path);
        var current = Db.SyncConnection;
        var preview = await ExchangeFolder(new(folder.Path, current?.Workspace, Pairing: PairingMode.Preview), ct);
        if (preview.Error != null && !preview.UpgradeRequired)
            throw new IOException(preview.Error);
        var create = preview.Workspace == Guid.Empty;
        var totals = await OnSyncDatabase(db => db.SyncPreview(), ct);
        var details = Column(
            Label(folder.Path),
            Label(preview.UpgradeRequired
                ? "This version 1 library needs an upgrade before merging with your local notes and agendas. You’ll review that change next."
                : create ? "This folder is empty. IndicoInk will create a shared library here."
                : "Changes from this shared library will merge with your local notes and agendas."),
            Label("All local conferences will sync, including any hidden on this device. "
                + "Conferences you open in the future will also synchronize automatically.\n"
                + $"Agendas: {totals.Agendas}   Bookmarks: {totals.Bookmarks}   Annotated pages: {totals.Pages}\n\n"
                + "The shared folder retains a history of changes, which may include previously edited or deleted content."),
            Label("Anyone who can read the folder can see your agendas, bookmarks, ink and text. "
                + "People with write access can change or delete them. Shared deletions also remove "
                + "matching local conferences when you join. Only use a folder you trust."),
            Label("PDFs, API keys, settings and reading position stay on this device."));
        details.Children.Add(new Expander
        {
            Header = "How conflicting edits are handled",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = Label("If two devices edit the same typed note at once, IndicoInk may keep both copies for review. " +
                "Notebook pages can change position. If one device adds a bookmark while another removes it, the bookmark stays. " +
                "Merging changes can clear Undo history in the affected notebook or slide deck to protect edits from other devices."),
        });
        var previewPanel = Scroll(details);
        previewPanel.MaxHeight = Math.Max(120, root.ActualHeight * .55);
        ct.ThrowIfCancellationRequested();
        if (!await Dialog(create ? "Create a shared library?" : "Join this shared library?",
                previewPanel, create ? "Create and sync" : "Join and sync"))
            return;
        ct.ThrowIfCancellationRequested();
        if (preview.UpgradeRequired && !await ConfirmSyncUpgrade(folder.Path, preview.Workspace, ct))
            return;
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
        var needsUpgrade = false;
        void RequireCompatible(FolderResult result)
        {
            ct.ThrowIfCancellationRequested();
            if (result.IncompatibleVersion != null || result.Workspace != connection.Workspace)
            {
                needsUpgrade = result.UpgradeRequired;
                throw new IOException(result.Error ?? "The sync library changed. Locate the original folder.");
            }
        }
        try
        {
            if (syncError == null) UpdateSyncCaption();
            var outbox = await OnSyncDatabase(db => db.SyncOutbox(8), ct);
            foreach (var file in outbox)
                knownSyncFiles.TryAdd(file.Id, 0);
            if (scan || outbox.Count != 0 || waitingToApply)
            {
                var result = await ExchangeFolder(new(connection.Folder, connection.Workspace,
                    Publish: [.. outbox], List: scan), ct);
                RequireCompatible(result);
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
                    // A peer may have retired an old mixed batch while it was queued.
                    discoveredSyncFiles = (error == null ? result.Files : result.Files.Concat(discoveredSyncFiles))
                        .Where(f => !knownSyncFiles.ContainsKey(f.Id)).DistinctBy(f => f.Id)
                        .OrderByDescending(f => f.Conference).ThenBy(f => f.Id).ToArray();
                    if (error == null)
                        activity = activity with { Checked = DateTimeOffset.UtcNow };
                    folderLarge = result.Files.Length >= 8000;
                }
            }
            if (CanApplySync)
            {
                var read = FolderSync.NextBatch(discoveredSyncFiles, lastReadSyncFile);
                if (read.Length != 0)
                {
                    lastReadSyncFile = read[^1].Id;
                    var batch = await ExchangeFolder(new(connection.Folder, connection.Workspace, Read: read), ct);
                    RequireCompatible(batch);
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
            // Keep cleanup independent of delivery. A locked file must not
            // prevent imports or publication, including the deletion itself.
            if (error == null)
            {
                var retired = await OnSyncDatabase(db => db.PendingSync == 0 ? db.RetiredBatches(8) : [], ct);
                if (retired.Count != 0)
                {
                    var result = await ExchangeFolder(new(connection.Folder, connection.Workspace,
                        Retire: [.. retired]), ct);
                    RequireCompatible(result);
                    error = result.Error;
                    if (error == null)
                    {
                        await OnSyncDatabase(db =>
                        {
                            foreach (var batch in retired)
                                db.RetiredSync(batch.Id);
                            return true;
                        }, ct);
                        foreach (var batch in retired)
                            knownSyncFiles.TryRemove(batch.Id, out _);
                    }
                }
            }
            var applyDeferred = !CanApplySync;
            (pending, waitingToApply) = await OnSyncDatabase(db =>
            {
                if (activity != previousActivity)
                    db.Setting("syncActivity", activity);
                return (db.PendingSync + db.RetiredBatches(1).Count,
                    (applyDeferred || changed > 0) && db.WaitingSync != 0);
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
            if (!syncClosing && !ct.IsCancellationRequested)
            {
                upgradeSyncRequired = needsUpgrade;
                SetSyncError(error);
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
                if (changed > 0) UpdateReviewNotice();
                if (changed > 0)
                {
                    if (eventUrl != null && conference?.Url == eventUrl)
                    {
                        if (currentConference == null)
                        {
                            ForgetConference(eventUrl);
                            Show(section == "Settings" ? "Settings" : "Library");
                        }
                        else
                            conference = currentConference;
                    }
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
        refreshTalkWarning?.Invoke();
        if (syncCaption == null)
            return;
        var connection = Db.SyncConnection;
        var times = Db.Setting<SyncActivity>("syncActivity") ?? new();
        if (upgradeSyncButton != null)
            upgradeSyncButton.Visibility = upgradeSyncRequired && syncError != null
                ? Visibility.Visible : Visibility.Collapsed;
        var text = new List<string>();
        if (connection == null)
            text.Add("Your edits are saved on this device.");
        else
        {
            if (!connection.Paused)
            {
                var pending = Db.PendingSync;
                text.Add(syncAttempt != null ? "Checking shared folder…"
                    : pending > 0 ? $"{pending} local changes waiting to publish."
                    : "Local changes are saved.");
            }
            if (Db.WaitingSync > 0)
                text.Add("Some shared edits are waiting for their conference agenda.");
            UpdateLocalOnlyList();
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
        var caption = string.Join(Environment.NewLine, text);
        syncCaption.Visibility = caption.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (syncCaption.Text != caption) syncCaption.Text = caption;
    }
}
